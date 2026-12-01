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
| Prvo povezivanje (IDN-08) | Samo sa **postojećim** nalogom i samo preko emaila koji je IdP potvrdio (`email_verified = true`); nalog se nikad ne pravi automatski | Sprečava preuzimanje naloga; u skladu sa odlukom iz IDN-01 |
| OIDC tok | Authorization code + PKCE, public klijent (bez client secret-a) | Nema tajne u Git-u |
| Test IdP | Keycloak u Docker-u, samo za lokalni razvoj (profil `oidc`) | Spec ne traži integraciju sa stvarnim institucionalnim nalozima |

## Podela rada

| Deo | Student | IDN-01 | IDN-08 |
|---|---|---|---|
| Domen i ugovori | Antonija | `RegistrationOutcome`, `RegisterAccountCommand/Result`, `IAccountRegistration` | `ExternalLogin`, `FederatedLoginOutcome`, `ExternalIdentity`, `FederatedLoginResult`, `IExternalIdentityLinker` |
| Prijava i endpointi | Antonija | admin endpoint i `CreateAccountPolicy` (zajedno sa timom) | `FederatedLoginService`, OIDC handler, `GET /api/auth/oidc/start`, callback |
| Baza | Nina | migracija `InitialAccounts` nad `AccountDbContext` (prvobitno skladište IDN-01, sada ga koristi samo IDN-04); unique indeks `ux_accounts_email` u `identity.accounts` potiče iz IDN-02 migracije `InitialIdentity` | tabela `identity.external_logins`, migracija `AddExternalLogins`, Keycloak realm i Docker profil |
| Servis | Milica | `AccountRegistrationService`, prebacivanje na `identity.accounts` | `ExternalIdentityLinker`, `Oidc:PublicOrigin`, usklađivanje sa ACC-05 |
| Testovi | Anđela | `AccountRegistrationIntegrationTests` (nad `identity.accounts` i `audit.audit_events`) | `ExternalIdentityLinkerPostgresTests`, `FederatedLoginServiceTests` |
| Frontend i dokumentacija | Jovana | `CreateAccountForm` | dugme „Sign in with external account (OIDC)“, poruka za `?oidc=failed`, ovaj dokument |

## 1. Realizovana funkcionalnost i tok upotrebe

### IDN-01: administrator kreira nalog

1. Administrator se prijavljuje lozinkom (IDN-02) i otvara `/access-demo`, formu „Kreiranje naloga (administrator)“.
2. Forma šalje `POST /api/admin/accounts` sa `{ email, password }`.
3. ACC-05 middleware traži odluku za radnju `identity.account.create`. Pozivalac dolazi iz session kolačića, nikad iz zaglavlja ili tela. Dozvolu daje samo `CreateAccountPolicy` za naloge iz `Identity:AdminAccountIds`.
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

`DbException`, `DbUpdateException` i `InvalidOperationException` sa neposrednim unutrašnjim DB izuzetkom obrađuju se selektivno. Samo `UniqueViolation` za `ux_accounts_email` predstavlja zauzet identifikator; ostala narušavanja ograničenja vraćaju `Unavailable`. Otkazivanje se propagira, a neočekivane programerske greške se ne prikrivaju. `DisposeAsync` oslobađa transakciju i čisti praćene entitete kada commit nije potvrđen. `ChangeTracker.Clear()` nije rollback baze.

Pri 503 frontend prikazuje: „Servis trenutno nije dostupan. Proverite da li je nalog kreiran, pa pokušajte ponovo.“ Lozinka se briše iz stanja forme posle slanja; correlation ID se prikazuje ako je dostupan.

Ugovor za druge module:

```csharp
ValueTask<RegisterAccountResult> RegisterAsync(RegisterAccountCommand command, CancellationToken ct = default);
```

### IDN-08: prijava preko spoljnog naloga

1. Korisnik na `/login` klikne **Sign in with external account (OIDC)**. Dugme je običan link na `GET /api/auth/oidc/start`.
2. API preusmerava na IdP (Keycloak) sa `state`, `nonce` i PKCE izazovom.
3. Posle prijave IdP vraća pregledač na `/api/auth/oidc/callback?code=...`. Adresa za povratak dolazi iz `Oidc:PublicOrigin`, ne iz `Host` zaglavlja.
4. OIDC handler razmenjuje `code` + `code_verifier` za `id_token` i proverava potpis, `iss`, `aud`, istek, `nonce` i `state`.
5. `FederatedLoginService` čita `(iss, sub, email, email_verified)` iz validiranog tokena i poziva `ExternalIdentityLinker`:
   - poznat `(issuer, sub)` → isti nalog kao ranije, ažurira se `last_login_at`;
   - nepoznat → povezuje se sa postojećim nalogom istog, **potvrđenog** emaila;
   - sve ostalo → odbijanje.
6. Uspeh: ista sesija, isti `SecurityLab.Session` kolačić i isti audit događaj `auth.login` kao kod prijave lozinkom (IDN-02), pa preusmerenje na `/`.
7. Bilo kakvo odbijanje: preusmerenje na `/login?oidc=failed` i jedna generička poruka. Razlog je samo u audit-u.

| Ishod linkera | Odgovor klijentu | Audit `reasonCode` |
|---|---|---|
| `Linked` / `NewlyLinked` | sesija, 302 na `/` | `auth.login` Success |
| `EmailNotVerified` | `/login?oidc=failed` | `oidc_email_not_verified` |
| `NoMatchingAccount` | `/login?oidc=failed` | `oidc_no_account` |
| `AccountAlreadyLinked` | `/login?oidc=failed` | `oidc_account_already_linked` |
| `InvalidIdentity` | `/login?oidc=failed` | `oidc_invalid_identity` |
| blokiran ili arhiviran nalog | `/login?oidc=failed` | `account_inactive` |
| greška u protokolu / korisnik odustao kod IdP-a | `/login?oidc=failed` | `oidc_remote_failure` / `oidc_access_denied` |

Ugovor za druge module:

```csharp
Task<FederatedLoginResult> ResolveAsync(ExternalIdentity identity, CancellationToken ct = default);
```

## Arhitektura komponente

Čvorovi su stvarni interfejsi i klase iz koda. Strelica znači „poziva preko interfejsa“.

```mermaid
flowchart LR
  ADMIN[Admin client CreateAccountForm] -->|POST /api/admin/accounts| EP[AccountEndpoints]
  EP --> ACCD1[IAccessDecision identity.account.create]
  ACCD1 --> POL1[CreateAccountPolicy]
  EP --> SUBJ[IAccessSubjectProvider subjekat iz sesije]
  EP --> REG[IAccountRegistration AccountRegistrationService]
  REG --> HASH[IPasswordHasher BCrypt]
  REG --> STORE[IAccountRegistrationStore EfAccountRegistrationStore]
  STORE --> DB2[(PostgreSQL identity.accounts, identity.external_logins)]
  REG --> TAW[ITransactionalAuditWriter]
  STORE -.->|ista DB transakcija| TAW
  TAW --> DB4

  USER[Login stranica OidcLoginButton] -->|GET /api/auth/oidc/start| OC[OidcController]
  OC --> ACCD2[IAccessDecision identity.login]
  ACCD2 --> POL2[PublicAuthenticationPolicy]
  OC -->|Challenge| H[OpenIdConnectHandler]
  H <-->|code + PKCE / id_token| KC[Keycloak IdP]
  H -->|OnTicketReceived validiran principal| FLS[IFederatedLoginService FederatedLoginService]
  FLS --> LNK[IExternalIdentityLinker ExternalIdentityLinker]
  LNK --> DB2
  FLS --> SC[ISessionCreator]
  SC --> SS[ISessionStore]
  SS --> DB3[(PostgreSQL identity.sessions)]
  FLS --> AP[IdentityAuditProducer]
  AP --> AW[ITrustedAuditWriter]
  AW --> DB4[(PostgreSQL audit.audit_events)]
  FLS -.->|opoziv ako audit ne uspe| SM[ISessionManager]
  SM --> DB3
```

| Interfejs | Implementacija | Modul / vlasnik | Uloga |
|---|---|---|---|
| `IAccessDecision` | `DefaultDenyAccessDecision` + `CreateAccountPolicy`, `PublicAuthenticationPolicy` | Platform.Access (ACC-05) | Odluka pre svakog endpointa |
| `IAccessSubjectProvider` | `ResolverAccessSubjectProvider` | Platform.Api | Pozivalac iz session kolačića, nikad iz zahteva |
| `IAccountRegistration` | `AccountRegistrationService` | Platform.Identity (IDN-01) | Validacija, heširanje, koordinacija transakcije i audita |
| `IAccountRegistrationStore` | `EfAccountRegistrationStore` | Platform.Identity | Provera emaila, upis i upravljanje transakcijom |
| `ITransactionalAuditWriter` | Audit modul | AUD-01 | Upis `account.created` u prosleđenu transakciju |
| `IPasswordHasher` | `BCryptPasswordHasher` | Platform.Identity (IDN-02) | Isti heš pri kreiranju naloga (IDN-01) i proveri lozinke pri prijavi |
| `IFederatedLoginService` | `FederatedLoginService` | Platform.Api (IDN-08) | Validiran principal → nalog → sesija i audit |
| `IExternalIdentityLinker` | `ExternalIdentityLinker` | Platform.Identity (IDN-08) | `(issuer, sub)` → tačno jedan nalog |
| `ISessionCreator`, `ISessionStore`, `ISessionManager` | `StoreSessionCreator`, `SessionStore`, `SessionManager` | IDN-02, IDN-03 | Sesija, provera statusa naloga, opoziv |
| `ITrustedAuditWriter` | Audit modul | AUD-01 | Trajni audit zapis `auth.login` |

Ostali moduli identitet naloga dobijaju samo kroz ove ugovore i ne čitaju tabele direktno.

## Dijagram toka podataka (DFD)

Procesi su označeni interfejsom koji ih izvršava. Isprekidane granice su granice poverenja.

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
    P8[8 IAccountRegistrationStore]
    P9[9 ITransactionalAuditWriter]
    D2[(identity.accounts)]
    D3[(identity.external_logins)]
    D4[(identity.sessions)]
    D5[(audit.audit_events)]
  end

  ADMIN -->|email, lozinka| FORM -->|HTTPS POST + session kolačić| P1
  P1 -->|Allow| P2
  P2 -->|normalizovan email, BCrypt heš, uloga Student| P8 --> D2
  P2 -->|account.created, actor, resource ili reasonCode| P9 --> D5
  P8 -.->|ista transakcija za uspeh| P9
  P2 -->|201 400 409 503 bez tajni| FORM

  USER --> PAGE -->|GET /api/auth/oidc/start| P1
  P1 -->|Allow| P3
  P3 -->|302 state, nonce, PKCE| IDP
  IDP -->|code preko pregledača| P3
  P3 <-->|code + verifier / id_token| IDP
  P3 -->|iss, sub, email, email_verified| P4
  P4 --> P5
  P5 <-->|veza po issuer + sub| D3
  P5 <-->|nalog po potvrđenom emailu| D2
  P5 -->|accountId ili odbijanje| P4
  P4 -->|accountId| P6 -->|heš tokena sesije| D4
  P4 -->|auth.login + reasonCode| P7 --> D5
  P4 -->|session kolačić ili oidc=failed| PAGE
```

**Procesi:**

1. **`IAccessDecision`:** default-deny. Dozvoljava `identity.account.create` samo administratoru, a `identity.login` (pokretanje OIDC prijave) svima, uz rate limiting.
2. **`IAccountRegistration`:** normalizacija i validacija, heš preko `IPasswordHasher` (BCrypt), upis u `identity.accounts` uz unique indeks `ux_accounts_email`.
3. **`OpenIdConnectHandler`:** biblioteka proverava potpis, `iss`, `aud`, istek, `state`, `nonce` i PKCE.
4. **`IFederatedLoginService`:** čita claim-ove samo iz validiranog tokena; svako odbijanje daje isti odgovor.
5. **`IExternalIdentityLinker`:** `(issuer, sub)` → jedan nalog; prvo povezivanje samo preko potvrđenog emaila; nikad ne pravi nalog.
6. **`ISessionCreator`:** sesija kao kod prijave lozinkom; blokiran nalog je ne dobija.
7. **`ITrustedAuditWriter`:** svaki uspeh i neuspeh; ako zapis o uspehu ne uspe, sesija se opoziva.

8. **`IAccountRegistrationStore`:** upravlja PostgreSQL transakcijom i upisom naloga.
9. **`ITransactionalAuditWriter`:** upisuje audit kreiranja u istu transakciju; audit odbijanja koristi zasebnu transakciju.

Identitet i uloga iz zaglavlja, tela i query stringa se ignorišu.

## 2. Povezivanje sa drugim modulima

| Modul / zahtev | Interfejs koji koristimo | Šta dobijamo |
|---|---|---|
| ACC-05 (Access) | `[RequireAccess]`, `IAccessDecision`, `CreateAccountPolicy`, javna radnja `identity.login` | Default-deny provera pre svakog endpointa; `/api/auth/oidc/start` koristi istu radnju i politiku kao `POST /api/auth/login` |
| IDN-02 (prijava i sesije) | `ISessionCreator`, `ISessionManager`, `SessionCookie` | OIDC prijava daje istu sesiju i kolačić kao prijava lozinkom; odjava radi isto |
| IDN-03 (statusi naloga) | provera statusa u `SessionStore` | Blokiran ili arhiviran nalog ne dobija sesiju ni preko OIDC-a |
| IDN-05 (rate limiting) | politika `RateLimitPolicies.Login` | Ograničen broj pokretanja OIDC prijave |
| AUD-01 / ADM-01 (IDN-01) | `ITransactionalAuditWriter`, `account.created` | Atomarni upis uspešnog kreiranja i audita; pokušaj evidencije poslovnih odbijanja |
| AUD-01 (Audit) | `IdentityAuditProducer`, događaj `auth.login` | Svaki uspeh i neuspeh se beleži; uspeh bez audit zapisa opoziva sesiju |

Demonstracija veza je u odeljku 4: posle OIDC prijave `/api/auth/me` (IDN-02) vraća isti nalog, `blocked` se odbija (IDN-03), a audit tabela sadrži `auth.login` zapise (AUD-01).

### Preostala ograničenja
- **IDN-01, nepoznat ishod commit-a:** pri prekidu konekcije tokom potvrde transakcije odgovor 503 ne garantuje da nalog nije kreiran. Administrator treba da proveri stanje pre ponovnog pokušaja.
- **Audit odbijanja:** trajni zapis odbijanja zavisi od dostupnosti audita. Potvrda ugovora od Tima 12 je preostala.
- **Postojeći nalozi iz starog skladišta:** redovi iz `identity.AspNetUsers` ne prenose se automatski u `identity.accounts`. Nalozi koji postoje samo u starom skladištu ne mogu da se prijave i potrebno ih je ponovo kreirati preko administratorske forme.
- **Uloga novog naloga:** admin forma šalje samo email i lozinku, pa nov nalog uvek dobija ulogu `Student`. Izbor uloge pri kreiranju nije implementiran.
- **IDN-04 (drugi tim):** `PasswordChangeService` i dalje menja lozinku preko ASP.NET Identity-ja u `identity.AspNetUsers`, dok prijava čita `identity.accounts`. Ispravka je u nadležnosti tima za IDN-04; `AccountDbContext` je zbog njih zadržan.
- **Administratori za IDN-01** se zadaju u konfiguraciji (`Identity:AdminAccountIds`), ne preko uloge naloga.
- **MFA (IDN-06, US-19):** OIDC prijava primenjuje istu politiku kao prijava lozinkom: sesija je `MfaPending` kada nalog ima uključen MFA ili njegova uloga traži MFA (`Identity:Mfa:RequiredForRoles`), inače `Active`. Ako se MFA stanje ne može pročitati, sesija se ne pravi. OIDC odgovor je preusmeravanje, pa klijent polje `mfaEnrollmentRequired` ne dobija; ekran za taj tok je posao frontenda.
- **IdP:** podržan je jedan IdP iz konfiguracije. Keycloak služi samo za lokalni razvoj; za produkciju je potreban HTTPS `Authority` i `PublicOrigin` (proverava se pri startu).
- **Povezivanje naloga** radi samo automatski pri prvoj prijavi. Ručno povezivanje ili raskidanje veze iz korisničkog interfejsa nije implementirano.

## 3. Testovi i bezbednost

### Testovi i rezultati

```powershell
dotnet test backend/Platform.Identity.Tests --filter "Category=IDN-01"                             # IDN-01: aktuelni rezultat evidentirati u PR-u
dotnet test backend/Platform.Identity.Tests --filter "Category=IDN-08"                             # IDN-08: rezultat za ovu granu evidentirati u PR-u
dotnet test backend/Platform.Access.Tests --filter "FullyQualifiedName~ApiEndpointCoverageTests|FullyQualifiedName~AccountEndpointAccessTests"
cd frontend; npm test -- OidcLogin                                                                 # IDN-08 UI: 6/6
```

Testovi nad PostgreSQL-om koriste Testcontainers, pa mora da radi Docker Desktop. Rezultate lokalnog testiranja i CI-ja evidentirati uz konkretan commit u PR-u. Postojeći IDN-01 testovi nakon izmene servisa prolaze prema lokalnoj proveri; konačan broj nakon dopune testova potvrditi iz izlaza test runnera.

### Mapiranje na kriterijume prihvatanja

| Kriterijum | Kako je ispunjeno | Dokaz (test) |
|---|---|---|
| **IDN-01:** kreira se jedinstven nalog | `Guid` kao `Id`, unique indeks na normalizovanom emailu | `Register_ValidInput_ShouldCreateActiveStudentAccountWithHashedPassword` |
| IDN-01: duplikat se odbija | provera + hvatanje `UniqueViolation` | `Register_SameEmailTwice_ShouldReturnIdentifierTakenTheSecondTime`, `Register_EmailDifferingOnlyInCaseAndWhitespace_ShouldReturnIdentifierTaken` |
| IDN-01: trka dva zahteva | unique indeks u bazi | `Register_ConcurrentRequestsWithSameEmail_ShouldCreateExactlyOneAccount` |
| IDN-01: identifikator se ne dodeljuje ponovo | nalozi se ne brišu; arhiviran i blokiran nalog zadržavaju email | `Register_EmailOfExistingAccount_ShouldReturnIdentifierTaken_WhateverItsStatus` (Active, Blocked, Archived) |
| IDN-01: nevalidan unos | validacija emaila i lozinke | `Register_InvalidEmail_ShouldReturnInvalidInput_AndCreateNoAccount`, `Register_WeakPassword_ShouldReturnInvalidInput_AndCreateNoAccount`, `Register_PasswordLongerThan128Characters_ShouldReturnInvalidInput_AndCreateNoAccount` |
| IDN-01: nalog radi u celoj platformi | jedno skladište `identity.accounts` | `Register_ValidInput_ShouldCreateAccountThatCanLogIn`, `Register_ValidInput_ShouldCreateAccountThatTheFirstOidcLoginLinks_AndRepeatLoginReturnsSameAccount` |
| IDN-01: samo administrator | `CreateAccountPolicy` preko ACC-05 | `Admin_can_create_account_through_central_access_policy`, `Authenticated_non_admin_cannot_create_account` |
| **IDN-08:** ponovljeni identitet → jedan nalog | traženje po `(issuer, sub)` | `RepeatedLogin_ReturnsTheSameAccount_WithoutASecondLink`, `RepeatedLogin_AfterTheEmailChangedAtTheProvider_StillMapsToTheSameAccount` |
| IDN-08: bez dupliranja | unique indeks `(issuer, subject)` | `ConcurrentFirstLogins_OfTheSameIdentity_CreateExactlyOneLink` (10 istovremenih prijava), `Database_RejectsADuplicateIssuerSubject_EvenWithoutTheService` |
| IDN-08: bez preuzimanja naloga | samo potvrđen email za prvo povezivanje | `FirstLogin_WithUnverifiedEmail_IsRefused_AndNothingIsStored`, `FirstLogin_WithoutEmail_IsRefused`, `EmailIsVerifiedOnlyWhenTheClaimIsTrue` |
| IDN-08: bez automatskih naloga | nepoznat email se odbija | `FirstLogin_WithUnknownEmail_IsRefused_AndNoAccountIsCreated` |
| IDN-08: jedan identitet po IdP-u | unique indeks `(account_id, issuer)` | `SecondIdentity_FromTheSameIssuer_ForAnAlreadyLinkedAccount_IsRefused`, `SameSubject_FromAnotherIssuer_IsADifferentIdentity` |
| IDN-08: lažan ili neispravan identitet | `sub` mora imati `iss` iz validiranog tokena | `MissingIssuerOrSubject_IsInvalid`, `TooLongSubject_IsInvalid`, `MissingSubject_IsRefused_WithoutCallingTheLinker`, `SubjectWithoutTokenIssuer_IsRefused` |
| IDN-08: generičan odgovor, blokiran nalog, fail-closed | isti `LoginResult`, IDN-03 provera, opoziv bez audit-a | `RefusedIdentity_GetsTheGenericAnswer_AndNoSession`, `BlockedAccount_GetsNoSession_AndTheAuditNamesTheConfirmedAccount`, `SuccessThatCannotBeAudited_RevokesTheNewSession` |
| IDN-08: UI ne prikazuje ništa iz URL-a | samo fiksna poruka za `oidc=failed` | `OidcLogin.test.tsx` |
| ACC-05: svaka ruta ima tačno jednu radnju | `[RequireAccess]` na svim endpointima | `ACC05_Every_real_route_has_exactly_one_access_requirement` |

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

### Eliminacioni kriterijumi IDN-01

Servis koordinira operaciju preko namenskih interfejsa (`IPasswordPolicy`, `IPasswordHasher`, `IAccountRegistrationStore`, `ITransactionalAuditWriter`); persistence adapter upravlja transakcijom, a Audit modul validira i upisuje događaj. Očekivani poslovni ishodi koriste Result pattern. Logovi servisa ne primaju kompletan objekat izuzetka, email, lozinku ni heš; koriste tip greške, stabilan kod i correlation ID. NUnit/Moq i PostgreSQL Testcontainers pokrivaju pozitivne, negativne i konkurentne scenarije. Konačna potvrda kriterijuma zahteva regresione testove, pokretanje iz čistog klona i samostalno obrazlaganje individualnog doprinosa kroz Git istoriju.

### Bezbednosni zahtevi

- **Provera pristupa na serveru:** nijedan endpoint ne radi ništa pre ACC-05 odluke. Nepoznata radnja ili politika daje `Deny`. Forma i dugme nisu bezbednosna granica.
- **Validacija unosa:** email ≤ 254 znaka i važeći format, lozinka ≤ 128 znakova (zaštita od preskupog heširanja). Kod IDN-08 `issuer` ≤ 512 i `sub` ≤ 255 znakova.
- **Osetljivi podaci:** lozinka postoji samo u telu zahteva, u bazi je samo heš, `ToString` komandi je redigovan. Tokeni IdP-a se ne čuvaju (`SaveTokens = false`). Tokeni, `sub` i email ne idu u log.
- **Poruke o greškama:** ne otkrivaju unutrašnja pravila. Kod IDN-08 klijent za svaki razlog dobija isti odgovor.
- **Bez open redirect-a:** sva preusmerenja posle prijave su lokalne putanje iz konfiguracije, proverene pri startu.
- **Tajne:** connection stringovi i lozinke Keycloak-a su u lokalnom `.env`, koji se ne komituje. OIDC klijent je public, pa nema client secret-a.
- **Negativni scenariji:** pokriveni testovima iz tabele iznad i ručnom demonstracijom u odeljku 4.

## 4. Pokretanje i demonstracija

Sve komande se pokreću iz korena repoa, sa pokrenutim Docker Desktop-om. Osnovna podešavanja (.NET 10, Node 22, PostgreSQL, audit baza) su u [README.md](../../../README.md) i [DEVELOPMENT.md](../../DEVELOPMENT.md).

**1. Lokalni `.env`** (pored vrednosti iz `.env.example`):

```
KEYCLOAK_ADMIN_PASSWORD=<izmisli>
OIDC_TEST_USER_PASSWORD=<izmisli>
Oidc__Enabled=true
Identity__AdminAccountIds__0=11111111-1111-1111-1111-111111111111
```

i `frontend/.env.local`:

```
VITE_OIDC_ENABLED=true
```

Lozinke bez `$`, `#`, navodnika i razmaka.

**2. Baza, audit i Keycloak:**

```powershell
docker compose up -d db
docker compose --profile oidc up -d keycloak
curl.exe http://localhost:8081/realms/security-lab/.well-known/openid-configuration
```

Prvi put pre toga treba primeniti audit šemu i `scripts/audit/bootstrap-runtime.ps1`, prema `DEVELOPMENT.md`.

**3. API i frontend** (dva terminala):

```powershell
dotnet run --project backend/Platform.Api --urls http://localhost:5080
cd frontend; npm ci; npm run dev
```

API pri startu primenjuje migracije i pravi razvojne naloge (`admin@`, `student@`, `teacher@`, `blocked@example.com`) sa lozinkom iz `Seed__DevelopmentPassword`.

**4. Demonstracija** (svaki scenario u novom inkognito prozoru, uvek `localhost`, ne `127.0.0.1`):

| # | Koraci | Očekivano |
|---|---|---|
| 1 | Prijava lozinkom kao `admin@example.com`, `/access-demo`, kreiranje naloga sa novim emailom | `201`, `id` novog naloga i Success `account.created` |
| 1a | Odjava, pa prijava lozinkom kao upravo napravljeni nalog | uspešna prijava, `/api/auth/me` vraća `id` iz koraka 1 |
| 2 | Isti email ponovo, pa sa velikim slovima | `409 identifier_taken` |
| 3 | Slaba lozinka ili neispravan email | `400 invalid_input`, ništa nije upisano |
| 4 | Prijava kao `student@example.com`, pa pokušaj kreiranja naloga | `403` |
| 4a | Pokrenuti IDN-01 integracione testove otkazivanja i prekida konekcije u testnoj bazi | Bez upisa naloga i audita u proveravanim scenarijima pre commit-a |
| 5 | `/login` → **Sign in with external account (OIDC)** → Keycloak korisnik `student` | završava na `/`, `/api/auth/me` vraća `2222…` |
| 6 | Isto ponovo | isti nalog |
| 7 | OIDC kao `fake-teacher` (email nije potvrđen) | `/login?oidc=failed` |
| 8 | OIDC kao `stranger` (nalog ne postoji) | `/login?oidc=failed`, nalog nije napravljen |
| 9 | OIDC kao `blocked` | `/login?oidc=failed` |
| 10 | Kod Keycloak-a klik na „Cancel“ | `/login?oidc=failed` |

Provera baze posle scenarija 5 i 6 (uvek **jedan** red, menja se samo `last_login_at`):

```powershell
docker compose exec db psql -U securitylab_bootstrap -d securitylab -c "select account_id, issuer, linked_at, last_login_at from identity.external_logins"
```

Keycloak uvozi realm samo pri prvom pokretanju kontejnera. Posle izmene `infra/keycloak/security-lab-realm.json` ili lozinki: `docker compose --profile oidc up -d --force-recreate keycloak`.

## Implementirano i planirano

| Implementirano | Planirano |
|---|---|
| IDN-01: servis nad `identity.accounts` (isto skladište kao prijava i OIDC), validacija, BCrypt heš, unique indeks, admin endpoint preko ACC-05, React forma, transakcijski audit i regresioni testovi | Izbor uloge pri kreiranju naloga |
| IDN-01: selektivna obrada DB grešaka, zaštita logova i HTTP 503 | Potvrda ugovora Tima 12 i završna regresiona provera |
| IDN-08: OIDC prijava (code + PKCE), mapiranje bez dupliranja, ista sesija i audit kao IDN-02 | Završetak frontend MFA toka |
| Keycloak test IdP, konfiguracija `Oidc:*` sa proverom pri startu | Ručno povezivanje i raskidanje spoljnog identiteta iz UI-ja |
| Dugme i generička poruka na login stranici | Podrška za više IdP-ova |
| 37 backend + 6 frontend testova za IDN-08 | Skrivanje admin forme od korisnika koji nisu administratori (server ih već odbija sa 403) |
