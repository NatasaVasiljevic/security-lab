# IDN-05: Ograničenje broja pokušaja (rate limiting)

Limit po IP adresi klijenta za prijavu, reset lozinke, promenu statusa naloga (IDN-03, `PUT /api/admin/accounts/{id}/status`)
i unos MFA koda (#270, `mfa/verify`, `mfa/enroll/confirm`, `mfa/enroll/required/confirm`). Prekoračenje vraća `429 Too Many Requests`
sa `Retry-After` (sekunde) i generičkim telom `{ "code": "rate_limited", ... }` koje ne otkriva da li nalog postoji.

## Kako se koristi (IDN-02 / IDN-04)

Kontroler (npr. `LoginController`):

```csharp
[HttpPost("login")]
[AllowAnonymous] // Identity: prijava ne zahteva postojecu sesiju.
[RequireAccess(IdentityAccessActions.Login)] // ACC-05: registrovana Public akcija i politika.
[EnableRateLimiting(RateLimitPolicies.Login)]
public async Task<IActionResult> Login(...)
```

Minimal API:

```csharp
app.MapPost("/api/auth/password-reset", ...).RequireRateLimiting(RateLimitPolicies.PasswordReset);
```

## Konfiguracija (ADM-04)

| Ključ (env varijabla) | Podrazumevano |
|---|---|
| `RateLimiting__Login__PermitLimit` | 30 |
| `RateLimiting__Login__WindowSeconds` | 60 |
| `RateLimiting__PasswordReset__PermitLimit` | 10 |
| `RateLimiting__PasswordReset__WindowSeconds` | 900 |
| `RateLimiting__AccountStatusChange__PermitLimit` | 20 |
| `RateLimiting__AccountStatusChange__WindowSeconds` | 60 |
| `RateLimiting__AccountCreate__PermitLimit` | 20 |
| `RateLimiting__AccountCreate__WindowSeconds` | 60 |
| `RateLimiting__MfaVerify__PermitLimit` | 20 |
| `RateLimiting__MfaVerify__WindowSeconds` | 300 |
| `RateLimiting__KnownProxies__0`, `__1`, ... | prazno |
| `RateLimiting__KnownNetworks__0`, ... (CIDR) | prazno |

Neispravna vrednost (npr. `PermitLimit=0`, loša IP adresa) zaustavlja pokretanje aplikacije.

## Iza reverse proxy-ja

`X-Forwarded-For` se prihvata samo kada zahtev stiže sa adrese iz `KnownProxies`/`KnownNetworks`,
i to samo poslednja adresa (ona koju je dopisao naš proxy). Ako proxy nije podešen, limit se računa
po adresi proxy-ja, pa svi korisnici dele isti brojač. Zato ga obavezno podesiti u produkciji, npr.:

```
RateLimiting__KnownProxies__0=10.0.0.5
```

IPv6 adrese se grupišu po /64 bloku.

## MFA kod (#270)

`POST /api/auth/mfa/verify`, `/mfa/enroll/confirm` i `/mfa/enroll/required/confirm` imaju
`[EnableRateLimiting(RateLimitPolicies.MfaVerify)]`. Sve tri rute dele **jedan brojač po klijentu**
(podrazumevano 20 kodova u 5 minuta), pa promena rute ne daje nove pokušaje nad istim 6-cifrenim
prostorom. Brojač je odvojen od login brojača. Odbijen zahtev ne stiže do `MfaService`, pa ne troši
ni brojač MFA zaključavanja naloga; to zaključavanje ostaje zaštita jednog naloga od napada sa više adresa.

## Struktura

- `IdentityRateLimitPolicyCatalog` je jedina lista politika: ime, prozor iz `IdentityRateLimitOptions` i
  audit događaj odbijanja. Registracija, `Retry-After` i audit čitaju katalog, pa nova politika je jedan
  red u katalogu, bez novog `if`/`switch` u middleware-u.
- `ThrottledRequestAudit` vezuje politiku za metodu `IdentityAuditProducer` (`LoginThrottledAsync` ili
  `MfaThrottledAsync`).
- Audit odbijanja (iz #204) upisuje se sa rokom od jedne sekunde u sopstvenom scope-u, sada za svaku
  politiku koja u katalogu ima audit, a ne samo za login. Kod ne baca izuzetke; neuspeh writer-a se
  samo beleži i `429` ostaje isti.

## AUD-01: audit prekoračenja limita

| Politika | Audit događaj |
|---|---|
| `RateLimitPolicies.Login` | `auth.login.throttled` |
| `RateLimitPolicies.MfaVerify` | `auth.mfa.throttled` |
| `PasswordReset`, `AccountStatusChange`, `AccountCreate` | nema |

MFA odbijanje nikad ne piše `auth.login.throttled` ni `auth.mfa.verified` sa `attempt_limit`.
Oba događaja imaju ishod `Denied`, akter `Anonymous`, samo serversku korelaciju, bez kursa,
resursa, detalja, koda ili tokena.

Za odbijanje politikom `RateLimitPolicies.Login` middleware poziva
`IdentityAuditProducer.LoginThrottledAsync`, koji koristi postojeći javni
`ITrustedAuditWriter` i događaj `auth.login.throttled` sa ishodom `Denied`.
Akter je uvijek `Anonymous`, čak i kada zahtjev nosi sesijski cookie. Korelacija
dolazi iz serverskog `TraceIdentifier` i odgovara `X-Correlation-ID` odgovoru.
Ne čita se tijelo prijave; događaj nema nalog, kurs, IP adresu ni dodatne detalje,
pa ne sadrži email, lozinku ili token. Postojeći tehnički log ostaje odvojen.

Produkcioni `Program.cs` već registruje Identity producent i trajni Audit writer.
Potrebna je postojeća Audit konfiguracija (`ConnectionStrings:Audit`) i postojeća
migracija; nema novih tabela ili tipova događaja. Izdvojeni hostovi koji koriste
samo limiter treba da registruju i ovaj ugovor ako žele trajni audit.

Pokušaj audita ima nezavisan rok od jedne sekunde i sopstveni scope. Prekid klijenta
ne otkazuje taj pokušaj. Nedostupan, odbijen, neispravan ili spor writer ne propušta
prijavu i ne mijenja `429`, `Retry-After` ili generičko tijelo odgovora; greška se
bilježi bez sadržaja iz izuzetka. Adapter koji ignoriše otkazivanje zadržava svoj
scope dok se ne završi, bez zadržavanja HttpContext-a i pristupa završenom zahtjevu.

Nema automatskog ponavljanja niti outbox-a: tokom nedostupnosti audita trajni zapis
nije garantovan. Timeout ne dokazuje da zakašnjeli upis nije uspio. Ovo povezivanje
važi za login i MFA politiku; reset lozinke i promena statusa naloga ne emituju audit odbijanja.

## Odluke i poznata ograničenja

- **Sliding window** (6 segmenata): nema dvostrukog naleta zahteva na granici prozora.
- **Brojači su u memoriji**: restart ih resetuje, a više instanci API-ja bi brojalo odvojeno.
  Za više instanci bio bi potreban deljeni store (npr. Redis).
- **Distribuirani napad** sa mnogo IP adresa na jedan nalog zaustavlja IDN-05 blokada u
  `CredentialVerifier` / `EfCredentialStore`, sa brojacem i krajem blokade u `identity.accounts`.
  Zakljucan nalog, pogresna lozinka i nepostojeci email vracaju isti `401 invalid_credentials`.
  `429` i `Retry-After` pripadaju ogranicenju po IP adresi, pre provere lozinke.
- **Brojač je po IP adresi i deli ga svako iza iste adrese (NAT).** Svi korisnici iza istog
  NAT-a (laboratorija na fakultetu, dom) dele jedan login i jedan MFA brojač, a broje se i uspešni
  pokušaji. Zato je podrazumevani MFA limit 20 / 300 s: tek ako više od 20 pokušaja unosa koda iz
  iste mreže stigne u istih 5 minuta, ostali dobijaju `429`.
- **Zahtev bez sesije troši isti brojač.** `mfa/verify` i `mfa/enroll/required/confirm` nisu u
  `IdentityAccessActions.IdentityOwned`, pa se sesija proverava tek posle limitera. Neko na istoj
  adresi može sa 20 MFA zahteva bez sesije (ili 30 prijava) da potroši brojač svima iza te adrese
  dok prozor ne istekne. Pogađanje koda bez sesije nije moguće (`401 session_invalid`), pa je ovo
  rizik dostupnosti, ne pogađanja. Popravka je provera sesije pre limitera, što menja redosled u
  zajedničkom `Program.cs` i traži dogovor tima.
- **Limit se podešava bez izmene koda:** `RateLimiting__MfaVerify__PermitLimit` i
  `RateLimiting__MfaVerify__WindowSeconds` (isto za `Login`). Viši limit smanjuje problem sa NAT-om,
  ali ne i trošenje bez sesije; MFA zaključavanje naloga ostaje zaštita jednog naloga od pogađanja koda.
- **CSRF provera (US-15) je pre limitera.** Prijava bez ispravnog `X-CSRF-TOKEN` dobija
  `403 csrf_invalid`, ne racuna se u limit i ne pravi `auth.login.throttled`, cak i kada je
  klijent vec ogranicen (tada `403`, ne `429`). Isto vazi za promenu statusa naloga. Vidi
  [`IDN-02_CSRF.md`](../../../../../docs/components/identity/IDN-02_CSRF.md).

## Provera integracije

Na grani `feature/ACC-05-deny-action-by-default` sve tri `/api/auth/*` rute imaju
tacno jednu `RequireAccess` akciju. `AddIdentityAuthenticationAccess()` registruje
`identity.login` i `identity.logout` kao `ActionScope.Public`, a `identity.session.read`
kao `Authenticated`, sa eksplicitnim politikama pre `AddAccessControl()`.
Stari `AllowPublic` i delegirani markeri nisu dozvola za pristup.
Login i logout ostaju dostupni bez sesije; `/me` dobija subjekat iz proverene sesije
kroz `IdentitySessionSubjectProvider`. WebApplicationFactory testovi koriste
ove iste Program registracije, bez zasebnog ili zaobilaznog Access sloja.

`LoginEndpointRateLimitingTests` proverava pravi login endpoint: `401` pre IP limita,
`429` sa `Retry-After` posle limita, `200` za uspesnu prijavu i odsustvo poziva
credential verifier-a za odbijen zahtev. Verifier i izdavanje sesije su u tim testovima zamenjeni.

Dodatni testovi provjeravaju jedan anoniman audit događaj, serversku korelaciju,
odsustvo tajni i očuvanje 429 pri odbijenom/neuspjelom/sporom auditu.
`IdentityAuditIntegrationTests.Login_ThrottledAccount_ShouldPersistOneAnonymousDeniedEventWithoutCredentials`
provjerava pravi HTTP pipeline i jedan trajni zapis u novom DB kontekstu, za poznat
i nepoznat nalog, sa stvarnim writer-om i ograničenim SELECT/INSERT audit nalogom.

`MfaEndpointRateLimitingTests` isto proverava sve tri MFA rute kroz pravi pipeline: `401` pre limita,
`429` sa `Retry-After` posle limita, zajednički brojač za tri rute, odvojen brojač po klijentu i od prijave,
jedan `auth.mfa.throttled` bez koda i tokena i očuvanje `429` pri odbijenom, nedostupnom ili sporom auditu.
`MfaService` i sesije su tamo zamenjeni. Deljeni host `Platform.Identity.Tests` podiže MFA limit
(`RateLimiting:MfaVerify:PermitLimit=1000`), jer svi njegovi zahtevi dolaze sa iste adrese.

`Platform.Identity.Tests.Controllers.LockoutEndpointTests` koristi pravi Identity modul,
sesije i privremeni PostgreSQL. Testovi `ManyFailuresForOneAccount_FromDifferentClients_BlockEvenTheCorrectPassword`
i `AccountBlock_AppliesToUnknownEmail_Identically` tamo proveravaju blokadu sa razlicitih IP adresa,
neizdavanje sesije i jednak javni odgovor za nepostojeci nalog. Nemaju `[Ignore]`.

## IDN-04: Promena lozinke

Endpoint `POST /api/auth/password-change` koristi dva nezavisna
ogranicenja broja zahteva:

- Po IP adresi klijenta.
- Po autentifikovanom korisnickom nalogu.

| Konfiguracioni kljuc | Podrazumevano |
|---|---|
| `RateLimiting__PasswordChange__PermitLimit` | 10 |
| `RateLimiting__PasswordChange__WindowSeconds` | 900 |
| `RateLimiting__PasswordChangePerAccount__PermitLimit` | 10 |
| `RateLimiting__PasswordChangePerAccount__WindowSeconds` | 900 |

Ogranicenje po nalogu koristi serverski utvrdjen identitet
korisnika, nezavisno od IP adrese i konkretne sesije.

Prekoracenje vraca HTTP 429, genericki kod `rate_limited`,
`Retry-After`, serversku korelaciju i `Cache-Control: no-store`.

Odbijen zahtev ne poziva servis za promenu lozinke.
Brojaci su odvojeni od IDN-05 login lockout mehanizma.

Promena lozinke zahteva aktivnu sesiju koja se ponovo
proverava unutar transakcije pod PostgreSQL zakljucavanjem.
Uspesna operacija atomski menja hash lozinke, invalidira
neiskoriscene reset tokene i opoziva postojece sesije.

Oba limitera koriste memoriju jedne instance aplikacije.
Restart resetuje brojace. Distribuirano izvrsavanje zahteva
deljenu infrastrukturu za rate limiting.

Ogranicenje po nalogu trenutno ne emituje poseban trajni
audit dogadjaj.

Testovi:
- `PasswordChangeAccountRateLimiterTests`
- `PasswordControllerTests`
- `PasswordChangeApiIntegrationTests`
- `PasswordChangeSessionSecurityTests`
- `PasswordChangeConcurrencyTests`
