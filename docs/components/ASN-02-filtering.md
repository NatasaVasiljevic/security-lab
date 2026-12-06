# Project component: ASN-02, filtriranje dodela studenta

**Team:** 16

**Student:** Danica Nikolić (PR 98/2022)

**Specification requirements:** ASN-02 (povezano: ASN-20, ASN-05, ASN-06, ASN-09)

## Responsibilities and boundaries

- Processes and user scenarios: student traži listu svojih zadataka. Servis vraća samo dodele sa kurseva na koje je student aktivno upisan, i samo polja koja student sme da vidi.
- Contracts with other modules:
  - `IMyAssignmentsService` (nudimo): koristi ga API endpoint `GET /api/me/assignments` (Lazar, tim 16).
  - `IStudentCourseReader` (tražimo): aktivni kursevi studenta. `MembershipStudentCourseReader` čita kurseve iz modula kurseva (tim 21, ACC-01), a aktivan upis studenta iz centralnih članstava (ACC-02). Uključuje se podešavanjem `MyAssignments:UseCourseMembership=true`; podrazumevano se u Developmentu koriste razvojni upisi.
  - `IAssignmentRepository` (koristimo): dodele kurseva, modul `Platform.Assignments` (tim 15).
  - `IDeadlineExtensionStore` (koristimo, opciono): individualni rok studenta, tim 15 (ASN-06). U Developmentu `DevelopmentDeadlineExtensionStore` (#571, `f5b633bc`): čitanje vraća „nema produženja“, pa važi opšti rok, a upis produženja vraća `503`. Van Developmenta `UnavailableDeadlineExtensionStore` (lista je tamo ionako `503`). Pravo skladište rokova (tim 15) još ne postoji.
  - `VisibleAssignmentsService` (koristimo, opciono): dodele koje student sme da vidi s obzirom na grupe, tim 13 (ASN-05). Bez njega se grupne dodele ne prikazuju (fail closed).
- Implementation status: modul `Platform.AssignmentOverview`, model `StudentAssignmentView`, oba ugovora, `MyAssignmentsService` i 4 NUnit testa su implementirani (PR #114). Endpoint `GET /api/me/assignments` (PR #132) i privremeni in-memory podaci za Development su implementirani. Ruta je zaštićena radnjom `assignment.list.visible` (ACC-05), servisi koriste result pattern (PR #454), a odbijeni zahtevi ostavljaju trag u logu i auditu. U sprintu 2 servis prikazuje samo `Active` dodele, uklanja duplikate (ASN-20), uzima u obzir individualni rok (ASN-06) i sklanja dodele tuđih grupa preko servisa tima 13 (ASN-05). Povezivanje sa pravim modulima tima 10 i 15 je planirano.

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
  MEM["Kursevi tim 21 (ACC-01)<br/>+ centralna članstva (ACC-02)"]
  VIS["VisibleAssignmentsService<br/>grupe, tim 13 (ASN-05)"]
  REPO[["IAssignmentRepository"]]
  ASN["Dodele i rokovi<br/>tim 15 (ASN-04, ASN-06)"]
  DL[["IDeadlineExtensionStore"]]

  API -->|ID studenta iz sesije| ID
  API -->|da li sme da pozove| ACC
  API -->|IMyAssignmentsService| SVC
  SVC -->|aktivni kursevi studenta| READER
  READER -->|MembershipStudentCourseReader| MEM
  SVC -->|dodele bez tuđih grupa| VIS
  VIS --> REPO
  SVC -->|bez tima 13: samo dodele za ceo kurs| REPO
  REPO -. trajno skladište, planirano .-> ASN
  SVC -->|individualni rok studenta| DL
  DL -. implementacija, planirano .-> ASN
  SVC -->|samo dozvoljena polja| VIEW
```

Pune strelice postoje u kodu. Isprekidane su planirane veze sa modulima drugih timova. Kutije sa duplim ivicama su ugovori (interfejsi) na granici modula. U Development okruženju dodele dolaze iz privremene klase `DevelopmentAssignmentRepository`. Kursevi studenta dolaze iz `DevelopmentStudentCourseReader`, ili iz modula kurseva i članstava kada je `MyAssignments:UseCourseMembership=true` (modul kurseva traži PostgreSQL, pa testovi i CI podrazumevano koriste razvojne upise). Izvan Developmenta se registruju `UnavailableMyAssignmentsService` i `UnavailableAssignmentLockService`, koji bez izuzetka vraćaju ishod „nedostupno“.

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
    P4["P4 Vidljivost po grupama<br/>(tim 13)"]
    D1[("D1 Sesije<br/>tim 1")]
    D2[("D2 Upisi na kurseve<br/>tim 10")]
    D3[("D3 Dodele<br/>tim 15")]
    D4[("D4 Audit zapisi<br/>šema audit")]
    D5[("D5 Članstva u grupama<br/>tim 13")]
    D6[("D6 Individualni rokovi<br/>tim 15")]
  end

  S -->|zahtev + sesijski kolačić| P1
  P1 -->|čita ID studenta| D1
  P1 -->|sesija, assignment.list.visible?| P2
  P2 -->|dozvoljeno ili odbijeno| P1
  P1 -->|ID studenta iz sesije| P3
  P3 -->|čita aktivne kurseve| D2
  P3 -->|ID studenta, kursevi| P4
  P4 -->|čita dodele| D3
  P4 -->|čita članstva| D5
  P4 -->|sakrivena dodela: access.denied| D4
  P4 -->|dodele koje student sme da vidi| P3
  P3 -->|čita rok za studenta i dodelu| D6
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
      "courseName": "Osnove informacione bezbednosti",
      "labTitle": "SQL injection: osnove"
    }
  ],
  "correlationId": "526bc5edf9f346f6bebb5994898349e8"
}
```

Datumi su UTC, `availableFromUtc` može biti `null`. Odgovor ima `Cache-Control: no-store`. `correlationId` u telu je isti kao `X-Correlation-ID` header. Vrednosti `availability` (`available`, `notYetAvailable`, `deadlinePassed`, `locked`, `archived`, `unavailable`) su stabilne: nova vrednost se samo dodaje, jer ih frontend prevodi. `courseName` je naziv kursa samo za prikaz: u Developmentu dolazi iz privremenih podataka, a van njega iz modula kurseva Tima 21 (`ICourseService`, koji sam proverava članstvo pozivaoca); kad naziv nije dostupan, vrednost je `null`, a lista i dalje radi. `labTitle` (ASN-07) je naziv laboratorije samo za prikaz, da student zna koju vežbu prvo treba da uradi. Dodela čuva samo ID revizije, pa naziv u Developmentu dolazi iz privremenih podataka (`DevelopmentLabTitleReader`), a van njega izvor još ne postoji (`UnavailableLabTitleReader`, vrednost `null`). Lista radi i bez naziva. Vremenska zona kursa ne postoji u backendu, pa se rok prikazuje u lokalnoj zoni sa oznakom.

Podaci za Development (privremeni): student `student@example.com` (`22222222-2222-2222-2222-222222222222`) je upisan na kurseve „Osnove informacione bezbednosti“ (`21000000-0000-0000-0000-000000000001`) i „Bezbednost veb aplikacija“ (`…0002`), sa istim ID-jevima i nazivima kao razvojni kursevi Tima 21, a postoji i dodela na kursu `…0003` koju ne sme da vidi.

Ručna provera: u `.env` moraju da postoje `ConnectionStrings__Identity`, `Seed__DevelopmentPassword` i `ConnectionStrings__Audit`, a lokalna audit baza mora biti podešena (vidi `.env.example` i `docs/DEVELOPMENT.md`, odeljak „Local Audit database“; bez nje prijava vraća 503). Zatim `docker compose up -d db`, `dotnet run --project backend/Platform.Api --urls http://localhost:5080`, `GET /api/auth/csrf`, prijava kao `student@example.com` na `POST /api/auth/login` sa `X-CSRF-TOKEN` i `GET /api/me/assignments` sa dobijenim kolačićem.

## Decisions and dependencies

| Tema | Odluka |
|---|---|
| Tuđi moduli | Ne čitamo tuđe baze, već koristimo ugovore (`IStudentCourseReader`, `IAssignmentRepository`). |
| Polja u odgovoru | `StudentAssignmentView` ne sadrži interna pravila dodele (npr. `AllowStartAfterDeadline`). |
| Odbrana u dubinu | Dodela sa kursa koji nije studentov odbacuje se čak i ako je repozitorijum vrati. |
| ACC-17 (provera aktivnog upisa) | Ne radi nijedan tim. Aktivnost upisa (`Active` + `Student`) proverava adapter za `IStudentCourseReader`. |
| ASN-09 (otkazivanje) | Ne radi nijedan tim. Otkazana dodela = status `Archived`; servis prikazuje samo `Active` dodele. |
| ASN-01, ASN-03, ASN-17 | Ne radi nijedan tim. Dodele dolaze iz test podataka; istek računa `Assignment.GetAvailability` (tim 15). |
| Istekle dodele | Ostaju u listi sa statusom isteka (ASN-10), uz poštovanje individualnog roka (ASN-06): student sa produženjem vidi svoj rok i dodelu kao dostupnu. |
| ASN-20 (bez duplikata) | Ne radi nijedan tim; ista dodela se prikazuje samo jednom. |
| ASN-05 (grupe) | Radi tim 13. Koristimo njihov `VisibleAssignmentsService` (pozivamo ga jednom po zahtevu); bez njega se grupne dodele ne prikazuju (fail closed). |
| ID kursa | Kod tima 15 `string`, kod članstava `Guid`; usaglašavanje sa timovima 21 i 15. |
| ASN-06 (individualni rok) | Rok dolazi iz `IDeadlineExtensionStore` tima 15, samo za studenta iz sesije. Prikazuje se kasniji od opšteg i individualnog roka. |
| Izuzeci iz tuđih modula | U našem kodu nema `throw` ni `try/catch`. `AssignmentStorageUnavailableException` tima 15/13 se javlja samo van Developmenta, gde se umesto našeg servisa koristi `UnavailableMyAssignmentsService` (503). |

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
| Student vidi arhiviranu ili otkazanu dodelu | samo `Active` dodele | `ArchivedAssignment_IsNotShown` |
| Ista dodela prikazana više puta | uklanjanje duplikata po ID-ju | `DuplicateAssignment_IsShownOnlyOnce` |
| Student koristi tuđe produženje roka | rok se traži za studenta iz sesije | `OtherStudentsExtension_DoesNotApply` |
| Student vidi dodelu tuđe grupe | servis tima 13 sakriva dodelu i beleži je | `Groups_StudentSeesOwnGroup_NotOtherGroup` |
| Provera grupa nije dostupna | grupne dodele se ne prikazuju (fail closed) | `Groups_WithoutVisibilityCheck_GroupAssignmentsAreHidden` |
| Kurs koji vrati modul kurseva, a student na njemu nije aktivan student | upis se proverava u centralnim članstvima | `Student_SeesAssignmentsOnlyOfCoursesWhereHeIsActiveStudent`, `MembershipStudentCourseReaderTests` |
| Arhiviran kurs | dodele arhiviranog kursa se ne prikazuju | `ArchivedCourse_IsNotListed` |
| Modul kurseva nije dostupan | prazna lista, bez izmišljenih podataka | `CourseModuleFailure_GivesEmptyList` |

## Evidence of work

- Pull requests: #114 (servis), #132 i #137 (endpoint i podaci), #454 (result pattern, `correlationId`), #458 (prava sesija), #460 (trag odbijenih zahteva).
- Run instructions: `dotnet test backend/Platform.AssignmentOverview.Tests` i `dotnet test backend/Platform.MyAssignments.Tests`
- Lista nad modulom kurseva i članstvima: uz pokrenutu bazu i razvojne kurseve tima 21, API se pokreće sa `MyAssignments__UseCourseMembership=true` (npr. u Git Bash-u `MyAssignments__UseCourseMembership=true dotnet run --project backend/Platform.Api --launch-profile Platform.Api`). Upisi dolaze iz centralnih članstava; razvojni student je upisan na oba razvojna kursa pri pokretanju.
- Tests and results (04.12.2026, Release): `Platform.AssignmentOverview.Tests` 17/17 i `Platform.MyAssignments.Tests` 29/29 (sa PR #460; testovi sa pravom bazom traže Docker). Endpoint je ručno proveren na pokrenutom API-ju: bez prijave 401, kao `student@example.com` 200 sa četiri dodele (jedna zaključana), posle odjave 401.
- Next steps: dogovor sa ASN-10 (Strahinja) o arhiviranim dodelama u listi; implementacija i registracija `IDeadlineExtensionStore` (tim 15); trajno skladište upisa za modul kurseva u testnom okruženju (danas samo uz PostgreSQL i `MyAssignments:UseCourseMembership=true`); trajno skladište dodela (tim 15); usklađivanje razvojnih podataka sa proverom upisa i grupa tima 13.