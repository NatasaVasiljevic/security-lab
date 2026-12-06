# Projektna komponenta: IDN-05 / REV-05 — integracioni testovi

**Tim:** 4

**Student:** Nikola Tasić, PR68/2023

**Zahtevi iz specifikacije:** IDN-05 (ograničenje broja pokušaja prijave), REV-05 (dvostepeno odobrenje objave); povezano: SEC-04, ACC-05, AUD-02, AUD-03, AUD-04, IDN-04

## Odgovornosti i granice

- **Procesi i korisnički scenariji:**
  - Napadač ili korisnik šalje zahteve za prijavu. Posle prekoračenja limita server vraća `429` + `Retry-After`, a tačna lozinka posle toga ne sme da dobije sesiju (IDN-05, SEC-04).
  - Autor predaje reviziju, pokušava da je sam odobri i dobija `403`. Nezavisni recenzent posle toga može da je odobri (REV-05).
  - Testovi proveravaju i šta ostaje u bazi: stanje revizije, zapis odluke i audit.
- **Ugovori sa drugim modulima:**
  - `POST /api/auth/login` (`AuthController`, IDN-02) i politika `RateLimitPolicies.Login` (IDN-05).
  - `POST /api/revisions/{id}/approve` i `ReviewService` / `RevisionApprovalPolicy` (REV-05, ACC-05).
  - Jedina izmena produkcionog koda je atribut `[EnableRateLimiting(RateLimitPolicies.Login)]` na `AuthController.Login` (#141). Bez njega je limiter bio registrovan, ali prava ruta za prijavu nije bila ograničena. Sve ostalo su testovi koji gađaju postojeće ugovore preko HTTP-a.
- **Status implementacije:**
  - IDN-05: `LoginEndpointRateLimitingTests` ima 12 test metoda (14 slučajeva). Osam su moje (limit, provera lozinke, sesija, klijent, `X-Forwarded-For`, IDN-04, log, uspešna prijava). Četiri metode (6 slučajeva) za audit odbijanja (`auth.login.throttled`, pad writer-a, prekid veze, timeout) dodao je kukicl03 u #204/#503.
  - IDN-05, blokada po nalogu: dva ranija `[Ignore]` testa su uklonjena. Blokadu po nalogu sa pravom bazom pokrivaju `AccountLockoutIntegrationTests` i `LoginLockoutIntegrationTests` (milanmilosev1), a ceo tok zaključavanja i otključavanja i moj `RevisionHttpWorkflowTests.CrossModule.cs`.
  - REV-05: `RevisionTwoStepApprovalHttpTests` ima 13 test metoda (14 slučajeva) nad pravim PostgreSQL-om (Testcontainers). `RevisionHttpWorkflowTests.CrossModule.cs` ima 2 testa celog toka kroz module.
  - Testovi otključavanja (`AccountUnlockIntegrationTests`) premešteni su u `Integration/Accounts` i prebačeni na deljeni host i bazu (#539, issue #262).
  - CI: svi navedeni projekti su u `backend/SecurityLab.slnx` i pokreću se automatski (vidi „Kontinuirana integracija”).

## Arhitektura komponente

```mermaid
flowchart LR
  subgraph TESTS["Test projekti"]
    T1["Platform.RateLimiting.Tests<br/>LoginEndpointRateLimitingTests"]
    T2["Platform.Laboratories.IntegrationTests<br/>RevisionTwoStepApprovalHttpTests"]
  end

  T1 -->|"Server.SendAsync bira IP klijenta,<br/>CSRF par sa GET /api/auth/csrf"| F1["WebApplicationFactory Program<br/>Production, Login limit 3 u 60 s"]
  T2 -->|"HttpClient sa sesijskim kolačićem,<br/>CSRF klijent, Idempotency-Key"| F2["WebApplicationFactory Program<br/>Production, konekcije na Testcontainers bazu"]

  subgraph IDN["IDN-05: zamenjeno u memoriji (ConfigureTestServices)"]
    FAKE1["FakeCredentialVerifier<br/>broji provere lozinke"]
    FAKE2["FakeSessionCreator<br/>NoMfaCredentialsStore"]
    FAKE3["ITrustedAuditWriter<br/>SuccessfulAuditWriter ili ThrottleAuditWriter<br/>unavailable, rejected, faulted, pending"]
    LOGS["CapturingLoggerProvider<br/>hvata log poruke"]
  end
  F1 -.-> FAKE1
  F1 -.-> FAKE2
  F1 -.-> FAKE3
  F1 -.-> LOGS

  subgraph API["Platform.Api: pravi pipeline iz Program.cs"]
    PIPE["CorrelationContext, CSRF, Access ACC-05,<br/>rate limiter IDN-05"]
    LOGIN["AuthController.Login<br/>EnableRateLimiting Login, LoginService"]
    REVAPI["ReviewEndpoints /api/revisions/:id/approve<br/>ReviewService"]
    POL["RevisionApprovalPolicy<br/>RevisionPermissions, kursni grantovi"]
    AUD["RevisionAccessAuditWriter: access.denied<br/>ITransactionalAuditWriter: revision.approved"]
  end
  F1 --> PIPE
  F2 --> PIPE
  PIPE --> LOGIN
  PIPE --> REVAPI
  REVAPI --> POL
  REVAPI --> AUD

  PG[("PostgreSQL 17<br/>identity, laboratories, audit,<br/>kursni grantovi")]
  F2 -->|"Testcontainers"| PG
  REVAPI --> PG
  POL --> PG
  AUD --> PG
  T2 -->|"direktne SQL provere stanja i audita"| PG
```

IDN-05 testovi ne koriste bazu: prave sesije, kredencijali, MFA store i audit writer zamenjeni su dvojnicima, a limiter, CSRF, Access i `AuthController` su pravi. Zato test sme da proveri samo ono što je vidljivo spolja (odgovor, zaglavlja, log, poruka koju audit writer primi). REV-05 testovi koriste pravi PostgreSQL, prave sesije, grantove, politiku i audit; ništa se ne simulira kao „dozvoljeno“.

### Putanja zahteva: IDN-05 (blokiran pokušaj prijave)

Redosled u `Program.cs`: `UseCorrelationContext`, `CsrfProtectionMiddleware`, `UseAccessControl`, pa `UseIdentityRateLimiting` (ForwardedHeaders, Routing, RateLimiter), pa tek onda endpoint.

```mermaid
sequenceDiagram
  autonumber
  participant T as Test
  participant M as Correlation, CSRF, Access
  participant L as Rate limiter (particija po IP)
  participant C as AuthController.Login
  participant V as FakeCredentialVerifier
  participant A as ITrustedAuditWriter (dvojnik)

  T->>M: POST /api/auth/login, CSRF par, RemoteIp klijenta A
  M->>L: zahtev prolazi
  alt unutar limita
    L->>C: dozvoljeno
    C->>V: VerifyAsync(email, lozinka)
    V-->>C: Invalid ili Valid
    C-->>T: 401 invalid_credentials ili 200 sa Set-Cookie sesije
  else iznad limita
    Note over L: OnRejected: log Rate limit exceeded sa correlation ID, bez emaila i lozinke
    L->>A: WriteAsync(auth.login.throttled, Denied, Anonymous), timeout 1 s, nezavisno od RequestAborted
    A-->>L: Recorded, Unavailable, Rejected, izuzetak ili ne odgovara u roku
    L-->>T: 429 rate_limited, Retry-After, Cache-Control no-store, X-Correlation-ID
  end
  Note over C,V: Blokiran zahtev ne stiže do kontrolera ni do provere lozinke, pa ni do sesije
```

Šta svaki ishod audita menja: ni jedan ne menja `429`, ne troši proveru lozinke i ne postavlja sesijski kolačić. `unavailable`, `rejected` i `faulted` se loguju bez dijagnostike writer-a, `pending` posle isteka od 1 s se loguje kao `timed out`, a prekid veze klijenta ne otkazuje već započet audit.

### Koraci odluke: REV-05 (approve)

Redosled u `ReviewService.ApplyAsync`. Svaki čvor koji vraća grešku ostavlja reviziju u `InReview`, bez zapisa odluke i bez `revision.approved` audita.

```mermaid
flowchart TB
  REQ["POST /api/revisions/:id/approve<br/>rowVersion, contentHash, Idempotency-Key"] --> G1
  G1{"Access revision.approve<br/>RevisionApprovalPolicy"}
  G1 -->|"nema politike kursa,<br/>ili autor a politika traži nezavisnost,<br/>ili nema approve grant za taj kurs"| D403["403 forbidden<br/>audit access.denied jednom, akter je pozivalac"]
  G1 -->|"dozvoljeno"| G2{"Access revision.read<br/>grant za taj kurs"}
  G2 -->|"nema read grant"| D403
  G2 -->|"dozvoljeno"| TX["Transakcija<br/>LabRevisions FOR UPDATE"]
  TX --> G3{"Idempotency-Key već<br/>u ReviewOperations?"}
  G3 -->|"isti sadržaj"| REPLAY["200 sa istim telom<br/>nema nove operacije ni audita"]
  G3 -->|"drugi sadržaj"| D409K["409 idempotency_key_reused"]
  G3 -->|"nov ključ"| G4{"rowVersion i contentHash<br/>odgovaraju reviziji?"}
  G4 -->|"ne"| D409H["409 revision_changed"]
  G4 -->|"da"| G5{"CoursePublishPolicies<br/>i Decide"}
  G5 -->|"revizija nije InReview"| D409S["409 invalid_state"]
  G5 -->|"autor, politika traži nezavisnost<br/>(odbrana u dubinu iza Access sloja)"| D403S["403 self_approval_forbidden"]
  G5 -->|"u redu"| PUB["Validacija publikacije,<br/>hash snapshota, broj revizije"]
  PUB --> SAVE["ReviewOperation i RevisionDecision<br/>RequiresIndependentApproval iz politike u tom trenutku<br/>revision.approved audit u istoj transakciji"]
  SAVE --> OK["200, Published"]
```

Pokrivenost testovima (`RevisionTwoStepApprovalHttpTests`):

- **403 `forbidden`:** `AuthorSelfApproval…`, `DeniedSelfApproval_IsAuditedOnce…`, `PolicyTightenedAfterSubmission…` (autor), `PolicyRowRemovedAfterSubmission…` (politika obrisana, niko ne sme), `ReviewerWithoutAnyApproveGrant…`, `ReviewerWithApproveGrantOnlyInAnotherCourse…`, `…WithApproveButWithoutReadGrant…`, `AdministratorWithoutCourseGrant…` (globalna administratorska uloga ne zaobilazi kursne grantove).
- **200, `Published`:** `IndependentReviewer_CanApprove…`, `AdministratorWithExplicitCourseGrant…`, `PolicyTightenedAfterSubmission…` (recenzent).
- **409 `revision_changed`:** `Approve_WithModifiedContentHash…`.
- **Idempotentnost:** `Submit_RetriedWithSameIdempotencyKey…` (replay), `Submit_ReusingIdempotencyKeyWithDifferentPayload…` (`idempotency_key_reused`).
- **409 `invalid_state`:** `Submit_WhenRevisionIsAlreadyInReview…` (isti čvor, ali za `submit`).
- **Nije pokriveno:** `self_approval_forbidden` (domenska odbrana iza Access sloja), `publication_unavailable`, `validation_failed` (422), `audit_unavailable`.

## Dijagram toka podataka

DFD-ovi produkcionih komponenti su u `docs/components/identity/IDN-05.md`, `docs/components/identity/IDN-05-lockout.md` i `docs/components/REV-05-authorization/DATA-FLOW.md`. Tok samih testova:

```mermaid
flowchart LR
  TEST["Test"] -->|"IDN-05: email, lozinka, CSRF par, IP klijenta,<br/>opciono X-Forwarded-For, X-Correlation-ID, kolačić"| API["Platform.Api"]
  TEST -->|"REV-05: submit ili approve sa rowVersion,<br/>contentHash, Idempotency-Key, sesijski kolačić"| API
  API -->|"401 / 403 / 409 / 429 + Retry-After / 200<br/>Cache-Control, X-Correlation-ID, Set-Cookie"| TEST
  API -->|"REV-05: odluka, operacija i audit<br/>u istoj transakciji"| DB[("PostgreSQL")]
  API -->|"IDN-05: auth.login.throttled<br/>Anonymous, bez detalja"| AW["ITrustedAuditWriter<br/>dvojnik u memoriji"]
  API -->|"log: Rate limit exceeded + correlation ID,<br/>bez emaila i lozinke"| LOG["CapturingLoggerProvider"]
  DB -->|"SQL: LabRevisions, RevisionDecisions,<br/>ReviewOperations, audit.audit_events"| TEST
  AW -->|"Writes: tip, ishod, akter, correlation ID"| TEST
  LOG -->|"Messages"| TEST
```

Test uvek proverava dvoje: odgovor koji vidi klijent i trag koji je ostao (kod REV-05 stanje u bazi i audit, kod IDN-05 log i poruku koju je primio audit writer).

## Bezbednosni zahtevi

- **Serverske provere pristupa:**
  - Samoodobravanje autora se odbija na serveru kad kurs traži nezavisno odobrenje, čak i kad autor ima approve pravo.
  - Recenzent bez approve prava za taj kurs (ili samo za drugi kurs, ili bez read prava) ne može da odobri.
  - Ako politika kursa ne postoji, niko ne može da objavi (fail closed).
  - Politika važi u trenutku odluke, ne u trenutku predaje.
- **Validacija ulaza i osetljivi podaci:**
  - Odgovor 429 je isti za postojeći i nepostojeći email (IDN-04).
  - Log ne sadrži email ni lozinku (AUD-03). Odbijanje u logu nosi isti correlation ID kao odgovor (AUD-04).
  - Lažni `X-Forwarded-For` se ignoriše kad proxy nije naveden.
  - Odbijeno samoodobravanje se u auditu beleži jednom kao `access.denied`, sa autorom kao akterom.
  - Testovi koriste sintetičke naloge i privremenu bazu, bez stvarnih korisnika i tajni.
- **Negativni scenariji (pokriveni testovima):**
  - Blokirani zahtev ne stiže do provere lozinke.
  - Tačna lozinka posle blokade vraća 429 i ne postavlja sesijski kolačić.
  - Odbijeno odobrenje ne menja stanje: revizija ostaje `InReview`, verzija je ista, nema zapisa odluke i `revision.approved` audita.
  - Blokirani klijent ne utiče na drugog klijenta.

## Mapiranje kriterijuma prihvatanja

| Zahtev | Minimalni kriterijum | Gde je testirano |
| --- | --- | --- |
| IDN-05 / SEC-04 | Prekomerni neuspešni pokušaji aktiviraju usporavanje/blokadu | `LoginEndpointRateLimitingTests` (`FailedLogins_AboveTheLimit…`, `ThrottledAttempt_NeverReachesThePasswordCheck`, `CorrectPassword_FromAThrottledClient…`, `Throttling_IsPerClient…`, `RotatingForwardedForHeader…`). Blokada po nalogu: `RevisionHttpWorkflowTests.LoginLockoutAndAdminUnlock_…` (tri pogrešne lozinke zaključavaju nalog, otključavanje, ponovna prijava). |
| IDN-04 | Ne otkriva postojanje naloga | `Throttle429_IsIdenticalForExistingAndNonExistingEmail` |
| AUD-03 / AUD-04 | Tajne se ne upisuju u log; zahtev se prati kroz module | `ThrottledAttempt_IsLoggedWithCorrelationId_ButWithoutCredentials`; audit zaključavanja i otključavanja bez emaila i lozinke u `LoginLockoutAndAdminUnlock_…` |
| AUD-02 | Audit objave ima autora promene i objavljenu verziju | `RevisionPublication_AuthorSubmitsAndReviewerApproves_PublishesAndAuditsBothActors`, `IndependentReviewer_CanApprove_After…` (`revision.approved` sa recenzentom kao akterom i `authorId`) |
| REV-05 | Autor ne može sam da odobri reviziju ako je politika to zahtevala | `AuthorSelfApproval_WhenPolicyRequiresIndependence…`, `IndependentReviewer_CanApprove_After…`, `PolicyTightenedAfterSubmission…`, `PolicyRowRemovedAfterSubmission…` |
| ACC-05 | Odbijanje po defaultu, uz trajan zapis | `DeniedSelfApproval_IsAuditedOnce…`, `IndependentReviewer_WithoutApproveGrant…` (2 slučaja), `…WithApproveButWithoutReadGrant…`, `AdministratorWithoutCourseGrant_CannotApproveRevision` (globalna uloga ne zaobilazi kursni grant), `AdministratorWithExplicitCourseGrant_CanApproveRevision` |
| SEC-08 / OPS-01 | Revizija se ne menja mimo pravila; ponovljen zahtev ne pravi duplikat | `Approve_WithModifiedContentHash…` (409 `revision_changed`), `Submit_WhenRevisionIsAlreadyInReview…` (409 `invalid_state`), `Submit_RetriedWithSameIdempotencyKey…`, `Submit_ReusingIdempotencyKeyWithDifferentPayload…` |

## Kontinuirana integracija

Testovi ne traže posebnu CI konfiguraciju: svi projekti su u `backend/SecurityLab.slnx`.

- `.github/workflows/ci.yml`: posle `dotnet build` korak „Test backend solution with isolated Audit PostgreSQL” pokreće `scripts/audit/test-postgres.ps1`, koji izvršava `dotnet test backend/SecurityLab.slnx` (uključuje `Platform.RateLimiting.Tests`, `Platform.Identity.Tests` i `Platform.Laboratories.IntegrationTests`) i čuva TRX rezultate. Poseban korak obara build ako nijedan test nije izvršen, a rezultati se objavljuju kao artifact `backend-test-results-<sha>`.
- `.github/workflows/rev05.yml`: posao „REV-05 domain and persistence” posebno pokreće `Platform.Laboratories.Tests` i `Platform.Laboratories.IntegrationTests` (uključujući `RevisionTwoStepApprovalHttpTests`) i proverava da snapshot migracija odgovara modelu.

Neuspešan test u bilo kom od ova dva posla obara CI proveru PR-a (OPS-03).

## Dokaz o radu

- **PR-ovi:**
  - #141 (`29755e1a`): prvi IDN-05 i REV-05 testovi i atribut na `Login`;
  - #181: ovaj dokument;
  - #447: REV-05 negativni testovi (administrator, heš, idempotentnost, `invalid_state`) i `TEST-EVIDENCE.md`;
  - #452: test celog toka kroz module;
  - #539: testovi otključavanja na deljenom hostu (#262).
- **Fajlovi:**
  - `backend/Platform.Api/Controllers/Identity/AuthController.cs`
  - `backend/Platform.RateLimiting.Tests/LoginEndpointRateLimitingTests.cs`
  - `backend/Platform.Laboratories.IntegrationTests/RevisionTwoStepApprovalHttpTests.cs`
  - `backend/Platform.Laboratories.IntegrationTests/RevisionHttpWorkflowTests.CrossModule.cs`
  - `backend/Platform.Laboratories.IntegrationTests/RevisionHttpWorkflowTests.cs`
  - `backend/Platform.Identity.Tests/Integration/Accounts/AccountUnlockIntegrationTests.cs`
  - `docs/components/REV-05-authorization/TEST-EVIDENCE.md`
  - ovaj dokument
- **Pokretanje lokalno** (REV-05 i otključavanje zahtevaju Docker):
  - IDN-05: `dotnet test backend/Platform.RateLimiting.Tests --filter "FullyQualifiedName~LoginEndpointRateLimitingTests"`
  - REV-05: `dotnet test backend/Platform.Laboratories.IntegrationTests --filter "FullyQualifiedName~RevisionTwoStepApprovalHttpTests|FullyQualifiedName~RevisionHttpWorkflowTests"`
  - Otključavanje: `dotnet test backend/Platform.Identity.Tests --filter "FullyQualifiedName~AccountUnlockIntegrationTests"`
- **Testovi i rezultati:**
  - Istorijski (7.11.2026): pre atributa na `Login` 7 IDN-05 testova je padalo jer ruta nije vraćala 429. Atribut je dodat u #141.
    - Poslednje pokretanje: 5.12.2026 / commit `a6ab3c50`, CI run: https://github.com/owlCoder/security-lab/actions/runs/47571437890
    - IDN-05 (`LoginEndpointRateLimitingTests`): 14/14 prošlo, 0 palo, 0 preskočeno; trajanje ~17 s (procena).
    - REV-05 (`RevisionTwoStepApprovalHttpTests` + `RevisionHttpWorkflowTests`): svi testovi prošli, 0 palo, 0 preskočeno; trajanje ~72 s (procena, uključuje podizanje PostgreSQL kontejnera).
- **Pravilo tima (bez izuzetaka):** moji testovi nemaju `throw` ni `catch`. Pad audit-a i baze se simulira preko `AuditWriteResult` dvojnika i preimenovane audit tabele.
- **Moguća dopuna:** negativni testovi za grane koje ovi testovi ne pokrivaju (`self_approval_forbidden` iza Access sloja, `422 validation_failed`, `503 audit_unavailable`, `503 publication_unavailable`).
