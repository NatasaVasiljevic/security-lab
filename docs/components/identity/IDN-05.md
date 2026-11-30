# Project component: IDN-05, ogranicenje pokusaja prijave

**Team:** Tim 4

**Student:** Nemanja Vuksa / PR12/2023

**Specification requirements:** IDN-05 (J)

## Responsibilities and boundaries

IDN-05 ogranicava zahteve po IP adresi i privremeno zakljucava nalog posle uzastopnih
neuspesnih prijava. Prijava koristi postojeci IDN-02 tok, sesije i Identity skladiste.

- IP limiter odbija zahtev pre provere lozinke sa `429 Too Many Requests`, `Retry-After`
  u sekundama, `Cache-Control: no-store`, `X-Correlation-ID` i kodom `rate_limited`.
- CSRF provera (US-15, [`IDN-02_CSRF.md`](IDN-02_CSRF.md)) radi pre limitera. Prijava bez
  ispravnog `X-CSRF-TOKEN` dobija `403 csrf_invalid`, ne racuna se u limit, ne stize do
  provere lozinke i ne pravi `auth.login.throttled`, cak i kada je klijent vec ogranicen
  (`403` umesto `429`). Takva prijava ostavlja samo `Information` zapis u aplikacionom logu.
- Brojac neuspeha i kraj blokade naloga cuvaju se u `identity.accounts`.
  `CredentialVerifier` preko `ICredentialStore` rezervise pokusaj pre skupog hasha;
  `EfCredentialStore` koristi atomske SQL UPDATE naredbe i proverava blokadu ponovo
  pre prihvatanja uspesne prijave. Uspesna prijava brise brojac kada nalog nije blokiran.
- Pogresna lozinka, nepostojeci email i zakljucan nalog vracaju isti
  `401 { "code": "invalid_credentials" }`, bez `Retry-After` i bez nove sesije.
  Nepostojeci email nema red u bazi; jednakost se obezbedjuje javnim odgovorom,
  dummy proverom hasha i istim tokom upita, bez cuvanja proizvoljnih email adresa.
- Prava prijava je `AuthController.Login`, `POST /api/auth/login`, sa
  `[AllowAnonymous]`, `[RequireAccess(IdentityAccessActions.Login)]` i
  `[EnableRateLimiting(RateLimitPolicies.Login)]`. `identity.login` je registrovana
  `ActionScope.Public` akcija sa eksplicitnom politikom pre `AddAccessControl()`.
  Na strogoj ACC-05 grani nijedna auth ruta ne koristi `AllowPublic` ili
  `DelegatedAuthorization`. Odjava koristi javnu akciju `identity.logout`, a `/me`
  akciju `identity.session.read` sa `Authenticated` opsegom i subjektom iz proverene sesije.
- Komponenta izlaze i `RateLimitPolicies.PasswordReset`; vlasnik IDN-04 je ukljucuje
  na odgovarajucem endpointu. IDN-05 ne implementira reset lozinke.

## Component architecture and data flow

```mermaid
flowchart LR
  U[Klijent] -->|HTTPS| C[Correlation middleware]
  C --> R[Routing]
  R --> X[US-15: CSRF provera]
  X -->|Bez ispravnog tokena: 403 csrf_invalid| U
  X --> A[ACC-05: RequireAccess identity.login i registrovana Public politika]
  A --> F[ForwardedHeaders: samo poznati proxy]
  F --> L[IP sliding-window limiter]
  L <--> I[(Brojaci po IP / IPv6 /64 u memoriji)]
  L -->|Prekoracenje: 429 + Retry-After| U
  L -->|Dozvoljeno| E[AuthController.Login / LoginService]
  E --> V[CredentialVerifier]
  V --> S[ICredentialStore / EfCredentialStore]
  S <--> D[(identity.accounts: brojac, kraj blokade, hash)]
  V --> H[Provera stvarnog ili dummy hasha]
  V -->|Neuspeh ili blokada| N[401 invalid_credentials]
  N --> U
  V -->|Ispravni podaci i aktivan nalog| T[IDN-02: izdavanje sesije]
  T -->|200 + HttpOnly cookie| U
```

Klijentovi headeri su nepoverljivi. `X-Forwarded-For` se prihvata samo od
`KnownProxies` / `KnownNetworks`, uz `ForwardLimit = 1`. Bez konfigurisanog proxy-ja
obrada headera je iskljucena. IPv6 adrese iz istog /64 dele IP limit.
Email, lozinka, hash i token ne upisuju se u log odbijanja. Login tok pise audit
ishod; kod blokade nalog je cilj dogadjaja, a ne potvrdjeni akter.

## Configuration

| Kljuc | Podrazumevano |
| --- | --- |
| `RateLimiting:Login:PermitLimit` | 30 |
| `RateLimiting:Login:WindowSeconds` | 60 |
| `RateLimiting:PasswordReset:PermitLimit` | 10 |
| `RateLimiting:PasswordReset:WindowSeconds` | 900 |
| `RateLimiting:KnownProxies` / `KnownNetworks` | prazne liste |
| `Identity:Lockout:MaxFailedAccessAttempts` | 5, dozvoljeno 1-20 |
| `Identity:Lockout:LockoutMinutes` | 15, dozvoljeno 1-1440 |

Za env varijable koristi se `__` umesto `:`. Neispravne vrednosti zaustavljaju
pokretanje aplikacije. Potrebna je Identity migracija `AddAccountLockout`.

## Contracts and source files

| Odgovornost | Fajl |
| --- | --- |
| Imenovane IP politike | `backend/Platform.Api/Modules/Identity/RateLimiting/RateLimitPolicies.cs` |
| IP konfiguracija i validacija | `backend/Platform.Api/Modules/Identity/RateLimiting/IdentityRateLimitOptions.cs` |
| IP middleware, proxy, 429 | `backend/Platform.Api/Modules/Identity/RateLimiting/IdentityRateLimitingExtensions.cs` |
| Javni login i sesijski cookie | `backend/Platform.Api/Controllers/Identity/AuthController.cs` |
| Genericki 401 i audit | `backend/Platform.Api/Services/Identity/LoginService.cs` |
| Blokada naloga | `backend/Platform.Identity/Services/CredentialVerifier.cs` |
| Trajni brojac i atomski SQL | `backend/Platform.Identity/Services/EfCredentialStore.cs` |
| Prag i trajanje blokade | `backend/Platform.Identity/IdentityLockoutOptions.cs` |

## Verification

| Scenario | Automatski test |
| --- | --- |
| Pravi login vraca 401 pre IP limita i 429 sa Retry-After posle limita | `LoginEndpointRateLimitingTests.FailedLogins_AboveTheLimit_AreAnswered429_WithRetryAfter` |
| IP blokada ne poziva credential verifier | `LoginEndpointRateLimitingTests.ThrottledAttempt_NeverReachesThePasswordCheck` |
| Uspesna prijava unutar limita, token samo u cookie-ju | `LoginEndpointRateLimitingTests.SuccessfulLogin_WithinTheLimit_StillWorks_AndTokenIsOnlyInTheCookie` |
| Napad sa razlicitih IP adresa zakljucava jedan nalog; ni tacna lozinka ne izdaje sesiju | `LockoutEndpointTests.ManyFailuresForOneAccount_FromDifferentClients_BlockEvenTheCorrectPassword` |
| Zakljucan nalog i nepostojeci email imaju isti javni odgovor | `LockoutEndpointTests.AccountBlock_AppliesToUnknownEmail_Identically` |
| Nepostojeci, pogresan i zakljucan login imaju isti 401 | `LockoutEndpointTests.Unknown_wrong_and_locked_logins_get_identical_responses` |
| Auth rute imaju tacno jednu akciju, politiku i odgovarajuci opseg, bez migracionih markera | `RevisionEndpointMetadataTests.AuthRoutes_RequireExactlyOneRegisteredPolicy_WithoutMigrationMarkers` |

IP testovi koriste pravi API pipeline sa zamenjenim verifier-om i izdavanjem sesije.
Testovi blokade naloga koriste pravi Identity modul, sesije i izolovani PostgreSQL
kroz Testcontainers. Dva ranija `[Ignore]` testa premestena su iz IP testova u ovu
integracionu grupu i uskladjena sa postojecim ugovorom: blokada naloga daje 401,
IP ogranicenje daje 429. Ne postoji novi `ILoginAttemptLimiter` ugovor.

```powershell
dotnet test backend/Platform.RateLimiting.Tests/Platform.RateLimiting.Tests.csproj
dotnet test backend/Platform.Identity.Tests/Platform.Identity.Tests.csproj --filter "TestCategory=IDN-05"
dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~RevisionAuthorization"
```

Za testove sa PostgreSQL potreban je pokrenut Docker. Rezultati ove ispravke
za strogu ACC-05 granu zabelezeni su u `docs/components/REV-05-authorization/STRICT-ACCESS-ALIGNMENT.md`.

## Known limitations

IP brojaci su u memoriji: restart ih resetuje, a vise API instanci broji odvojeno.
Za deljeni IP limit potreban je deljeni store. Blokada naloga je trajna u Identity
bazi i deli se izmedju instanci. Podesavanje poverljivog proxy-ja pripada deployment
konfiguraciji. Ova ispravka obuhvata IDN-05 i provere REV-01/REV-02/REV-05 ruta;
ne menja autorizaciju ostalih timova niti opsta ACC-05 pravila.

## Issue #270: MFA Audit ugovor

Audit dopuna predlaže Timu 12 novi `auth.mfa.throttled` (`Denied`, `Anonymous`,
bez resursa, kursa i detalja) za HTTP odbijanje na `mfa/verify` i `mfa/enroll/confirm`.
`IdentityAuditProducer.MfaThrottledAsync` prima samo serversku korelaciju; ne čita
sesiju, nalog, IP adresu, tijelo zahtjeva, TOTP kod ili tajnu. Ovo nije događaj
`auth.mfa.verified/Denied` sa `attempt_limit`, koji opisuje MFA brojač po nalogu.

`IdentityAuditProducer.CreateAccountUnlockedDraft(targetId, passwordLockoutEnd,
mfaLockoutEnd)` pravi uspješan `account.unlocked` sa `lockoutKind` (`password`,
`mfa`, `both`) i `lockoutEnd` kao najkasnijim uklonjenim rokom u UTC. Ulazi moraju
biti stvarni rokovi blokada uklonjenih u transakciji, a ne vrijednosti iz HTTP
zahtjeva. Ako nijedna blokada nije uklonjena, metoda odbija pravljenje događaja.
Factory vraca `AuditMappingResult<AuditEventDraft>`: `Success` znaci pripremljen
dogadjaj, a `Failure` nosi razlog odbijanja, bez poslovnog izuzetka. Pozivalac
provjerava ovaj rezultat prije writera, a zatim `AuditWriteResult.IsRecorded`
prije commit-a. Detalji su u [Result Pattern dopuni](../REV-05-authorization/RESULT-PATTERN.md).
Detalj `lockoutKind` je dodatni, opcion u katalogu radi kompatibilnosti postojećih
producenata i istorijskih zapisa; novi tok otključavanja treba uvijek da ga šalje.

Postojeći password-only `UnlockAccount` sada koristi ovu factory metodu i
upisuje `lockoutKind=password` u istoj transakciji. Duplirani timestamp helper
je uklonjen. HTTP limiter i uklanjanje MFA blokade još nisu povezani. Preostala integracija u #270:

- Otključavanje: store vraća uklonjene rokove za lozinku i MFA; servis poziva
  factory, piše kroz `ITransactionalAuditWriter` u istoj transakciji i commit radi
  samo za `IsRecorded`. Testirati MFA-only, password-only, obje blokade i rollback
  pri grešci audita; zatim uspješnu prijavu novim važećim TOTP kodom.
- HTTP limiter: posebna MFA politika i `RetryAfterSeconds` grana; na njenom
  `OnRejected` pozvati `MfaThrottledAsync` umjesto `LoginThrottledAsync`, uz isti
  ograničeni pokušaj upisa, odvojeni scope i serversku korelaciju kao kod prijave.
  Nedostupan audit ne mijenja već nastali 429. Odbijeni zahtjev ne poziva MFA
  servis i ne povećava brojač kodova. Testirati obje rute i `Retry-After`.
- Tim 12: pregled novog događaja i dozvoljenih vrijednosti `lockoutKind` prije
  spajanja. Nisu potrebne promjene Audit baze niti internih store/domain tipova.

Ugovorni testovi su `MfaLockoutAuditContractTests`; oni ne dokazuju budući HTTP
429 ili uklanjanje MFA blokade. `UnlockAccountTests` i HTTP/PostgreSQL test u
`AccountUnlockIntegrationTests` provjeravaju da postojeći password-only tok
stvarno upisuje `lockoutKind=password` zajedno sa uklonjenim rokom. Katalog ostaje
kompatibilan sa starim zapisima bez novog detalja; novi uspješni tokovi treba da
koriste factory kako bi slali i `lockoutKind` i `lockoutEnd`.

Za Tim 12 ostaje eksplicitna odluka da li je za `both` dovoljan najkasniji
`lockoutEnd`, ili je potreban i poseban MFA rok. Trenutni prijedlog šalje samo
najkasniji rok i ne uvodi dodatno polje bez dogovora.
