# Project component: ASN-02, API liste dodela studenta

**Team:** 16

**Student:** Lazar Mitrović (PR 54/2022)

**Specification requirements:** ASN-02 (povezano: ASN-07, ASN-10, ACC-05, IDN-02, AUD-01, SEC-05)

## Responsibilities and boundaries

- Processes and user scenarios: prijavljen student otvori „Moji zadaci“, a frontend pozove `GET /api/me/assignments`. Endpoint uzima studenta iz sesije, a ne iz zahteva, pita servis za listu i zaključanost i vraća samo polja koja student sme da vidi. Svaki odgovor i svaki zapis u logu nose isti `correlationId`.
- Contracts with other modules:
  - `GET /api/me/assignments` (nudimo): koristi ga stranica „Moji zadaci“ (Strahinja, [ASN-02-frontend.md](ASN-02-frontend.md)).
  - `IIdentityContext` (koristimo): korisnik iz sesije (tim 1, IDN-02). Sesija koja čeka MFA ne daje prijavljenog korisnika, pa je odgovor `401`.
  - Access middleware (koristimo): radnja `assignment.list.visible` (ACC-05), ista kao za `GET /api/assignments`.
  - `IMyAssignmentsService` (koristimo, Danica): lista dodela koje student sme da vidi ([ASN-02-filtering.md](ASN-02-filtering.md)).
  - `IAssignmentLockService` (koristimo, Tamara): zaključanost po dodeli ([ASN-07-locked-view.md](ASN-07-locked-view.md)).
  - `ICourseNameReader` (nudimo i koristimo): naziv kursa; u Developmentu iz privremenih podataka, inače preko `ICourseService` tima 21 (`Team21CourseNameReader`).
  - `ICorrelationContext` (koristimo): correlation ID zahteva (AUD-01); isti je u telu odgovora i u headeru `X-Correlation-ID`.
- Implementation status: endpoint, registracija servisa po okruženju (`MyAssignmentsModule`), privremeni podaci za Development, result pattern, trag odbijenih zahteva u logu i auditu, naziv kursa i `503` bez detalja pri otkazu zavisnosti su implementirani i testirani. Van Developmenta upisi i trajne dodele nisu povezani, pa endpoint vraća `503` bez podataka.

## Component architecture

```mermaid
flowchart LR
  WEB["Stranica „Moji zadaci“<br/>(Strahinja)"]

  subgraph T16["Tim 16: ASN-02 API (Lazar)"]
    API["GET /api/me/assignments<br/>MyAssignmentsEndpoints"]
    MOD["MyAssignmentsModule<br/>registracija po okruženju"]
    NAMES["Team21CourseNameReader<br/>ICourseNameReader"]
    ERR["UseUnhandledExceptionResponse<br/>503 bez detalja"]
  end

  ACC["Access middleware<br/>assignment.list.visible (ACC-05)"]
  ID[["IIdentityContext<br/>sesija, tim 1 (IDN-02)"]]
  CORR[["ICorrelationContext<br/>AUD-01"]]
  SVC[["IMyAssignmentsService<br/>(Danica)"]]
  LOCK[["IAssignmentLockService<br/>(Tamara)"]]
  T21["ICourseService<br/>tim 21 (ACC-01)"]

  WEB -->|kolačić sesije| ACC
  ACC -->|dozvoljeno| API
  API -->|korisnik iz sesije| ID
  API -->|correlationId| CORR
  API -->|lista za studenta| SVC
  API -->|zaključanost| LOCK
  API -->|nazivi kurseva iz liste| NAMES
  NAMES --> T21
  MOD -. bira implementacije .-> SVC
  MOD -. bira implementacije .-> LOCK
  ERR -. otkaz zavisnosti .-> API

  style T16 fill:#0f172a,stroke:#60a5fa,stroke-width:3px,color:#f8fafc
```

Blok sa plavim okvirom je moj deo. Kutije sa duplim ivicama su ugovori (interfejsi) na granici modula. Pune strelice su pozivi u toku zahteva. Isprekidane strelice nisu pozivi u toku zahteva: modul pri pokretanju bira implementacije, a obrađivač greške reaguje samo kad zavisnost pukne. `MyAssignmentsModule` bira implementacije prema okruženju:
- **Development:** pravi servisi nad privremenim podacima (`DevelopmentStudentCourseReader`, `DevelopmentAssignmentRepository`, `DevelopmentLockData`).
- **Uz `MyAssignments__UseCourseMembership=true`:** kursevi iz modula tima 21 i centralnih članstava.
- **Van Developmenta:** `UnavailableMyAssignmentsService` i `UnavailableAssignmentLockService`, koji bez izuzetka vraćaju ishod „nedostupno“.

## Data flow diagram

```mermaid
flowchart LR
  subgraph CLIENT["Granica poverenja: klijent (browser), nepouzdano"]
    S["Student"]
  end

  subgraph SERVER["Granica poverenja: server"]
    P1["P1 Access<br/>assignment.list.visible"]
    P2["P2 Endpoint<br/>GET /api/me/assignments"]
    P3["P3 Lista i zaključanost<br/>(Danica, Tamara)"]
    P4["P4 Nazivi kurseva<br/>ICourseNameReader"]
  end

  subgraph DATA["Granica poverenja: skladišta"]
    D1[("D1 Sesije<br/>tim 1")]
    D2[("D2 Upisi, dodele, preduslovi")]
    D3[("D3 Kursevi<br/>tim 21")]
    D4[("D4 Log i audit<br/>access.denied")]
  end

  S -->|zahtev + kolačić sesije| P1
  P1 -->|proverava sesiju| D1
  P1 -->|odbijeno: log i audit, bez tokena| D4
  P1 -->|401 sa correlationId| S
  P1 -->|dozvoljeno| P2
  P2 -->|ID studenta iz sesije| P3
  P3 -->|čita| D2
  P3 -->|samo dozvoljene dodele, isLocked| P2
  P2 -->|ID-jevi kurseva iz liste| P4
  P4 -->|čita naziv uz proveru članstva| D3
  P2 -->|nedostupno: log sa correlationId| D4
  P2 -->|200 lista, 401 ili 503, no-store| S
```

Sve što dolazi od klijenta je nepouzdano. Klijent ne šalje ID studenta. Parametri poput `?studentId=` se ignorišu, a student se uvek uzima iz sesije. Nazivi se traže samo za kurseve iz već filtrirane liste, pa endpoint ne može da otkrije naziv tuđeg kursa. Odbijeni i neuspeli zahtevi ostavljaju trag u logu (i auditu, za odbijanje) sa istim `correlationId` kao u odgovoru, bez sesijskog tokena.

## Endpoint

Pun ugovor odgovora (polja, primer JSON-a, vrednosti `availability`, razvojni podaci i ručna provera) je u [ASN-02-filtering.md](ASN-02-filtering.md#endpoint). Ovde su odluke samog endpointa.

| Situacija | Odgovor |
|---|---|
| Bez sesije, nepoznata ili opozvana sesija | `401` iz Access middleware-a, uz log i audit `access.denied` |
| Sesija koja čeka MFA, ili prazan ID studenta | `401 { "error": "unauthenticated", "correlationId": "..." }` |
| Važeća sesija | `200 { "assignments": [...], "correlationId": "..." }` |
| Servis ili zaključanost nisu povezani (van Developmenta) | `503 { "error": "service_unavailable", "correlationId": "..." }`, bez podataka; u logu je ugovor koji nedostaje |
| Zavisnost pukne (baza, timeout) | isti `503` preko `UseUnhandledExceptionResponse`; u logu ruta, tip greške i `correlationId` |

Svaki odgovor ima `Cache-Control: no-store`. Vrednosti `availability` su stabilne: nova vrednost se samo dodaje, jer ih frontend prevodi. Nepoznata vrednost iz servisa daje `unavailable` (fail closed). `courseName` je `null` kad naziv nije dostupan, a lista i dalje radi.

## Decisions and dependencies

| Tema | Odluka |
|---|---|
| Ko je student | Samo iz sesije (`IIdentityContext`); zahtev ne može da izabere studenta. |
| Autorizacija | Ruta traži `assignment.list.visible` (opseg `Authenticated`, bez resursa). `assignment.read.own` se ne koristi, jer ruta nema ID kursa. |
| Bez izuzetaka | Servisi vraćaju rezultat (`OverviewResult`), a endpoint ga mapira na HTTP status. Endpoint nema `try/catch`; otkaz zavisnosti na ovoj ruti pretvara obrađivač u `503`. |
| `correlationId` | Isti u telu, u headeru `X-Correlation-ID` i u logu, da se odgovor poveže sa zapisom. |
| Naziv kursa | Samo za prikaz; čita se preko `ICourseService` tima 21, koji sam proverava članstvo pozivaoca. |
| Van Developmenta | Kontrolisan `503` bez izmišljenih podataka, dok timovi 10 i 15 ne povežu upise i trajne dodele. |

## Security requirements

- Server-side access checks: Access middleware traži radnju `assignment.list.visible` sa subjektom iz sesije, a endpoint još jednom proverava da je korisnik prijavljen. Filtriranje po kursu i grupi radi servis na serveru.
- Input validation and sensitive data: endpoint nema ulaznih parametara. Odgovor sadrži samo polja iz `StudentAssignmentView`, zaključanost i naziv kursa. Greške ne sadrže tip izuzetka, poruku, host, port ni stack trace. Log ne sadrži sesijski token.
- Negative scenarios:

| Pretnja | Kontrola | Test |
|---|---|---|
| Student traži tuđu listu menjanjem ID-ja (IDOR) | ID samo iz sesije | `ClientCannotChooseTheStudent_SessionAlwaysWins` |
| Neprijavljen korisnik | `401`, servis se ne poziva | `NoSessionCookie_Returns401_AndServiceIsNotCalled` |
| Opozvana ili nepoznata sesija | `401`, servis se ne poziva | `UnknownOrRevokedSession_Returns401_AndServiceIsNotCalled` |
| Sesija koja čeka MFA | `401`, servis se ne poziva | `SessionWithPendingMfa_Returns401_AndServiceIsNotCalled` |
| Sesija i dalje važi posle prave odjave | prava sesija u PostgreSQL-u, odjava je opoziva | `Login_List_Logout_RevokedSessionIsRejected`, `WrongPassword_GivesNoSession_AndListStaysClosed` |
| Odgovor otkriva interna polja | poseban DTO odgovora | `ResponseContainsOnlyStudentVisibleFields` |
| Nepoznat status dodele prikazan kao dostupan | nepoznata vrednost daje `unavailable` | `UnknownAvailability_FailsClosed` |
| Odbijen zahtev bez traga, ili token u logu | Access log i audit `access.denied` sa istim `correlationId` | `DeniedRequest_LeavesAuditRecordWithSameCorrelationId_WithoutToken`, `RequestWithUnknownSession_IsLogged_WithoutTheToken`, `RequestWithoutSession_IsLoggedWithResponseCorrelationId` |
| `correlationId` se ne može povezati sa logom | isti ID u telu, headeru i logu | `CorrelationIdInBody_MatchesResponseHeader`, `UnavailableService_IsLoggedWithSameCorrelationId_DetailOnlyInLog` |
| Otkaz zavisnosti otkrije interne detalje | `503` bez detalja | `ServiceException_GivesControlled503_WithoutLeakingDetails`, `PrerequisiteDatabaseUnreachable_Returns503_WithoutDataOrErrorDetails` |
| Van Developmenta vraćeni izmišljeni podaci | servisi „nedostupno“, endpoint `503` bez podataka | `OutsideDevelopment_FailsClosed_InsteadOfReturningInventedData` |
| Naziv tuđeg kursa u odgovoru | nazivi samo za kurseve iz filtrirane liste | `VisibleCourse_GetsName_ForeignCourseIsOmitted` |

## Evidence of work

- Pull requests (ASN-02 API): #132 (endpoint), #137 (registracija servisa i privremeni podaci), #454 (result pattern, `correlationId`), #458 (test sa pravom prijavom i opozvanom sesijom), #460 (trag odbijenih zahteva u logu i auditu), #461 (dokumentacija endpointa), #494 (naziv kursa), #609 (`503` bez detalja, endpoint bez `try/catch`).
- Ostalo što sam uradio za tim 16: API nastavnika za preduslove (#583, [ASN-07-teacher-prerequisites-api.md](ASN-07-teacher-prerequisites-api.md)), integracioni test celog toka (#584, [ASN-07-full-flow.md](ASN-07-full-flow.md)), lista nad članstvima (#585), naziv laboratorije (#586), dokumentacija i DFD za KT2 (#590), sinhronizacija sa `main` (#605), seed skripta (#597).
- Run instructions: `dotnet test backend/Platform.MyAssignments.Tests` (testovi sa pravom bazom traže Docker).
- Tests and results: `Platform.MyAssignments.Tests` 88/88 (06.12.2026, posle #609), od toga za endpoint: `MyAssignmentsEndpointTests` (20), `MyAssignmentsRealSessionTests` (3), `MyAssignmentsDeniedRequestLogTests` (3), `Team21CourseNameReaderTests` (3), `MyAssignmentsWithDataTests` (7).
- Next steps: povezivanje sa trajnim upisima i dodelama (timovi 10 i 15), kada endpoint van Developmenta prestaje da vraća `503`.
