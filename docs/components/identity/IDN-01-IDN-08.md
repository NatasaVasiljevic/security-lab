# IDN-01 i IDN-08 — Kreiranje naloga i federativni identitet (OIDC)

| Stavka | Vrednost |
|---|---|
| Tim | Tim 18 |
| Zahtevi | **IDN-01** (J) — Registracija naloga ili administrativno kreiranje · **IDN-08** (N) — Federativni identitet preko OIDC |
| Kriterijumi prihvatanja | IDN-01: kreira se jedinstven nalog, postojeći identifikator se ne može ponovo dodeliti. IDN-08: ponovljeni identitet se mapira na jedan unutrašnji nalog, bez dupliranja. |
| Projekti | `backend/Platform.Identity`, `backend/Platform.Api`, `backend/Platform.Identity.Tests`, `frontend`, `infra/keycloak` |
| Studenti | PR13/2023 Antonija Mitić, PR71/2023 Nina Budjen, PR65/2023 Milica Dukić, PR66/2023 Anđela Javor, PR72/2023 Jovana Boljanović |

## Odluke tima

| Tema | Odluka | Razlog |
|---|---|---|
| Ko kreira naloge | Samo administrator, nema javne samoregistracije | Manja površina napada; isti model koristi i IDN-08 |
| Identifikator | Email, normalizovan (`Trim` + mala slova); `Id` je `Guid` koji se ne menja | Jedinstvenost garantuje unique indeks u bazi, ne samo kod |
| Brisanje | Nalozi se ne brišu fizički; arhiviran ili blokiran nalog zadržava email i `Id` | Identifikator se ne može ponovo dodeliti |
| Kriptografija | Samo gotove biblioteke: BCrypt preko `IPasswordHasher` (heš lozinke, isti kao kod prijave), `Microsoft.AspNetCore.Authentication.OpenIdConnect` (tokeni) | Spec zabranjuje sopstvenu kriptografiju |
| Jedno skladište naloga | Nalozi se pišu u `identity.accounts`, istu tabelu koju koriste prijava (IDN-02), statusi (IDN-03) i OIDC (IDN-08) | Nalog koji admin napravi odmah može da se prijavi i da se poveže preko OIDC-a |
| Audit kreiranja naloga | `ITransactionalAuditWriter`, događaj `account.created` u istoj PostgreSQL transakciji kao nalog | Uspeh se potvrđuje tek nakon commit-a oba upisa |
| Obrada grešaka IDN-01 | Result pattern, selektivna obrada DB izuzetaka i propagiranje otkazivanja | Kontrolisani ishodi bez izlaganja tajni |
| Ključ spoljnog identiteta | Par `(issuer, sub)` iz validiranog `id_token`-a, nikad email | `sub` je stabilan; email kod IdP-a može da se promeni |
| Prvo povezivanje (IDN-08) | Samo sa postojećim nalogom i samo preko emaila koji je IdP potvrdio (`email_verified = true`); nalog se nikad ne pravi automatski | Smanjuje rizik od preuzimanja naloga, uz poverenje u konfigurisanog IdP-a |
| Prvo povezivanje privilegovanog naloga | Potvrđen email je dovoljan samo za `Student` nalog. Za svaku drugu ulogu (`Teacher`, `Administrator` i svaku kasnije dodatu) tačan `(nalog, issuer, sub)` mora biti unapred odobren u `Identity:Federation:ApprovedLinks`. Nalog naveden u `Identity:AdminAccountIds` je privilegovan bez obzira na ulogu | Ko kontroliše email kod IdP-a ne može da preuzme privilegovan nalog; pravilo je fail-closed za nove uloge |
| OIDC tok | Authorization code + PKCE, `response_mode=query`, public klijent (bez client secret-a) | GET callback i jednokratni authorization code; nema client secret-a u Git-u |
| Test IdP | Keycloak u Docker-u, samo za lokalni razvoj (profil `oidc`) | Specifikacija ne traži integraciju sa stvarnim institucionalnim nalozima |
| Obrada poslovnih grešaka | Result pattern | Očekivani poslovni ishodi predstavljaju se rezultatima, a ne novim izuzecima |
| Obrada infrastrukturnih grešaka | Kontrolisana obrada očekivanih izuzetaka biblioteka | Predvidivo ponašanje i sprečavanje izdavanja sesije pri neuspehu |
| Otkazivanje operacije | Propagiranje otkazivanja preko `CancellationToken` | Otkazivanje se ne prikriva kao neuspešna autentikacija |
| Validacija konfiguracije | Odbijanje neispravne OIDC konfiguracije pri pokretanju | Sprečavanje rada sa nebezbednim podešavanjima |

## Podela rada

| Deo | Student | IDN-01 | IDN-08 |
|---|---|---|---|
| Domen i ugovori | Antonija | `RegistrationOutcome`, `RegisterAccountCommand/Result`, `IAccountRegistration` | `ExternalLogin`, `FederatedLoginOutcome`, `ExternalIdentity`, `FederatedLoginResult`, `IExternalIdentityLinker` |
| Prijava i endpointi | Antonija | admin endpoint i `CreateAccountPolicy` (zajedno sa timom) | `FederatedLoginService`, OIDC handler, `GET /api/auth/oidc/start`, callback |
| Baza | Nina | migracija `InitialAccounts` nad `AccountDbContext` (prvobitno skladište IDN-01, sada ga koristi samo IDN-04); unique indeks `ux_accounts_email` u `identity.accounts` potiče iz IDN-02 migracije `InitialIdentity` | tabela `identity.external_logins`, migracija `AddExternalLogins`, Keycloak realm i Docker profil |
| Servis | Milica | `AccountRegistrationService`, prebacivanje na `identity.accounts` | `ExternalIdentityLinker`, `Oidc:PublicOrigin`, usklađivanje sa ACC-05 |
| Testovi | Anđela | `AccountRegistrationIntegrationTests` (nad `identity.accounts` i `audit.audit_events`) | `ExternalIdentityLinkerTests`, `FederatedLoginServiceTests` |
| Frontend i dokumentacija | Jovana | `CreateAccountForm` | dugme „Sign in with external account (OIDC)“, poruka za `?oidc=failed`, ovaj dokument |

Individualni doprinos dodatnim unapređenjima proverava se kroz Git istoriju, commitove i pull requestove.

Završne izmene (PR #370 za IDN-08 i PR #372 za IDN-01, oba spojena merge commit-om):

| Student | Commit | Šta je urađeno |
|---|---|---|
| Antonija | `aae478af`, `acdfe18b` | IDN-08: obrada DB grešaka u `FederatedLoginService`, stroža validacija `Oidc:*`, ispravke posle review-a |
| Antonija | `06d254a1`, `056271d6`, `5acb7e0b` | IDN-01: ispravke posle review-a; usklađivanje dokumentacije IDN-01 i IDN-08; test opcionog resursa za `account.created` |
| Anđela | `e3c67f0e` | IDN-01: audit događaj `account.created` u katalogu i `CONTRACTS.md`, testovi ugovora |
| Anđela | `0b640322`, `74ca7347` | IDN-08: spajanje sa `main`-om; blokiran nalog bez nove veze (`AccountInactive`), `ExternalLogin.TryCreate`, `OidcLoginEvents` |
| Jovana | `31859931`, `6be24bd7` | IDN-01: nalog i audit u istoj transakciji, `Unavailable` (503), `IPasswordPolicy`, `IAccountRegistrationStore`; integracioni i HTTP testovi |
| Jovana | `e7ae679e` | IDN-08: OIDC callback na lokalnom HTTP-u (`ResponseMode = Query`, `SameSite=Lax`) |
| Nina | `7bd92f8f` | IDN-01: poruka za 503 u formi, `createAccount.test.ts` |
| Milica | dokumentacioni commit posle PR #370 i #372 | dopuna dokumentacije posle spajanja oba PR-a (testovi, demonstracija, doprinos) |
| Milica | `09ba6213`, `780717d1`, `4c6478c6` i ovaj commit | IDN-08: odobravanje prvog povezivanja privilegovanog naloga (`PrivilegedLinkRequiresApproval`, `IFederatedLinkApproval`, `Identity:Federation:ApprovedLinks`), linker i PostgreSQL testovi, dokumentacija |

## 1. Realizovana funkcionalnost i tok upotrebe

### IDN-01: administrator kreira nalog

1. Administrator se prijavljuje lozinkom (IDN-02) i otvara `/access-demo`, formu „Kreiranje naloga (administrator)“.
2. Forma šalje `POST /api/admin/accounts` sa `{ email, password }`.
3. ACC-05 middleware traži odluku za radnju `identity.account.create`. Pozivalac dolazi iz session kolačića, nikad iz zaglavlja ili tela. Dozvolu daje samo `CreateAccountPolicy` za naloge iz `Identity:AdminAccountIds`. Endpoint istog pozivaoca uzima preko `IAccessSubjectProvider`-a (izvor iz kog ACC-05 donosi odluku) i prosleđuje ga kao `RegisterAccountCommand.AdministratorId`; on je actor u audit zapisu. Telo zahteva ne može da ga promeni.
4. `AccountRegistrationService` normalizuje email, proverava format i dužine, primenjuje pravila lozinke (najmanje 12 znakova, veliko i malo slovo, broj, specijalan znak), hešira lozinku preko `IPasswordHasher` (BCrypt) i upisuje nalog u `identity.accounts` sa ulogom `Student`.
5. `IAccountRegistrationStore` otvara transakciju; `EfAccountRegistrationStore` proverava email i upisuje nalog. Heširanje se obavlja pre otvaranja transakcije.
6. `ITransactionalAuditWriter` upisuje `account.created` u istu transakciju, sa potvrđenim administratorom kao actor-om i ID-em novog naloga kao resource-om. Bez `Recorded` nema commit-a.
7. `201` se vraća tek po uspešnom commit-u. Nevalidan unos ili zauzet email evidentiraju se kao Failure u posebnoj transakciji; neuspešan audit odbijanja ne menja rezultat odbijanja.
8. Nalog odmah može da se prijavi lozinkom (IDN-02) i da se poveže sa spoljnim identitetom (IDN-08), jer sve tri komponente koriste istu tabelu.

| Status | Telo | Značenje |
|---|---|---|
| 201 | `{ id, correlationId }` | Nalog kreiran |
| 400 | `{ error: "invalid_input", errors[], correlationId }` | Nevalidan email ili lozinka |
| 401 / 403 | problem details sa `correlationId` | Pozivalac nije prijavljen / nije administrator |
| 409 | `{ error: "identifier_taken", correlationId }` | Email već postoji (i kad se razlikuje samo po velikim slovima ili razmaku) |
| 429 | `{ code: "rate_limited", message }` i zaglavlje `Retry-After` | SEC-04: previše zahteva za kreiranje naloga sa iste adrese (politika `identity-account-create`, podrazumevano 20 / 60 s, `RateLimiting__AccountCreate__*`); zahtev ne stiže do servisa, forma prikazuje koliko sekundi treba sačekati. Kvota je po IP adresi klijenta, kao kod ostalih Identity politika; iza reverse proxy-ja mora biti podešen `RateLimiting__KnownProxies` (ili `KnownNetworks`), inače svi administratori iza proxy-ja dele istu kvotu. Odbijanje ove politike ne piše audit događaj (`auth.login.throttled` i `auth.mfa.throttled` pripadaju svojim rutama). |
| 503 | Odgovor o nedostupnosti sa `correlationId` kada je dostupan | Kreiranje nije potvrđeno; kod prekida tokom commit-a ishod može biti nepoznat |

#### Audit i obrada grešaka (IDN-01)

| Ishod | Audit `account.created` | Ponašanje |
|---|---|---|
| Kreiran nalog | Success; actor administrator, resource novi nalog | Nalog i audit se potvrđuju zajedno |
| Nevalidan email | Failure: `invalid_email`, bez resource-a | 400 |
| Slaba lozinka | Failure: `weak_password`, bez resource-a | 400 |
| Zauzet email | Failure: `identifier_taken`, bez resource-a | 409 |
| Nedostupan audit pri kreiranju | Nema potvrđenog uspeha | Bez commit-a; 503 |
| DB greška | Uspeh se ne potvrđuje | 503; pri grešci commit-a ishod može biti nepoznat |

Audit odbijanja je best-effort; pristup odbijen u ACC-05 ne stiže do servisa registracije. Ugovor `account.created` je predložen za potvrdu Tima 12 u [CONTRACTS.md](../audit/CONTRACTS.md).

Servis ne zna za EF Core ni Npgsql. EfAccountRegistrationStore prepoznaje samo UniqueViolation za ux_accounts_email i vraća AccountInsertOutcome.EmailTaken; ostala narušavanja ograničenja i greške baze baca dalje. Servis ih prepoznaje preko IDatabaseFailureDetector (EfDatabaseFailureDetector: DbException, DbUpdateException i InvalidOperationException sa neposrednim unutrašnjim DB izuzetkom) i vraća Unavailable. Otkazivanje se propagira, a neočekivane programerske greške se ne prikrivaju. `DisposeAsync` oslobađa transakciju i čisti praćene entitete kada commit nije potvrđen. `ChangeTracker.Clear()` nije rollback baze.

Pri 503 frontend prikazuje: „Servis trenutno nije dostupan. Proverite da li je nalog kreiran, pa pokušajte ponovo.“ Lozinka se briše iz stanja forme posle slanja; correlation ID se prikazuje ako je dostupan.

Ugovor za druge module:

```csharp
ValueTask<RegisterAccountResult> RegisterAsync(RegisterAccountCommand command, CancellationToken ct = default);
```

### IDN-08: prijava preko spoljnog naloga

1. Korisnik na `/login` klikne **Sign in with external account (OIDC)**. Dugme je običan link na `GET /api/auth/oidc/start`.
2. API preusmerava na IdP (Keycloak) sa `state`, `nonce` i PKCE izazovom.
3. Posle prijave IdP vraća pregledač GET zahtevom (`response_mode=query`) na `/api/auth/oidc/callback?code=...`. Adresa za povratak dolazi iz `Oidc:PublicOrigin`, ne iz `Host` zaglavlja.
4. OIDC handler razmenjuje `code` + `code_verifier` za `id_token` i obavlja validaciju potpisa, `iss`, `aud`, isteka, `nonce` i `state`.
5. `FederatedLoginService` čita `(iss, sub, email, email_verified)` iz validiranog tokena i poziva `ExternalIdentityLinker`:
   - poznat `(issuer, sub)` → isti nalog kao ranije, uz ažuriranje `last_login_at` u redovnom toku ponovljene prijave;
   - nepoznat identitet → povezuje se sa postojećim aktivnim nalogom istog, potvrđenog emaila; provera statusa i upis veze zaštićeni su transakcijom i zaključavanjem reda `FOR SHARE`;
   - nepoznat identitet za nalog koji nije `Student` → povezuje se samo ako je tačan `(nalog, issuer, sub)` unapred odobren (`IFederatedLinkApproval`), inače `PrivilegedLinkRequiresApproval` i ništa se ne upisuje; naredne prijave koriste sačuvanu vezu `(issuer, sub)` bez ponovne provere odobrenja;
   - nevalidan identitet ili nedozvoljeno povezivanje → odbijanje;
   - očekivana infrastrukturna greška pri povezivanju → `Unavailable`.
6. Proverava se rezultat povezivanja. Uspešan rezultat mora sadržati validan identifikator unutrašnjeg naloga.
7. Proverava se MFA stanje naloga i politika uloge:
   - `MfaPending` ako je MFA uključen ili obavezan za ulogu;
   - `Active` ako MFA nije potreban;
   - `Unavailable` ako MFA stanje nije moguće pročitati.
8. `ISessionCreator` kreira platformsku sesiju. Blokirani ili arhivirani nalozi ne mogu dobiti sesiju.
9. Uspešna prijava evidentira se kroz `IdentityAuditProducer`, događaj `auth.login`.
10. Ako audit uspešne prijave nije evidentiran, korisniku se ne izdaje token. Sistem pokušava opoziv novokreirane sesije.
11. Ako opoziv sesije ne uspe, problem se evidentira kroz strukturisani log, bez izlaganja osetljivih podataka.
12. Uspeh: isti `SecurityLab.Session` kolačić kao kod prijave lozinkom (IDN-02), pa preusmerenje na `/`. Dalji pristup zavisi od nivoa autentikacije sesije.
    Za `MfaPending` sesiju preusmerenje ide na `/login?mfa=enroll` (uloga traži MFA, a nalog ga nema) ili na `/login?mfa=verify` (nalog ima MFA i unosi kod). Vidi „MFA posle OIDC prijave“ ispod.
13. Odbijanje: preusmerenje na `/login?oidc=failed` i jedna generička poruka. Tehnički razlozi se ne prikazuju korisniku.

#### MFA posle OIDC prijave (IDN-06, #435)

OIDC odgovor je preusmeravanje, pa klijent ne dobija `mfaRequired` i `mfaEnrollmentRequired` u telu odgovora kao kod prijave lozinkom. Umesto toga backend parametrom `?mfa=` kaže koji ekran treba prikazati.

- **Izbor ekrana:** `/login` čita `?mfa=` (`useOidcMfaRedirect`) i bira samo ekran: `enroll` → `RequiredMfaEnrollment`, `verify` → `MfaVerificationForm`. Svaka druga vrednost se ignoriše i prikazuje se obična forma. Ako su prisutne obe vrednosti, enrollment ima prednost, kao kod `LoginForm`.
- **Isti tok kao kod prijave lozinkom:** URL samo uključuje postojeća stanja (`onMfaEnrollmentRequired`, `onMfaRequired`). Posle enrollment-a sledi verifikacija koda, a posle verifikacije `completeSignIn` (IDN-02, US-21). Nova logika za enrollment i verifikaciju ne postoji.
- **Backend je jedini izvor odluke:** vrednost iz URL-a se nikad ne prikazuje i ne šalje. Frontend ne pita `/api/auth/me` da li je sesija `MfaPending`, jer ta adresa za takvu sesiju vraća `401`. Lažiran `?mfa=` bez `MfaPending` sesije samo otvara MFA ekran: za `enroll` prvi zahtev ide kad korisnik klikne „Set up authenticator“, a za `verify` kad pošalje kod. Taj zahtev dobija `401 session_invalid`, i korisnik se kroz `onSessionExpired` vraća na formu za lozinku.
- **Čišćenje URL-a:** `?mfa=` se uklanja zamenom trenutnog unosa u istoriji (`replace`, bez novog unosa) posle uspešne verifikacije, posle isteka sesije i posle „Start sign-in again“. Zato osvežavanje stranice ili dugme „nazad“ ne otvaraju MFA korak ponovo. Ostali parametri i `from` stanje rutera ostaju.
- `/login?oidc=failed` radi kao ranije.

| Ishod | Odgovor klijentu | Audit `reasonCode` / obrada |
|---|---|---|
| `Linked` / `NewlyLinked`, uz uspešne ostale provere | sesija, 302 na `/` (`Oidc:SuccessRedirect`) | `auth.login` Success |
| Isto, ali sesija `MfaPending` jer nalog ima uključen MFA | `MfaPending` sesija, 302 na `/login?mfa=verify` (`Oidc:MfaVerifyRedirect`) | `auth.login` Success |
| Isto, ali uloga zahteva MFA, a nalog ga nema (US-19) | `MfaPending` sesija, 302 na `/login?mfa=enroll` (`Oidc:MfaEnrollRedirect`) | `auth.login` Success |
| `EmailNotVerified` | `/login?oidc=failed` | `oidc_email_not_verified` |
| `NoMatchingAccount` | `/login?oidc=failed` | `oidc_no_account` |
| `AccountAlreadyLinked` | `/login?oidc=failed` | `oidc_account_already_linked` |
| `InvalidIdentity` | `/login?oidc=failed` | `oidc_invalid_identity` |
| Blokiran ili arhiviran nalog pri prvom povezivanju | `/login?oidc=failed` | `oidc_account_inactive` |
| `PrivilegedLinkRequiresApproval`: prvo povezivanje naloga koji nije `Student`, bez unapred odobrene veze | `/login?oidc=failed` | `oidc_privileged_link` |
| Blokiran ili arhiviran nalog sa postojećom vezom (odbijanje u Sessions modulu) | `/login?oidc=failed` | `account_inactive` |
| Greška u protokolu | `/login?oidc=failed` | `oidc_remote_failure` |
| Korisnik odbio autorizaciju kod IdP-a | `/login?oidc=failed` | `oidc_access_denied` |
| Nedostupna baza pri povezivanju identiteta | `/login?oidc=failed` | `oidc_link_unavailable` |
| Nekonzistentan rezultat povezivanja | `/login?oidc=failed` | `oidc_invalid_link_result` |
| Nedostupno MFA stanje | `/login?oidc=failed` | `mfa_unavailable` |
| Nedostupno skladište sesija | `/login?oidc=failed` | `session_unavailable` |
| Neuspešno evidentiranje uspešne prijave | `/login?oidc=failed`, bez izdavanja tokena | Pokušaj opoziva sesije |
| Neuspešan opoziv sesije | `/login?oidc=failed`, bez izdavanja tokena | Strukturisani log infrastrukturnog problema |
| Očekivana DB greška na granici callback-a | `/login?oidc=failed` | `oidc_callback_unavailable` |
| Uspešan rezultat bez sesije | `/login?oidc=failed` | `oidc_invalid_session_result` |

Audit reason code predstavlja razlog koji se prosleđuje Audit modulu. Trajno evidentiranje zavisi od dostupnosti audit infrastrukture.

Ugovor za druge module:

```csharp
Task<FederatedLoginResult> ResolveAsync(
    ExternalIdentity identity,
    CancellationToken ct = default);
```

## Arhitektura komponente

Čvorovi predstavljaju interfejse, klase i skladišta podataka iz implementacije.

```mermaid
flowchart LR
  ADMIN[Admin client CreateAccountForm] -->|POST /api/admin/accounts| EP[AccountEndpoints]
  EP --> ACCD1[IAccessDecision identity.account.create]
  ACCD1 --> POL1[CreateAccountPolicy]
  EP --> SUBJ[IAccessSubjectProvider subjekat iz sesije]
  EP --> REG[IAccountRegistration AccountRegistrationService]
  REG --> HASH[IPasswordHasher BCrypt]
  REG --> STORE[IAccountRegistrationStore EfAccountRegistrationStore]
  STORE --> DB2[(PostgreSQL identity.accounts)]
  REG --> TAW[ITransactionalAuditWriter]
  STORE -.->|ista DB transakcija| TAW
  TAW --> DB4
  LNK --> DB5[(PostgreSQL identity.external_logins)]

  USER[Login stranica OidcLoginButton] -->|GET /api/auth/oidc/start| OC[OidcController]
  OC --> ACCD2[IAccessDecision identity.login]
  ACCD2 --> POL2[PublicAuthenticationPolicy]
  OC -->|Challenge| H[OpenIdConnectHandler]
  H <-->|code + PKCE / id_token| KC[Keycloak IdP]
  H -->|OnTicketReceived| EV[OidcLoginEvents]
  EV -->|validiran principal| FLS[IFederatedLoginService FederatedLoginService]
  FLS --> LNK[IExternalIdentityLinker ExternalIdentityLinker]
  LNK -->|prvo povezivanje: transakcija i FOR SHARE| DB2
  FLS --> MFA[IMfaCredentialsStore]
  FLS --> MFAP[IMfaPolicy]
  FLS --> SC[ISessionCreator]
  SC --> SS[ISessionStore]
  SS --> DB3[(PostgreSQL identity.sessions)]
  FLS --> AP[IdentityAuditProducer]
  AP --> AW[ITrustedAuditWriter]
  AW --> DB4[(PostgreSQL audit.audit_events)]
  FLS -.->|pokusaj opoziva ako audit ne uspe| SM[ISessionManager]
  SM --> DB3
  FLS -.->|infrastrukturne greske| LOG[ILogger]
  EV -.->|greske callback-a| LOG
```

| Interfejs | Implementacija | Modul / vlasnik | Uloga |
|---|---|---|---|
| `IAccessDecision` | `DefaultDenyAccessDecision` + `CreateAccountPolicy`, `PublicAuthenticationPolicy` | Platform.Access (ACC-05) | Odluka pre svakog endpointa |
| `IAccessSubjectProvider` | `ResolverAccessSubjectProvider` | Platform.Identity (`Interfaces/Access`, `Services/Access`) | Pozivalac iz session kolačića, nikad iz zahteva |
| `IAccountRegistration` | `AccountRegistrationService` | Platform.Identity (IDN-01) | Validacija, heširanje, koordinacija transakcije i audita |
| `IAccountRegistrationStore` | `EfAccountRegistrationStore` | Platform.Identity | Provera emaila, upis i upravljanje transakcijom |
| `IDatabaseFailureDetector` | `EfDatabaseFailureDetector` | Platform.Identity (`Interfaces/Failures`, `Persistence/Failures`) | Prepoznavanje očekivanih grešaka baze za IDN-01 i IDN-08, bez zavisnosti servisa od EF Core-a i Npgsql-a |
| `ITransactionalAuditWriter` | Audit modul | AUD-01 | Upis `account.created` u prosleđenu transakciju |
| `IPasswordHasher` | `BCryptPasswordHasher` | Platform.Identity (IDN-02) | Isti heš pri kreiranju naloga (IDN-01) i proveri lozinke pri prijavi |
| `IFederatedLoginService` | `FederatedLoginService` | Platform.Identity (IDN-08) | Validiran principal → nalog → MFA → sesija i audit |
| `IExternalIdentityLinker` | `ExternalIdentityLinker` | Platform.Identity (IDN-08) | `(issuer, sub)` → tačno jedan nalog |
| `IFederatedLinkApproval` | `ConfiguredFederatedLinkApproval` | Platform.Identity (IDN-08) | Da li prvo povezivanje sme da se upiše: `Student` uvek, ostale uloge samo uz unapred odobren `(nalog, issuer, sub)` |
| `IMfaCredentialsStore` | MFA skladište | IDN-06 | Čitanje MFA stanja naloga |
| `IMfaPolicy` | MFA politika | IDN-06 / US-19 | Provera obaveznog MFA prema ulozi |
| `ISessionCreator`, `ISessionStore`, `ISessionManager` | `StoreSessionCreator`, `SessionStore`, `SessionManager` | IDN-02, IDN-03 | Sesija, provera statusa naloga, opoziv |
| `ITrustedAuditWriter` | Audit modul | AUD-01 | Trajni audit zapis `auth.login` |
| `ILogger<FederatedLoginService>`, `ILogger<OidcLoginEvents>` | ASP.NET Core logging infrastruktura | Platform.Identity (`FederatedLoginService`), Platform.Api (`OidcLoginEvents`) | Strukturisano logovanje infrastrukturnih grešaka i neuspešnog opoziva sesije |
| `OpenIdConnectEvents` | `OidcLoginEvents` | Platform.Api (IDN-08) | Obrada callback-a, audit odbijanja, izdavanje platformskog kolačića i preusmerenje |

Ostali moduli identitet naloga treba da dobijaju kroz odgovarajuće ugovore, bez direktnog pristupa internim tabelama drugog modula.

## Dijagram toka podataka (DFD)

Procesi su označeni interfejsom koji ih izvršava. Granice poverenja razdvajaju pregledač, serversku platformu i spoljnog pružaoca identiteta.

```mermaid
flowchart LR
  ADMIN[Administrator]
  USER[Korisnik]
  IDP[Spoljni IdP Keycloak]

  subgraph CLIENT["Granica poverenja: pregledač"]
    FORM[CreateAccountForm]
    PAGE[Login stranica]
  end

  subgraph SERVER["Granica poverenja: serverska platforma"]
    P1[1 IAccessDecision ACC-05]
    P2[2 IAccountRegistration]
    P3[3 OpenIdConnectHandler]
    P4[4 IFederatedLoginService]
    P5[5 IExternalIdentityLinker]
    P6[6 ISessionCreator]
    P7[7 ITrustedAuditWriter]
    P8[8 MFA provera]
    P9[9 ISessionManager]
    P10[10 ILogger]
    P11[11 IAccountRegistrationStore]
    P12[12 ITransactionalAuditWriter]
    D2[(identity.accounts)]
    D3[(identity.external_logins)]
    D4[(identity.sessions)]
    D5[(audit.audit_events)]
  end

  ADMIN -->|email, lozinka| FORM -->|HTTPS POST + session kolačić| P1
  P1 -->|Allow| P2
  P2 -->|normalizovan email, BCrypt heš, uloga Student| P11 --> D2
  P2 -->|account.created, actor, resource ili reasonCode| P12 --> D5
  P11 -.->|ista transakcija za uspeh| P12
  P2 -->|201 400 409 503 bez tajni| FORM

  USER --> PAGE -->|GET /api/auth/oidc/start| P1
  P1 -->|Allow| P3
  P3 -->|302 state, nonce, PKCE| IDP
  IDP -->|code preko pregledača| P3
  P3 <-->|code + verifier / id_token| IDP
  P3 -->|iss, sub, email, email_verified| P4
  P4 --> P5
  P5 <-->|veza po issuer + sub| D3
  P5 <-->|nalog po potvrđenom emailu, FOR SHARE u transakciji| D2
  P5 -->|accountId ili odbijanje| P4

  P4 -->|provera MFA stanja i politike| P8
  P8 -->|nivo autentikacije ili odbijanje| P4

  P4 -->|accountId i authLevel| P6
  P6 -->|heš tokena sesije| D4
  P4 -->|auth.login + reasonCode| P7
  P7 --> D5

  P4 -->|ako audit ne uspe| P9
  P9 -->|pokusaj opoziva| D4
  P9 -->|rezultat opoziva| P4
  P4 -->|neuspeh opoziva bez tajni| P10

  P4 -->|session kolačić ili oidc=failed| PAGE
```

**Procesi:**

1. **`IAccessDecision`:** default-deny. Dozvoljava `identity.account.create` samo administratoru, a `identity.login` (pokretanje OIDC prijave) svima, uz rate limiting.
2. **`IAccountRegistration`:** normalizacija i validacija, heš preko `IPasswordHasher` (BCrypt), upis u `identity.accounts` uz unique indeks `ux_accounts_email`.
3. **`OpenIdConnectHandler`:** biblioteka obavlja validaciju OIDC tokena i protokolskih parametara.
4. **`IFederatedLoginService`:** čita claim-ove iz validiranog tokena, proverava rezultat povezivanja, koordinira MFA, sesiju i audit. Očekivane infrastrukturne greške obrađuju se kontrolisano.
5. **`IExternalIdentityLinker`:** `(issuer, sub)` mapira se na jedan nalog; prvo povezivanje samo preko potvrđenog emaila i uz aktivan nalog. Transakcija sa `FOR SHARE` štiti proveru statusa i upis veze; nikad ne pravi nalog automatski.
6. **`ISessionCreator`:** kreira sesiju kao kod prijave lozinkom, uz odgovarajući nivo autentikacije. Blokiran ili arhiviran nalog ne dobija sesiju.
7. **`ITrustedAuditWriter`:** evidentira uspešne i neuspešne prijave. Ako audit uspešne prijave ne može biti trajno evidentiran, korisniku se ne izdaje token sesije i pokušava se opoziv novokreirane sesije.
8. **MFA provera:** određuje da li sesija može biti `Active` ili mora ostati `MfaPending`. Nedostupno MFA stanje sprečava kreiranje sesije.
9. **`ISessionManager`:** pokušava opoziv sesije kada evidentiranje uspešne prijave ne uspe.
10. **`ILogger`:** evidentira neuspešan opoziv sesije, bez zapisivanja tokena, lozinke ili drugih osetljivih podataka.

11. **`IAccountRegistrationStore`:** upravlja PostgreSQL transakcijom i upisom naloga.
12. **`ITransactionalAuditWriter`:** upisuje audit kreiranja u istu transakciju; audit odbijanja koristi zasebnu transakciju.

Identitet i uloga iz zaglavlja, tela i query stringa se ne koriste kao dokaz identiteta pozivaoca.

## 2. Povezivanje sa drugim modulima

| Modul / zahtev | Interfejs koji koristimo | Šta dobijamo |
|---|---|---|
| ACC-05 (Access) | `[RequireAccess]`, `IAccessDecision`, `CreateAccountPolicy`, javna radnja `identity.login` | Default-deny provera pristupa; `/api/auth/oidc/start` koristi istu radnju i politiku kao `POST /api/auth/login` |
| IDN-02 (prijava i sesije) | `ISessionCreator`, `ISessionManager`, `SessionCookie` | OIDC prijava koristi isti mehanizam sesije i kolačića kao prijava lozinkom; odjava radi isto |
| IDN-03 (statusi naloga) | provera statusa u `SessionStore` | Blokiran ili arhiviran nalog ne dobija sesiju ni preko OIDC-a |
| IDN-05 (rate limiting) | politika `RateLimitPolicies.Login` | Ograničen broj pokretanja OIDC prijave |
| IDN-06 / US-19 (MFA) | `IMfaCredentialsStore`, `IMfaPolicy` | Određivanje nivoa autentikacije sesije i primena MFA politike |
| AUD-01 / ADM-01 (IDN-01) | `ITransactionalAuditWriter`, `account.created` | Atomarni upis uspešnog kreiranja i audita; pokušaj evidencije poslovnih odbijanja |
| AUD-01 (Audit) | `IdentityAuditProducer`, događaj `auth.login` | Evidentiranje uspešnih i neuspešnih prijava; neuspešan audit uspešne prijave sprečava izdavanje tokena i pokreće pokušaj opoziva sesije |

Demonstracija veza je u odeljku 4: posle uspešne OIDC prijave `/api/auth/me` vraća isti nalog kada je sesija na odgovarajućem nivou autentikacije, blokiran nalog se odbija, a dostupna audit infrastruktura evidentira `auth.login` događaje.

### Preostala ograničenja
- **IDN-01, nepoznat ishod commit-a:** pri prekidu konekcije tokom potvrde transakcije odgovor 503 ne garantuje da nalog nije kreiran. Administrator treba da proveri stanje pre ponovnog pokušaja.
- **Audit odbijanja:** trajni zapis odbijanja zavisi od dostupnosti audita. Potvrda ugovora od Tima 12 je preostala.
- **SSO odjava:** odjava opoziva lokalnu platformsku sesiju, ali ne završava nužno sesiju kod IdP-a. Sledeća OIDC prijava može koristiti postojeću SSO sesiju. Federativna odjava kod IdP-a nije implementirana.
- **Postojeći nalozi iz starog skladišta:** redovi iz `identity.AspNetUsers` ne prenose se automatski u `identity.accounts`. Nalozi koji postoje samo u starom skladištu ne mogu da se prijave i potrebno ih je ponovo kreirati preko administratorske forme.
- **Uloga novog naloga:** admin forma šalje samo email i lozinku, pa nov nalog uvek dobija ulogu `Student`. Izbor uloge pri kreiranju nije implementiran.
- **IDN-04 (drugi tim):** `PasswordChangeService` i dalje menja lozinku preko ASP.NET Identity-ja u `identity.AspNetUsers`, dok prijava čita `identity.accounts`. Ispravka je u nadležnosti tima za IDN-04; `AccountDbContext` je zbog njih zadržan.
- **Administratori za IDN-01** se zadaju u konfiguraciji (`Identity:AdminAccountIds`), ne preko uloge naloga. Zato pravilo prvog povezivanja (`ConfiguredFederatedLinkApproval`) i nalog iz te liste tretira kao privilegovan, čak i kada mu je uloga `Student`.
- **MFA (IDN-06, US-19):** OIDC prijava primenjuje istu politiku kao prijava lozinkom: sesija je `MfaPending` kada nalog ima uključen MFA ili njegova uloga traži MFA (`Identity:Mfa:RequiredForRoles`), inače `Active`. Ako se MFA stanje ne može pročitati, sesija se ne pravi. OIDC odgovor je preusmeravanje, pa klijent polje `mfaEnrollmentRequired` ne dobija; ekran za taj tok je posao frontenda.
- **IdP:** podržan je jedan IdP iz konfiguracije. Keycloak služi samo za lokalni razvoj; za produkciju je potreban HTTPS `Authority` i `PublicOrigin` (proverava se pri startu).
- **Povezivanje naloga** radi automatski pri prvoj prijavi samo za `Student` naloge; za ostale uloge potrebna je unapred odobrena veza u konfiguraciji, čija izmena zahteva restart API-ja. Odobrenje iz postojeće lokalne sesije (korisnik prijavljen lozinkom i MFA-om potvrđuje vezu), ručno povezivanje i raskidanje veze iz korisničkog interfejsa nisu implementirani.
- **Veze nastale pre pravila o odobravanju:** pravilo važi samo kada veza ne postoji. Privilegovan nalog koji je povezan pre ovog pravila i dalje se prijavljuje preko sačuvane veze `(issuer, sub)`. Posle deploy-a administrator treba da pregleda postojeće veze nastavničkih i administratorskih naloga:
    `SELECT a.id, a.email, a.role, e.issuer, e.subject, e.linked_at FROM identity.external_logins e JOIN identity.accounts a ON a.id = e.account_id WHERE a.role <> 'Student' OR a.id IN ('<id-iz-AdminAccountIds>', ...);`

    U `IN (...)` se upisuju sve vrednosti iz `Identity:AdminAccountIds` za to okruženje (u Development-u `11111111-1111-1111-1111-111111111111`). Nalog sa te liste je privilegovan i kada mu je uloga `Student`, pa bez ovog uslova njegova stara veza ne bi bila prikazana.
  Sumnjiva veza se uklanja ručno iz baze; raskidanje veze iz korisničkog interfejsa nije implementirano.
- **Promena uloge posle povezivanja:** uloga se proverava samo pri prvom povezivanju. Student koji je povezan pa kasnije unapređen zadržava vezu. Tok za promenu uloge trenutno ne postoji; kada bude dodat, treba da proveri i postojeće spoljne veze.
- **Student sa obaveznim MFA:** ako `Identity:Mfa:RequiredForRoles` sadrži `Student`, put OIDC → `MfaPending` → obavezno podešavanje MFA bez lozinke ostaje otvoren za studentske naloge. To je prihvaćeno po dizajnu: za studentski nalog potvrđen email kod IdP-a je dovoljan dokaz identiteta.
- **Transakcijska konzistentnost sesije i audita:** ako evidentiranje uspešne prijave ne uspe, token sesije se ne izdaje korisniku. Sistem pokušava opoziv novokreirane sesije, a neuspešan opoziv evidentira kroz strukturisani log. Ako skladište sesija nije dostupno, nije garantovano da je sesija opozvana u bazi. Potpuna atomarnost kreiranja sesije i audit zapisa zahteva koordinaciju sa modulima za sesije i audit.

## 3. Testovi i bezbednost

### Testovi i rezultati

```powershell
# IDN-01
dotnet test backend/Platform.Identity.Tests -c Release --filter "Category=IDN-01"
dotnet test backend/Platform.Identity.Tests -c Release --filter "FullyQualifiedName~AccountRegistrationIntegrationTests"

# Svi IDN-08 testovi
dotnet test backend/Platform.Identity.Tests -c Release --filter "Category=IDN-08"

# Federativni servis
dotnet test backend/Platform.Identity.Tests -c Release --filter "FullyQualifiedName~FederatedLoginServiceTests"

# PostgreSQL integracioni testovi
dotnet test backend/Platform.Identity.Tests -c Release --filter "FullyQualifiedName~ExternalIdentityLinkerTests"

# Validacija OIDC konfiguracije
dotnet test backend/Platform.Identity.Tests -c Release --filter "FullyQualifiedName~OidcFederationOptionsTests"

# Obrada OIDC događaja i registrovana middleware podešavanja
dotnet test backend/Platform.Identity.Tests -c Release --filter "FullyQualifiedName~OidcLoginEventsTests|FullyQualifiedName~OidcFederationRegistrationTests"

# Kompletan Identity testni projekat
dotnet test backend/Platform.Identity.Tests -c Release

# Access integracija
dotnet test backend/Platform.Access.Tests --filter "FullyQualifiedName~ApiEndpointCoverageTests|FullyQualifiedName~AccountEndpointAccessTests"

# IDN-01 preko HTTP-a (sesija, ACC-05, CSRF)
dotnet test backend/Platform.Identity.Tests -c Release --filter "FullyQualifiedName~CreateAccountEndpointIntegrationTests"

# Audit ugovor account.created
dotnet test backend/Platform.Audit.Tests -c Release --filter "FullyQualifiedName~AccountCreatedAuditContractTests|FullyQualifiedName~AuditEventCatalogTests"

# Frontend IDN-01 i IDN-08
cd frontend
npm test -- OidcLogin createAccount login/page
```

Testovi nad PostgreSQL-om koriste Testcontainers, pa mora da radi Docker Desktop.

Lokalna provera IDN-08 za PR #370 (1. decembar 2026, Release): **148/148 uspešnih, 0 neuspešnih, 0 preskočenih**, trajanje 32,7 s. Kompajliranje testnog projekta i njegovih zavisnosti je uspešno, uz jedno upozorenje `CS8602` u `LoginLoggingIntegrationTests.cs`. U logu je potvrđeno izvršavanje parametrizovanog SQL upita sa `FOR SHARE`.

Ovaj rezultat ne predstavlja potvrdu kompletnog solution build-a, svih Identity regresionih testova, frontend testova ili novog CI izvršavanja. Njihove rezultate evidentirati u PR-u nakon izvršavanja.

### Mapiranje na kriterijume prihvatanja

| Kriterijum | Kako je ispunjeno | Dokaz (test) |
|---|---|---|
| **IDN-01:** kreira se jedinstven nalog | `Guid` kao `Id`, unique indeks na normalizovanom emailu | `Register_ValidInput_ShouldCreateActiveStudentAccountWithHashedPassword` |
| IDN-01: duplikat se odbija | provera + `UniqueViolation` za `ux_accounts_email` | `Register_SameEmailTwice_ShouldReturnIdentifierTakenTheSecondTime`, `Register_EmailDifferingOnlyInCaseAndWhitespace_ShouldReturnIdentifierTaken` |
| IDN-01: trka pet zahteva | unique indeks u bazi; jedan nalog, jedan Success i četiri Failure audit zapisa | `Register_ConcurrentRequestsWithSameEmail_ShouldCreateExactlyOneAccount` |
| IDN-01: identifikator se ne dodeljuje ponovo | nalozi se ne brišu; arhiviran i blokiran nalog zadržavaju email | `Register_EmailOfExistingAccount_ShouldReturnIdentifierTaken_WhateverItsStatus` (Active, Blocked, Archived) |
| IDN-01: nevalidan unos | validacija emaila i lozinke | `Register_InvalidEmail_ShouldReturnInvalidInput_AndCreateNoAccount`, `Register_WeakPassword_ShouldReturnInvalidInput_AndCreateNoAccount`, `Register_PasswordLongerThan128Characters_ShouldReturnInvalidInput_AndCreateNoAccount` |
| IDN-01: nalog radi u celoj platformi | jedno skladište `identity.accounts` | `Register_ValidInput_ShouldCreateAccountThatCanLogIn`, `Register_ValidInput_ShouldCreateAccountThatTheFirstOidcLoginLinks_AndRepeatLoginReturnsSameAccount` |
| IDN-01: samo administrator | `CreateAccountPolicy` preko ACC-05 | `Admin_can_create_account_through_central_access_policy`, `Authenticated_non_admin_cannot_create_account` |
| **IDN-08:** ponovljeni identitet → jedan nalog | traženje po `(issuer, sub)` | `RepeatedLogin_ReturnsTheSameAccount_WithoutASecondLink`, `RepeatedLogin_AfterTheEmailChangedAtTheProvider_StillMapsToTheSameAccount` |
| IDN-08: bez dupliranja | unique indeks `(issuer, subject)` | `ConcurrentFirstLogins_OfTheSameIdentity_CreateExactlyOneLink`, `Database_RejectsADuplicateIssuerSubject_EvenWithoutTheService` |
| IDN-08: zaštita prvog povezivanja | samo potvrđen email kod konfigurisanog IdP-a | `FirstLogin_WithUnverifiedEmail_IsRefused_AndNothingIsStored`, `FirstLogin_WithoutEmail_IsRefused`, `EmailIsVerifiedOnlyWhenTheClaimIsTrue` |
| IDN-08: bez automatskih naloga | nepoznat email se odbija | `FirstLogin_WithUnknownEmail_IsRefused_AndNoAccountIsCreated` |
| IDN-08: privilegovan nalog samo uz odobrenje | bez odobrenja nema veze; odobrena veza radi; naredne prijave koriste `(issuer, sub)` | `ResolveAsync_FirstLoginOfPrivilegedAccountWithoutApproval_IsRefused_AndStoresNoLink`, `ResolveAsync_ApprovedFirstLoginOfTeacher_LinksAndReturnsTeacherRole`, `ResolveAsync_RepeatedLoginOfTeacher_UsesTheStoredLink_WithoutTheApproval`, `ResolveAsync_ApprovalForAnotherSubject_IsRefused_AndStoresNoLink`, `ResolveAsync_RefusedPrivilegedLink_LeavesNothingBehind_SoALaterApprovalLinks` |
| IDN-08: pravilo i konfiguracija odobrenja | `Student` uvek; ostale uloge samo uz tačno poklapanje; neispravna lista zaustavlja start | `ConfiguredFederatedLinkApprovalTests` (uključujući `AllowsFirstLink_UnknownFutureRole_WithoutApproval_IsRefused`), `FederatedLinkApprovalOptionsTests` |
| IDN-08: registracija i start | `AddIdentityModule` registruje pravilo, vezuje `Identity:Federation:ApprovedLinks`, a neispravna lista zaustavlja start (`ValidateOnStart`) | `FederatedLinkApprovalRegistrationTests` |
| IDN-08: administrator iz konfiguracije | nalog iz `Identity:AdminAccountIds` se ne povezuje automatski ni kada je `Student` | `AllowsFirstLink_StudentListedInAdminAccountIds_WithoutApproval_IsRefused`, `AddIdentityModule_AccountInAdminAccountIds_RefusesItsFirstLinkEvenAsStudent` |
| IDN-08: jedan identitet po IdP-u | unique indeks `(account_id, issuer)` | `SecondIdentity_FromTheSameIssuer_ForAnAlreadyLinkedAccount_IsRefused`, `SameSubject_FromAnotherIssuer_IsADifferentIdentity` |
| IDN-08: lažan ili neispravan identitet | `sub` mora imati `iss` iz validiranog tokena | `MissingIssuerOrSubject_IsInvalid`, `TooLongSubject_IsInvalid`, `MissingSubject_IsRefused_WithoutCallingTheLinker`, `SubjectWithoutTokenIssuer_IsRefused` |
| IDN-08: generičan odgovor i blokiran nalog | generičko odbijanje i IDN-03 provera | `RefusedIdentity_GetsTheGenericAnswer_AndNoSession`, `BlockedAccount_GetsNoSession_AndTheAuditNamesTheConfirmedAccount` |
| IDN-08: neuspešan audit | nema izdavanja tokena i pokušava se opoziv | `SuccessThatCannotBeAudited_RevokesTheNewSession` |
| IDN-08: UI ne prikazuje podatke iz URL-a | samo fiksna poruka za `oidc=failed` | `OidcLogin.test.tsx` |
| IDN-06 posle OIDC prijave: `?mfa=` bira samo ekran | `enroll` → enrollment → verifikacija, `verify` → verifikacija, nepoznata vrednost → obična forma; lažiran URL → `401 session_invalid` → forma za lozinku; `?mfa=` uklonjen sa `replace` | `login/page.test.tsx`, `LoginPage MFA step after an OIDC login (#435)` |
| ACC-05: svaka ruta ima tačno jednu radnju | `[RequireAccess]` na endpointima prema pravilima projekta | `ACC05_Every_real_route_has_exactly_one_access_requirement` |

### Dodatni IDN-01 regresioni scenariji

| Scenario | Dokaz (test) |
|---|---|
| Uspešan audit sa administratorom i novim nalogom | `Register_ValidInput_ShouldWriteOneSuccessAuditRecord_WithAdministratorAndNewAccount` |
| Odbijanje i stabilni reason codes | `Register_SameEmailTwice_ShouldWriteFailureAuditRecord_WithIdentifierTaken`, `Register_InvalidInput_ShouldWriteFailureAuditRecord_WithReasonCode` |
| Nedostupan audit | `Register_AuditUnavailable_ShouldReturnUnavailable_AndCreateNoAccount` |
| Otkazivanje posle audit upisa | `Register_CancelledAfterAuditWrite_RollsBackAccountAndAudit` |
| Stvarni prekid PostgreSQL konekcije pre INSERT-a | `Register_PostgresConnectionTerminatedBeforeInsert_ReturnsUnavailableAndStoresNothing` |
| Direktni i umotani DB izuzeci | `Register_AuditDatabaseFailure_ReturnsUnavailableAndRollsBack`, `Register_RefusalAuditDatabaseFailure_PreservesInvalidInput` |
| Precizna obrada unique konflikta | `Register_UniqueViolation_OnlyEmailIndexMeansIdentifierTaken` |
| Pet konkurentnih zahteva | `Register_ConcurrentRequestsWithSameEmail_ShouldCreateExactlyOneAccount`: jedan nalog, jedan Success i četiri Failure audit zapisa |
| Nema potvrđenog administratora | `Register_WithoutAdministrator_ShouldReturnUnavailable_AndCreateNoAccount` |
| HTTP tok sa pravom sesijom: 201 i `Location`, lozinka se ne vraća | `CreateAccount_AdministratorWithValidInput_ShouldReturn201_AndStoreTheAccount`, `CreateAccount_AdministratorWithValidInput_ShouldNotEchoThePassword` |
| HTTP: zauzet email, nevalidan unos, prazno telo | `CreateAccount_EmailAlreadyTaken_ShouldReturn409_AndKeepOneAccount`, `CreateAccount_InvalidInput_ShouldReturn400_AndStoreNothing`, `CreateAccount_NullBody_ShouldReturn400` |
| HTTP: samo aktivan administrator (ACC-05, IDN-03) | `CreateAccount_StudentSession_ShouldReturn403_AndStoreNothing`, `CreateAccount_WithoutSession_ShouldReturn401_AndStoreNothing`, `CreateAccount_AdministratorWhoseAccountIsBlocked_ShouldBeRefused_AndStoreNothing` |
| CSRF (SEC-03) | `CreateAccount_WithoutCsrfToken_ShouldReturn403_AndStoreNothing` |
| Ugovor `account.created` (akter, ishodi, reason codes, email se ne prihvata u detaljima) | `AccountCreatedAuditContractTests` |
| Pravila lozinke i emaila | `PasswordPolicyTests`, `AccountEmailTests` |
| Frontend: svaki HTTP status ima tačno jedan ishod, CSRF zaglavlje | `createAccount.test.ts` |

### Eliminacioni kriterijumi IDN-01

Servis koordinira operaciju preko namenskih interfejsa (IPasswordPolicy, IPasswordHasher, IAccountRegistrationStore, ITransactionalAuditWriter, IDatabaseFailureDetector) i nema zavisnost od EF Core-a ni Npgsql-a (DIP, tačka 8.2 specifikacije); persistence adapter upravlja transakcijom i prepoznaje unique konflikt, a Audit modul validira i upisuje događaj. Očekivani poslovni ishodi koriste Result pattern. Logovi servisa ne primaju kompletan objekat izuzetka, email, lozinku ni heš; koriste tip greške, stabilan kod i correlation ID. NUnit/Moq i PostgreSQL Testcontainers pokrivaju pozitivne, negativne i konkurentne scenarije. Konačna potvrda kriterijuma zahteva regresione testove, pokretanje iz čistog klona i samostalno obrazlaganje individualnog doprinosa kroz Git istoriju.

### Dodatni testovi obrade grešaka i bezbednosti IDN-08

| Scenario | Očekivano ponašanje | Dokaz (test) |
|---|---|---|
| Nedostupna baza prilikom povezivanja | `Unavailable`, nema MFA provere ni kreiranja sesije | `Login_LinkerDatabaseUnavailable_ReturnsUnavailable_AndCreatesNoSession` |
| Nedostupna baza prilikom kreiranja sesije | `Unavailable`, nema izdavanja tokena | `Login_SessionCreationDatabaseUnavailable_ReturnsUnavailable_AndExposesNoSession` |
| Nedostupno MFA stanje | `Unavailable`, sesija se ne kreira | `Login_MfaStateUnreadable_ReturnsUnavailable_AndCreatesNoSession` |
| Neuspešan audit i neuspešan opoziv | `Unavailable`, nema izdavanja tokena | `Login_AuditAndRevocationFail_ReturnsUnavailable_AndExposesNoSession` |
| DB izuzetak prilikom opoziva | `Unavailable`, nema izdavanja tokena | `Login_RevocationDatabaseUnavailable_ReturnsUnavailable_AndExposesNoSession` |
| Otkazivanje povezivanja u federativnom servisu | Propagiranje otkazivanja, nema kreiranja sesije | `Login_CancelledLinking_PropagatesCancellation_AndCreatesNoSession` |
| Unapred otkazan zahtev linkera | Nema upisa nove veze | `ResolveAsync_CancelledRequest_CreatesNoLink` |
| Konkurentni različiti identiteti za isti nalog i issuer | Samo jedan identitet može biti povezan | `ResolveAsync_ConcurrentDifferentSubjectsForSameAccount_CreatesOnlyOneLink` |
| Direktno narušavanje unique indeksa `(account_id, issuer)` | Baza odbija duplikat | `Database_DifferentSubjectsForSameAccountAndIssuer_RejectsDuplicateLink` |
| Predugačak issuer | `InvalidIdentity`, nema upisa u bazu | `ResolveAsync_IssuerExceedsMaximumLength_ReturnsInvalidIdentity` |
| Nekonzistentan rezultat linkera | `Unavailable`, nema kreiranja sesije | `Login_LinkedIdentityWithoutAccountId_ReturnsUnavailable_AndCreatesNoSession` |
| Neispravna OIDC konfiguracija | Odbijanje konfiguracije pri startu | `OidcFederationOptionsTests` |
| Obavezan MFA prema ulozi | `MfaPending` sesija, `MfaRequired` i `MfaEnrollmentRequired` | `Login_LinkedIdentityWithRoleRequiringMfa_CreatesMfaPendingSession` |
| MFA posle OIDC prijave: uključen MFA | kolačić + 302 na `/login?mfa=verify`, token nije u URL-u | `TicketReceived_MfaPendingWithMfaEnabled_SetsCookie_AndRedirectsToVerify` |
| MFA posle OIDC prijave: obavezan enrollment | kolačić + 302 na `/login?mfa=enroll`; enrollment ima prednost | `TicketReceived_MfaPendingWithRequiredEnrollment_SetsCookie_AndRedirectsToEnroll`, `TicketReceived_EnrollmentFlagAlone_StillRedirectsToEnroll` |
| MFA putanje u konfiguraciji | nebezbedna putanja zaustavlja start; podrazumevane vrednosti odgovaraju frontendu | `Validate_UnsafeMfaVerifyRedirect_RejectsConfiguration`, `Validate_UnsafeMfaEnrollRedirect_RejectsConfiguration`, `MfaRedirects_Defaults_MatchTheLoginPageContract` |
| Uključen MFA nezavisno od politike uloge | `MfaPending` sesija | `Login_LinkedIdentityWithMfaEnabledAndRoleNotRequiringMfa_CreatesMfaPendingSession` |
| MFA nije potreban | `Active` sesija | `Login_LinkedIdentityWithRoleNotRequiringMfa_CreatesActiveSession` |
| Konkurentno blokiranje ili arhiviranje pri prvom povezivanju | Provera statusa pod zaključavanjem; nema nove veze ako promena statusa prethodi povezivanju | `ExternalIdentityLinkerTests` |
| Otkazivanje tokom čekanja na zaključavanje | Nema nove veze | `ExternalIdentityLinkerTests` |
| Direktni i umotani DB izuzeci | Kontrolisan ishod bez izdavanja tokena | `FederatedLoginServiceTests`, `OidcLoginEventsTests` |
| Preuzimanje odgovora u sva tri OIDC događaja | `HandleResponse()` sprečava podrazumevanu obradu odgovora | `OidcLoginEventsTests` |
| Registrovana OIDC middleware podešavanja | Code flow, PKCE, query mode, pravila kolačića i registracija događaja | `OidcFederationRegistrationTests` |
| Razmaci, kontrolni znakovi i backslash u konfiguraciji adresa | Odbijanje neispravne konfiguracije | `OidcFederationOptionsTests` |
| Prvo povezivanje blokiranog ili arhiviranog naloga | `AccountInactive`, veza se ne upisuje | `ResolveAsync_FirstLoginOfInactiveAccount_ReturnsAccountInactive_AndStoresNoLink` |
| Ponovljena prijava već povezanog, pa blokiranog naloga | linker vraća isti nalog, sesiju odbija IDN-03 | `ResolveAsync_RepeatedLoginAfterAccountWasBlocked_ReturnsSameAccount_ForTheSessionStoreToRefuse` |
| Neispravan issuer, subject ili nalog pri pravljenju veze | `TryCreate` vraća `null`, bez izuzetka | `TryCreate_InvalidIssuerOrSubject_ReturnsNull`, `TryCreate_EmptyAccountId_ReturnsNull` |
| `GET /api/auth/oidc/start` | 404 kad je OIDC isključen; challenge sa redirect-om iz konfiguracije i `no-store` | `OidcControllerTests` |

### Bezbednosni zahtevi

- **Provera pristupa na serveru:** zaštićeni endpointi koriste ACC-05 odluku. Nepoznata radnja ili politika daje `Deny`. Forma i dugme nisu bezbednosna granica.

- **Validacija unosa:** email ima najviše 254 znaka i važeći format, a lozinka najviše 128 znakova radi zaštite od preskupog heširanja. Kod IDN-08 `issuer` ima najviše 512, a `sub` najviše 255 znakova.

- **Osetljivi podaci:** lozinka postoji u telu zahteva, u bazi je samo heš, a `ToString` komandi je redigovan. Tokeni IdP-a se ne čuvaju (`SaveTokens = false`). Aplikativni logovi ne treba da sadrže tokene, lozinke, `sub` ili email.

- **Poruke o greškama:** ne otkrivaju unutrašnja pravila. Kod IDN-08 klijent za različite razloge odbijanja dobija generičko preusmerenje.

- **Bez open redirect-a:** preusmerenja posle prijave koriste konfigurisan origin i validirane lokalne putanje. Korisnik ne određuje adresu preusmerenja.

- **Validacija URI šeme:** `Authority` i `PublicOrigin` moraju biti apsolutne HTTP ili HTTPS adrese.

- **HTTPS:** u produkcijskom okruženju zahteva se HTTPS i uključena provera HTTPS metadata. Razvojna HTTP konfiguracija dozvoljena je samo pod odgovarajućim razvojnim podešavanjima.

- **OIDC callback i kolačići:** `ResponseMode = Query` koristi GET callback. Correlation i nonce kolačići imaju `SameSite=Lax`; Secure politika je `Always` van Development okruženja, a `SameAsRequest` u Development-u. OIDC middleware proverava state, correlation i nonce. Callback ostaje dokumentovan izuzetak platformskog CSRF middleware-a; njegova izvršna logika nije menjana.

- **Preuzimanje odgovora:** `OidcLoginEvents` poziva `HandleResponse()` u `TicketReceived`, `AccessDenied` i `RemoteFailure`. Platformski session kolačić izdaje se samo za uspešan rezultat sa sesijom; preusmerenja imaju `Cache-Control: no-store`.

- **Validacija teksta adresa:** `Authority` i `PublicOrigin` ne smeju sadržati razmake, druge whitespace znakove, kontrolne znakove ni backslash.

- **Validacija Authority adrese:** odbijaju se nevalidne adrese, nedozvoljene URI šeme, korisnički podaci, query parametri i fragmenti.

- **Validacija PublicOrigin adrese:** odbijaju se nevalidne adrese, nedozvoljene URI šeme, korisnički podaci, dodatne putanje, query parametri i fragmenti.

- **Validacija redirect putanja:** putanja mora biti lokalna. Odbijaju se apsolutne adrese, putanje koje počinju sa `//`, backslash i kontrolni znakovi.

- **Tajne:** connection stringovi i lozinke Keycloak-a nalaze se u lokalnom `.env` fajlu, koji se ne komituje. OIDC klijent je public, pa nema client secret-a.

- **Fail closed:** ako sistem ne može pouzdano da utvrdi identitet, MFA stanje ili da završi kreiranje i evidentiranje prijave, korisniku se ne izdaje token sesije.

- **Privilegovani nalozi:** potvrđen email kod IdP-a nije dovoljan za prvo povezivanje nastavničkog ili administratorskog naloga. Bez ovog pravila, ko kontroliše taj email kod IdP-a dobio bi `MfaPending` sesiju i mogao bi kroz obavezno podešavanje MFA (US-19, bez lozinke) da veže svoj TOTP i preuzme nalog. Isto važi za nalog iz `Identity:AdminAccountIds`, bez obzira na ulogu. Odbijanje ima isti generički odgovor kao ostala odbijanja, pa ne otkriva da email pripada privilegovanom nalogu.

- **Negativni scenariji:** pokriveni su automatizovanim testovima iz prethodnih tabela i ručnom demonstracijom u odeljku 4.

### Obrada grešaka i eliminacioni kriterijumi (IDN-08)

Federativna prijava koristi Result pattern za očekivane poslovne ishode. Očekivane infrastrukturne greške biblioteka koje nastaju prilikom pristupa bazi kontrolisano se obrađuju, bez izlaganja tehničkih detalja korisniku.

#### SOLID principi

**Single Responsibility Principle (SRP)**

- `ExternalLogin` predstavlja domenski entitet veze spoljnog i unutrašnjeg identiteta.
- `ExternalIdentity` predstavlja podatke identiteta dobijene iz validiranog tokena.
- `FederatedLoginResult` predstavlja ishod povezivanja.
- `ExternalIdentityLinker` odgovoran je za povezivanje spoljnog i unutrašnjeg identiteta.
- `ConfiguredFederatedLinkApproval` odlučuje samo da li prvo povezivanje sme da se upiše; linker ne zna odakle odobrenje dolazi.
- `FederatedLoginService` koordinira proces federativne prijave.
- `OidcFederationExtensions` odgovoran je za registraciju i konfiguraciju OIDC middleware-a.
- `OidcLoginEvents` odgovoran je za obradu OIDC događaja i HTTP odgovor.
- `OidcFederationOptions` predstavlja i validira konfiguraciju OIDC integracije.
- `IdentityAuditProducer` predstavlja adapter prema Audit modulu.

**Open/Closed Principle (OCP)**

Implementacije povezivanja i federativne prijave mogu se menjati iza postojećih ugovora `IExternalIdentityLinker` i `IFederatedLoginService`, bez nepotrebnih izmena pozivalaca.

Podrška za više istovremeno konfigurisanih IdP-ova nije implementirana i zahtevala bi dodatno proširenje konfiguracije.

Način odobravanja prvog povezivanja nalazi se iza `IFederatedLinkApproval`. Odobrenje iz postojeće lokalne sesije može se dodati kao nova implementacija, bez izmene linkera.

**Liskov Substitution Principle (LSP)**

Implementacije interfejsa treba da poštuju ugovor o rezultatima operacija.

Uspešan rezultat povezivanja mora sadržati validan identifikator unutrašnjeg naloga. Nekonzistentni rezultati se dodatno proveravaju pre kreiranja sesije.

**Interface Segregation Principle (ISP)**

Koriste se namenski interfejsi za povezivanje identiteta, MFA proveru, kreiranje sesije, opoziv sesije i audit.

Pozivaoci ne zavise od nepotrebnih metoda drugih komponenti.

**Dependency Inversion Principle (DIP)**

Zavisnosti se prosleđuju kroz dependency injection. Federativni servis koristi namenske interfejse za povezivanje identiteta, MFA politiku, MFA skladište i upravljanje sesijama.

Za vreme se koristi `TimeProvider`, što omogućava determinističko testiranje.

Za logovanje se koristi `ILogger<FederatedLoginService>`.

Postojeći persistence adapter koristi EF Core kontekst, a audit se izvršava preko postojećeg adaptera `IdentityAuditProducer`.

#### Obrada izuzetaka i predvidivo ponašanje

- Očekivani poslovni ishodi predstavljaju se kroz `FederatedLoginResult`, `FederatedLoginOutcome` i `LoginResult`.
- Nevalidan spoljni identitet odbija se kontrolisanim rezultatom.
- Očekivane DB greške pri povezivanju identiteta, čitanju MFA stanja i kreiranju sesije dovode do rezultata `Unavailable`. FederatedLoginService i OidcLoginEvents koriste isti IDatabaseFailureDetector kao IDN-01, pa pravilo postoji na jednom mestu: DbException, DbUpdateException i InvalidOperationException sa neposrednim unutrašnjim DB izuzetkom tih tipova.
- Isti oblik greške obrađuje se pri opozivu sesije i na granici OIDC callback-a. Greške auditovanja obrađuju se bez izdavanja tokena pri neuspešnom evidentiranju uspeha.
- Nepovezane programerske greške i otkazivanje nisu neselektivno obuhvaćeni filterom; ne tvrdi se da callback nikada ne može vratiti HTTP 500.
- Neuspešan opoziv sesije obrađuje se bez vraćanja tokena korisniku.
- Ne uvode se novi izuzeci za očekivane poslovne ishode.
- Nalog blokiran ili arhiviran posle provere statusa vraća se kao `SessionCreationOutcome.AccountNotActive` iz `ISessionCreator.CreateAsync`; `AccountNotActiveException` je uklonjen (IDN-03, Result pattern).
- Otkazivanje operacije preko `CancellationToken` ne prikriva se kao neuspešna autentikacija.
- Neispravna bezbednosna konfiguracija odbija se pri pokretanju aplikacije.
- Ne koriste se neselektivni `catch` blokovi koji bi prikrivali neočekivane programerske greške.

#### Integritet baze i konkurentnost

Jedinstvenost spoljnog identiteta garantovana je unique indeksima:

- `ux_external_logins_issuer_subject`
- `ux_external_logins_account_issuer`

Prvi indeks garantuje da jedan spoljni identitet ne može biti povezan sa više unutrašnjih naloga.

Drugi indeks garantuje da jedan unutrašnji nalog može imati samo jedan spoljni identitet kod konkretnog provajdera, prema postojećoj politici povezivanja.

Prilikom konkurentnih zahteva baza ima konačnu odluku o jedinstvenosti.

Pri prvom povezivanju `ExternalIdentityLinker` otvara transakciju i parametrizovanim SQL upitom zaključava red naloga pomoću `FOR SHARE`. Status se proverava dok je zaključavanje aktivno, a nova veza se potvrđuje commit-om. Ako promena statusa prva zaključa nalog, linker čeka i odbija neaktivan nalog. Ako linker prvi zaključa aktivan nalog, promena statusa čeka završetak transakcije. Postojeće veze se ne brišu pri blokiranju; Sessions modul ponovo proverava status pre izdavanja sesije.

Kod prekida konekcije tokom commit-a konačan ishod upisa može biti neizvestan; token se ne izdaje pri obrađenoj infrastrukturnoj grešci.

Obrada `UniqueViolation` grešaka ograničena je na navedene federation indekse.

Neuspešno dodat entitet uklanja se pojedinačno iz EF Core ChangeTracker-a korišćenjem `EntityState.Detached`, umesto čišćenja svih praćenih entiteta.

#### Bezbednost sesija i audita

- Nekonzistentni rezultati povezivanja proveravaju se pre kreiranja sesije.
- Ako callback nema validan principal, prijava se odbija.
- Uspešan rezultat prijave bez sesije ne dovodi do izdavanja kolačića.
- Ako audit uspešne prijave ne uspe, token sesije se ne izdaje korisniku.
- Sistem pokušava opoziv novokreirane sesije.
- Ako opoziv vrati `false`, problem se evidentira kao greška.
- Ako opoziv izazove očekivani DB izuzetak, problem se evidentira kao kritična greška.
- Novi aplikativni logovi sadrže correlation ID, naziv operacije i, kada je relevantno, tip infrastrukturne greške, bez prosleđivanja kompletnog izuzetka. Direktna automatizovana provera sadržaja tih logova još nije potvrđena.
- Potpuna atomarnost sesije i audit zapisa ostaje predmet zajedničkog unapređenja odgovarajućih modula.

#### Automatizovani testovi

Unit testovi koriste NUnit i Moq.

Integracioni testovi koriste stvarnu PostgreSQL bazu kako bi se proverilo ponašanje unique indeksa i konkurentnih zahteva.

Dodatni testovi obuhvataju:

- nedostupnost baze;
- neuspešno kreiranje sesije;
- nedostupno MFA stanje;
- neuspešan audit i opoziv sesije;
- otkazivanje operacije;
- konkurentno povezivanje identiteta;
- ograničenja jedinstvenosti u bazi;
- nevalidan issuer i subject;
- nekonzistentne rezultate povezivanja;
- nebezbednu OIDC konfiguraciju;
- nevalidne redirect putanje;
- konkurentnu promenu statusa i čekanje na zaključavanje;
- umotane DB izuzetke;
- stvarno registrovane OIDC opcije i preuzimanje HTTP odgovora.

Integracioni testovi koji dele testnu bazu ne izvršavaju se paralelno sa drugim testovima kada bi to moglo dovesti do međusobnog resetovanja podataka.

Unutar testova konkurentnosti svaki zahtev koristi zaseban DbContext.

#### Individualni doprinos i samostalno obrazlaganje

Individualni doprinos proverava se kroz Git istoriju, pojedinačne commitove, pull requestove i podelu rada.

Svaki član tima treba samostalno da obrazloži:

- odgovornost svojih klasa;
- ugovore i korišćene interfejse;
- tok izvršavanja;
- obradu očekivanih neuspeha;
- primenjene bezbednosne kontrole;
- automatizovane testove;
- odluke i ograničenja sopstvene implementacije.

#### Pregled eliminacionih kriterijuma

| Eliminacioni kriterijum | Primena u IDN-08 |
|---|---|
| Narušavanje SOLID principa | Namenske klase, interfejsi i dependency injection; očuvanje granica odgovornosti |
| Neobrađeni izuzeci i nepredvidivo ponašanje | Kontrolisana obrada očekivanih DB grešaka, validacija rezultata i obrada konflikata |
| Neispunjavanje obaveznih zahteva | Ponovljeni spoljni identitet mapira se na jedan unutrašnji nalog, bez dupliranja |
| Nepostojanje automatizovanih testova | Unit, integracioni i frontend testovi |
| Nemogućnost samostalnog obrazlaganja | Dokumentovan tok, arhitektura, ugovori i bezbednosne odluke |
| Nepostojanje proverljivog individualnog doprinosa | Git istorija i pojedinačni doprinosi |
| Ozbiljni bezbednosni propusti | Validacija OIDC konfiguracije, PKCE, provera identiteta, MFA, fail-closed ponašanje i zaštita tokena |
| Nemogućnost pokretanja projekta | Dokumentovani preduslovi, konfiguracija, komande i demonstracioni scenariji |

Ovaj pregled opisuje implementirane kontrole i dokaze. Konačna potvrda ispunjenosti svih eliminacionih kriterijuma zahteva izvršavanje testova, integracionu proveru, pokretanje projekta prema pravilima odbrane i individualno obrazlaganje koda.

## 4. Pokretanje i demonstracija

Sve komande se pokreću iz korena repozitorijuma, sa pokrenutim Docker Desktop-om.

Osnovna podešavanja (.NET 10, Node 22, PostgreSQL, audit baza) nalaze se u [README.md](../../../README.md) i [DEVELOPMENT.md](../../DEVELOPMENT.md).

### 1. Lokalni `.env`

Pored vrednosti iz `.env.example` potrebno je podesiti:

```env
KEYCLOAK_ADMIN_PASSWORD=<izmisli>
OIDC_TEST_USER_PASSWORD=<izmisli>
Oidc__Enabled=true
```
Administrator za IDN-01 (Identity:AdminAccountIds, nalog admin@example.com) već je podešen u backend/Platform.Api/appsettings.Development.json, pa ga ne treba dodavati u .env.

U `frontend/.env.local`:

```env
VITE_OIDC_ENABLED=true
```

Za lokalnu demonstraciju koristiti lozinke kompatibilne sa dokumentovanim načinom učitavanja `.env` fajla.

Ne komitovati stvarne lozinke niti lokalne `.env` fajlove.

### 2. Baza, audit i Keycloak

```powershell
docker compose up -d db
docker compose --profile oidc up -d keycloak
curl.exe http://localhost:8081/realms/security-lab/.well-known/openid-configuration
```

Prvi put pre toga treba primeniti audit šemu i `scripts/audit/bootstrap-runtime.ps1`, prema `DEVELOPMENT.md`.

### 3. API i frontend

Pokrenuti u dva odvojena terminala.

Backend:

```powershell
dotnet run --project backend/Platform.Api --urls http://localhost:5080
```

Frontend:

```powershell
cd frontend
npm ci
npm run dev
```

API pri startu primenjuje migracije i pravi razvojne naloge (`admin@`, `student@`, `teacher@`, `blocked@example.com`) sa lozinkom iz `Seed__DevelopmentPassword`, prema razvojnoj konfiguraciji projekta.

### 4. Demonstracija

Svaki scenario izvršiti u novom inkognito prozoru. Koristiti `localhost`, ne `127.0.0.1`.

> `npm run dev` ispisuje `http://127.0.0.1:5173/`, ali OIDC demo mora da se otvori na `http://localhost:5173/login`: povratna adresa je fiksna u `Oidc:PublicOrigin` i u Keycloak klijentu (`redirectUris`), a kolačići su vezani za ime hosta, pa se na `127.0.0.1` prijava završava sa `?oidc=failed`. Novi inkognito prozor je potreban i zato što Keycloak pamti prethodnog korisnika (SSO).

> **Administrator i MFA (scenariji 1–4):** po US-19 (`Identity:Mfa:RequiredForRoles`) administrator mora imati MFA. Pri prvoj prijavi lozinkom kao `admin@example.com` ekran za prijavu nudi **Set up authenticator** (IDN-06, #406): skenirati QR kod aplikacijom za autentifikaciju (ili ručno uneti ključ), potvrditi kod, pa uneti sledeći kod da bi se prijava završila. Posle toga svaka prijava traži samo kod iz aplikacije. Isti HTTP tok sa pravom administratorskom sesijom pokrivaju `CreateAccountEndpointIntegrationTests`.

| # | Koraci | Očekivano |
|---|---|---|
| 1 | Prijava lozinkom kao `admin@example.com`, `/access-demo`, kreiranje naloga sa novim emailom | `201`, `id` novog naloga i Success `account.created` |
| 1a | Odjava, pa prijava lozinkom kao upravo napravljeni nalog | uspešna prijava, `/api/auth/me` vraća `id` iz koraka 1 |
| 2 | Isti email ponovo, pa sa velikim slovima | `409 identifier_taken` |
| 3 | Slaba lozinka ili neispravan email | `400 invalid_input`, nema novog naloga; Failure audit ako je dostupan |
| 4 | Prijava kao `student@example.com`, pa pokušaj kreiranja naloga | `403` |
| 4a | Pokrenuti IDN-01 integracione testove otkazivanja i prekida konekcije u testnoj bazi | Bez upisa naloga i audita u proveravanim scenarijima pre commit-a |
| 5 | `/login` → **Sign in with external account (OIDC)** → Keycloak korisnik `student` | uspešna prijava; za `Active` sesiju `/api/auth/me` vraća `2222…` |
| 6 | Isto ponovo | isti nalog, bez nove veze |
| 7 | OIDC kao `fake-teacher` (email nije potvrđen) | `/login?oidc=failed` |
| 8 | OIDC kao `stranger` (nalog ne postoji) | `/login?oidc=failed`, nalog nije napravljen |
| 9 | OIDC kao `blocked` | `/login?oidc=failed`, nema izdavanja sesije |
| 10 | Kod Keycloak-a klik na „Cancel“ | `/login?oidc=failed` |
| 11 | OIDC prijava naloga čija uloga zahteva MFA, a nema ga | sesija `MfaPending`, preusmerenje na `/login?mfa=enroll` |
| 11a | OIDC prijava naloga koji ima uključen MFA (npr. `student` posle uključivanja MFA na `/account/mfa`) | sesija `MfaPending`, preusmerenje na `/login?mfa=verify` |
| 12 | Pokretanje sa nebezbednom OIDC konfiguracijom | odbijanje neispravne konfiguracije pri startu |
| 13 | Izvršavanje testa nedostupnosti linkera | `Unavailable`, bez kreiranja sesije |
| 14 | Izvršavanje testa neuspešnog audita i opoziva | `Unavailable`, bez izdavanja tokena |
| 15 | Izvršavanje konkurentnih integracionih testova | samo jedna dozvoljena veza u bazi |
| 16 | Integracioni test konkurentnog blokiranja ili arhiviranja | nema nove veze ako promena statusa prethodi povezivanju |
| 17 | Testovi registrovanih OIDC opcija i callback događaja | očekivana bezbednosna podešavanja i `HandleResponse()` |

Provera baze posle scenarija 5 i 6 (jedan red za posmatrani spoljni identitet, menja se `last_login_at`):

```powershell
docker compose exec db psql -U securitylab_bootstrap -d securitylab -c "select account_id, issuer, linked_at, last_login_at from identity.external_logins"
```

Keycloak uvozi realm pri prvom pokretanju odgovarajućeg razvojnog okruženja.

Posle izmene `infra/keycloak/security-lab-realm.json` ili lozinki:

```powershell
docker compose --profile oidc up -d --force-recreate keycloak
```

Ako se koriste trajni Keycloak podaci, proveriti da li je izmenjeni realm zaista uvezen.

### 5. Završna provera projekta

Iz korena repozitorijuma:

```powershell
dotnet build backend/SecurityLab.slnx -c Release
```

```powershell
dotnet test backend/Platform.Identity.Tests -c Release --filter "Category=IDN-08"
```

```powershell
dotnet test backend/Platform.Identity.Tests -c Release --filter "Category=IDN-01"
dotnet test backend/Platform.Audit.Tests -c Release
dotnet test backend/Platform.Access.Tests -c Release
```

```powershell
dotnet test backend/Platform.Identity.Tests -c Release
```

Frontend:

```powershell
cd frontend
npm ci
npm run build
npm test -- OidcLogin createAccount login/page
```

Pre odbrane potrebno je potvrditi da se projekat može pokrenuti iz čistog klona prema zvaničnim pravilima odbrane, bez oslanjanja na lokalne nekomitovane izmene.

## Implementirano i planirano

| Implementirano | Planirano / preostalo |
|---|---|
| IDN-01: servis nad `identity.accounts` (isto skladište kao prijava i OIDC), validacija, BCrypt heš, unique indeks, admin endpoint preko ACC-05, React forma, transakcijski audit i regresioni testovi | Izbor uloge pri kreiranju naloga |
| IDN-01: selektivna obrada DB grešaka, zaštita logova i HTTP 503 | Potvrda ugovora Tima 12 i završna regresiona provera |
| IDN-08: OIDC prijava (code + PKCE), mapiranje bez dupliranja, platform­ska sesija i audit kao IDN-02 | Potpuna transakcijska konzistentnost sesije i audita |
| MFA politika za federativnu prijavu na backendu | Završetak odgovarajućeg frontend MFA toka |
| Keycloak test IdP, konfiguracija `Oidc:*` sa proverom pri startu | Produkcijski IdP prema potrebi |
| Dugme i generička poruka na login stranici | Ručno povezivanje i raskidanje spoljnog identiteta iz UI-ja |
| Prvo povezivanje privilegovanog naloga samo uz unapred odobrenu vezu (`Identity:Federation:ApprovedLinks`) | Odobrenje veze iz postojeće lokalne sesije |
| Precizna obrada federation unique konflikata | Podrška za više istovremeno konfigurisanih IdP-ova, ukoliko bude potrebna |
| Selektivno uklanjanje neuspešno dodatog entiteta iz ChangeTracker-a | Dalje arhitektonsko refaktorisanje prema dogovorenim zadacima |
| Kontrolisana obrada očekivanih DB grešaka tokom federativne prijave | Dodatna provera ponašanja zajedničke infrastrukture |
| Kontrolisano odbijanje prijave pri neuspešnom auditu i logovanje neuspešnog opoziva sesije | Koordinacija atomarnog kreiranja sesije i audit zapisa |
| Validacija HTTPS-a, URI šeme, Authority adrese, PublicOrigin adrese i redirect putanja | Završna integraciona i produkcijska konfiguraciona provera |
| Automatizovani unit i PostgreSQL integracioni testovi za IDN-08, uključujući negativne scenarije; lokalno 148/148 | Završna regresiona provera kompletnog sistema i CI |
| Transakcija sa `FOR SHARE` pri prvom povezivanju, obrada umotanih DB izuzetaka, testovi OIDC registracije i `HandleResponse()` | Direktna provera sadržaja novih logova |
| GET callback (`query`), dokumentovana pravila correlation i nonce kolačića | Federativna odjava kod IdP-a |
| Dokumentovan postupak pokretanja i demonstracije | Potvrda pokretanja iz čistog klona prema pravilima odbrane |