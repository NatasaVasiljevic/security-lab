# Project component: ASN-02, filtriranje dodela studenta

**Team:** 16

**Student:** Danica Nikolić (PR 98/2022)

**Specification requirements:** ASN-02 (povezano: ASN-20, ASN-05, ASN-06, ASN-09)

## Responsibilities and boundaries

- Processes and user scenarios: student traži listu svojih zadataka. Servis vraća samo dodele sa kurseva na koje je student aktivno upisan, i samo polja koja student sme da vidi.
- Contracts with other modules:
  - `IMyAssignmentsService` (nudimo): koristi ga API endpoint `GET /api/me/assignments` (Lazar, tim 16).
  - `IStudentCourseReader` (tražimo): aktivni kursevi studenta, implementacija nad modulom za upise (tim 10, ACC-02).
  - `IAssignmentRepository` (koristimo): dodele kurseva, modul `Platform.Assignments` (tim 15).
- Implementation status: modul `Platform.AssignmentOverview`, model `StudentAssignmentView`, oba ugovora, `MyAssignmentsService` i 4 NUnit testa su implementirani (PR #114). Endpoint `GET /api/me/assignments` (PR #132) i privremeni in-memory podaci za Development su implementirani. Ruta je zaštićena radnjom `assignment.list.visible` (ACC-05), servisi koriste result pattern (PR #454), a odbijeni zahtevi ostavljaju trag u logu i auditu. Pravila za arhivirane, istekle i duplikate i povezivanje sa pravim modulima su planirani.

## Component architecture

```mermaid
flowchart LR
  subgraph T16["Tim 16: ASN-02"]
    API["GET /api/me/assignments<br/>(Lazar)"]
    SVC["MyAssignmentsService<br/>(Danica)"]
    VIEW["StudentAssignmentView"]
  end

  ID["IIdentityContext<br/>sesija, tim 1 (IDN-02)"]
  ACC["Kontrola pristupa<br/>assignment.list.visible (ACC-05)"]
  READER[["IStudentCourseReader"]]
  MEM["Upisi na kurseve<br/>tim 10 (ACC-02)"]
  REPO[["IAssignmentRepository"]]
  ASN["Dodele i rokovi<br/>tim 15 (ASN-04, ASN-06)"]
  GRP["Dodela grupi<br/>tim 13 (ASN-05)"]

  API -->|ID studenta iz sesije| ID
  API -->|da li sme da pozove| ACC
  API -->|IMyAssignmentsService| SVC
  SVC -->|aktivni kursevi studenta| READER
  READER -. adapter, planirano .-> MEM
  SVC -->|dodele za kurseve| REPO
  REPO -. implementacija, planirano .-> ASN
  SVC -. filtriranje po grupi, planirano .-> GRP
  SVC -->|samo dozvoljena polja| VIEW
```

Pune strelice postoje u kodu. Isprekidane su planirane veze sa modulima drugih timova. Kutije sa duplim ivicama su ugovori (interfejsi) na granici modula. Do povezivanja sa pravim modulima, ugovore u Development okruženju zamenjuju privremene in-memory klase `DevelopmentStudentCourseReader` i `DevelopmentAssignmentRepository`, a izvan Developmenta se registruju `UnavailableMyAssignmentsService` i `UnavailableAssignmentLockService`, koji bez izuzetka vraćaju ishod „nedostupno“.

## Data flow diagram

```mermaid
flowchart LR
  subgraph CLIENT["Granica poverenja: klijent (browser)"]
    S["Student"]
  end

  subgraph SERVER["Granica poverenja: server"]
    P1["P1 Endpoint<br/>GET /api/me/assignments"]
    P2["P2 Provera pristupa<br/>Access, assignment.list.visible"]
    P3["P3 Filtriranje dodela<br/>(MyAssignmentsService)"]
    D1[("D1 Sesije<br/>tim 1")]
    D2[("D2 Upisi na kurseve<br/>tim 10")]
    D3[("D3 Dodele<br/>tim 15")]
    D4[("D4 Audit zapisi<br/>šema audit")]
  end

  S -->|zahtev + sesijski kolačić| P1
  P1 -->|čita ID studenta| D1
  P1 -->|sesija, assignment.list.visible?| P2
  P2 -->|dozvoljeno ili odbijeno| P1
  P1 -->|ID studenta iz sesije| P3
  P3 -->|čita aktivne kurseve| D2
  P3 -->|čita dodele za te kurseve| D3
  P3 -->|lista StudentAssignmentView| P1
  P2 -->|odbijeno: audit access.denied| D4
  P1 -->|JSON lista, 401 ili 503| S
```

Sve što dolazi od klijenta je nepouzdano. Klijent ne šalje ID studenta: on se uzima iz sesije na serveru. Odluka o tome šta student vidi donosi se na serveru, ne u interfejsu.

P2 je centralni Access middleware: ruta traži `RequireAccess("assignment.list.visible")`, istu radnju kao `GET /api/assignments`. Radnja ima opseg `Authenticated` bez resursa, a subjekat dolazi iz sesije; bez aktivne sesije zahtev se odbija sa 401 pre endpointa, uz log i audit zapis `access.denied` sa istim `correlationId` kao `X-Correlation-ID`, bez sesijskog tokena. `assignment.read.own` (opseg `Course`, resurs `assignment`) se ne koristi, jer ruta nema ID kursa.

## Endpoint

`GET /api/me/assignments`, bez parametara. Student dolazi iz sesije (kolačić `SecurityLab.Session`); parametri poput `?studentId=` se ignorišu.

| Situacija | Odgovor |
|---|---|
| Bez sesije, nepoznata ili opozvana sesija, sesija sa čekanjem na MFA | 401 (iz Access middleware-a ili `{ "error": "unauthenticated", "correlationId": "..." }` iz endpointa) |
| Važeća sesija | 200 |
| Upisi, dodele, preduslovi ili pokušaji nisu povezani (izvan Developmenta) | 503 `{ "error": "service_unavailable", "correlationId": "..." }`, bez podataka i detalja greške |

```json
{
  "assignments": [
    {
      "assignmentId": "a0000000-0000-0000-0000-000000000001",
      "courseId": "21000000-0000-0000-0000-000000000001",
      "publishedLabRevisionId": "rev-sql-injection-1",
      "availableFromUtc": null,
      "dueAtUtc": "2027-01-31T22:59:00+00:00",
      "maxAttempts": 3,
      "isLocked": false,
      "missingAssignmentIds": [],
      "availability": "available",
      "courseName": "Osnove informacione bezbednosti"
    }
  ],
  "correlationId": "526bc5edf9f346f6bebb5994898349e8"
}
```

Datumi su UTC, `availableFromUtc` može biti `null`. Odgovor ima `Cache-Control: no-store`. `correlationId` u telu je isti kao `X-Correlation-ID` header. Vrednosti `availability` (`available`, `notYetAvailable`, `deadlinePassed`, `locked`, `archived`, `unavailable`) su stabilne: nova vrednost se samo dodaje, jer ih frontend prevodi. `courseName` je naziv kursa samo za prikaz: u Developmentu dolazi iz privremenih podataka, a van njega iz modula kurseva Tima 21 (`ICourseService`, koji sam proverava članstvo pozivaoca); kad naziv nije dostupan, vrednost je `null`, a lista i dalje radi. Naziva vežbe nema, jer dodela (tim 15) čuva samo ID revizije. Vremenska zona kursa ne postoji u backendu, pa se rok prikazuje u lokalnoj zoni sa oznakom.

Podaci za Development (privremeni): student `student@example.com` (`22222222-2222-2222-2222-222222222222`) je upisan na kurseve „Osnove informacione bezbednosti“ (`21000000-0000-0000-0000-000000000001`) i „Bezbednost veb aplikacija“ (`…0002`), sa istim ID-jevima i nazivima kao razvojni kursevi Tima 21, a postoji i dodela na kursu `…0003` koju ne sme da vidi.

Ručna provera: u `.env` moraju da postoje `ConnectionStrings__Identity`, `Seed__DevelopmentPassword` i `ConnectionStrings__Audit`, a lokalna audit baza mora biti podešena (vidi `.env.example` i `docs/DEVELOPMENT.md`, odeljak „Local Audit database“; bez nje prijava vraća 503). Zatim `docker compose up -d db`, `dotnet run --project backend/Platform.Api --urls http://localhost:5080`, `GET /api/auth/csrf`, prijava kao `student@example.com` na `POST /api/auth/login` sa `X-CSRF-TOKEN` i `GET /api/me/assignments` sa dobijenim kolačićem.

## Decisions and dependencies

| Tema | Odluka |
|---|---|
| Tuđi moduli | Ne čitamo tuđe baze, već koristimo ugovore (`IStudentCourseReader`, `IAssignmentRepository`). |
| Polja u odgovoru | `StudentAssignmentView` ne sadrži interna pravila dodele (npr. `AllowStartAfterDeadline`). |
| Odbrana u dubinu | Dodela sa kursa koji nije studentov odbacuje se čak i ako je repozitorijum vrati. |
| ACC-17 (provera aktivnog upisa) | Ne radi nijedan tim. Aktivnost upisa (`Active` + `Student`) proverava adapter za `IStudentCourseReader`. |
| ASN-09 (otkazivanje) | Ne radi nijedan tim. Otkazana dodela = status `Archived`; prikazuju se samo `Active` dodele (sprint 2). |
| ASN-01, ASN-03, ASN-17 | Ne radi nijedan tim. Dodele dolaze iz test podataka; istek računa `Assignment.GetAvailability` (tim 15). |
| Istekle dodele | Ne prikazuju se, uz poštovanje individualnog produženja (ASN-06, tim 15) (sprint 2). |
| ASN-20 (bez duplikata) | Ne radi nijedan tim; pokriva ga naše pravilo protiv duplikata (sprint 2). |
| ASN-05 (grupe) | Radi tim 13; filtriranje po grupi kad model bude dostupan. |
| ID kursa | Kod tima 15 `string`, kod članstava `Guid`; usaglašavanje sa timovima 21 i 15. |

## Security requirements

- Server-side access checks: Access middleware traži radnju `assignment.list.visible` sa subjektom iz sesije, endpoint još jednom proverava identitet, a servis vraća samo dodele kurseva na koje je student aktivno upisan.
- Input validation and sensitive data: prazan ID studenta daje ishod `InvalidStudent` (result pattern, bez izuzetaka), što endpoint pretvara u 401; odgovor sadrži samo polja iz `StudentAssignmentView`.
- Negative scenarios:

| Pretnja | Kontrola | Test |
|---|---|---|
| Student vidi dodelu tuđeg kursa | filtriranje po aktivnim kursevima | `Student_DoesNotSeeAssignmentFromOtherCourse` |
| Greška u tuđem modulu vrati tuđu dodelu | ponovna provera kursa u servisu | `ForeignAssignment_IsFilteredEvenIfRepositoryReturnsIt` |
| Zahtev bez identiteta studenta | odbijanje praznog ID-ja | `EmptyStudentId_IsRejected` |
| Student traži tuđu listu menjanjem ID-ja (IDOR) | ID se uzima samo iz sesije (endpoint) | `ClientCannotChooseTheStudent_SessionAlwaysWins` |
| Neprijavljen korisnik | 401, servis se ne poziva | `NoSessionCookie_Returns401_AndServiceIsNotCalled` |
| Opozvana ili nepoznata sesija | 401, servis se ne poziva | `UnknownOrRevokedSession_Returns401_AndServiceIsNotCalled` |
| Sesija koja čeka MFA | 401, servis se ne poziva | `SessionWithPendingMfa_Returns401_AndServiceIsNotCalled` |
| Odgovor otkriva interna polja | poseban DTO odgovora | `ResponseContainsOnlyStudentVisibleFields` |
| Izvan Developmenta vraćeni izmišljeni podaci | servisi vraćaju „nedostupno“, endpoint 503 bez podataka | `OutsideDevelopment_FailsClosed_InsteadOfReturningInventedData` |
| Opozvana sesija posle prave odjave i dalje daje pristup | prava sesija u PostgreSQL-u, odjava je opoziva | `Login_List_Logout_RevokedSessionIsRejected` |
| Odbijen zahtev bez traga, ili token u logu | Access log + audit `access.denied` sa istim `correlationId` | `RequestWithUnknownSession_IsLogged_WithoutTheToken`, `DeniedRequest_LeavesAuditRecordWithSameCorrelationId_WithoutToken` |
| `correlationId` u odgovoru se ne može povezati sa logom | isti ID kao `X-Correlation-ID` | `CorrelationIdInBody_MatchesResponseHeader` |

## Evidence of work

- Pull requests: #114 (servis), #132 i #137 (endpoint i podaci), #454 (result pattern, `correlationId`), #458 (prava sesija), #460 (trag odbijenih zahteva).
- Run instructions: `dotnet test backend/Platform.AssignmentOverview.Tests` i `dotnet test backend/Platform.MyAssignments.Tests`
- Tests and results (04.12.2026, Release): `Platform.AssignmentOverview.Tests` 17/17 i `Platform.MyAssignments.Tests` 29/29 (sa PR #460; testovi sa pravom bazom traže Docker). Endpoint je ručno proveren na pokrenutom API-ju: bez prijave 401, kao `student@example.com` 200 sa četiri dodele (jedna zaključana), posle odjave 401.
- Next steps: pravila za arhivirane, istekle i duplikate; individualni rok (ASN-06) kad tim 15 da čitač produženja; adapter nad modulom tima 10 i prava implementacija dodela tima 15.