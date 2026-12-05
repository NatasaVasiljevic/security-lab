# ASN-02 / ASN-07 — tehnički pregled za KT2

Stanje 05.12.2026: grana `feature/ASN-02-ASN-07` posle PR-ova #560, #564, #570 i #571, uz PR-ove #583–#586 (API nastavnika, test celog toka, lista nad modulom kurseva, naziv vežbe). Raniji opis za KT1 (revizija `b7be493`) ostaje u Git istoriji ovog dokumenta.

## 1. Pregled

**ASN-02** (pregled dostupnih zadataka): prijavljeni student na stranici „Moji zadaci“ vidi samo aktivne dodele kurseva na koje je upisan, sa rokom, statusom dostupnosti i dugmetom za početak pokušaja. Student se uzima iz sesije; filtriranje, rok i status računa server.

**ASN-07** (uslovljavanje prethodnim zadacima): nastavnik kursa određuje da se vežba X otključava tek kad student uradi Y. Server tu vezu sprovodi na dva mesta:
- u listi: dodela je `locked`, a navedene su dodele koje fale
- pri pokretanju pokušaja: direktan API poziv bez ispunjenog uslova se odbija i pokušaj se ne pravi

Obe komponente pripadaju [modularnom monolitu Security Lab](../ARCHITECTURE.md). Sa drugim modulima komuniciraju preko ugovora: identitet (IDN-02), Access (ACC-05), kursevi (ACC-01, tim 21), članstva (ACC-02), dodele, rokovi i pokušaji (tim 15), vidljivost i grupe (ASN-05, tim 13).

## 2. Trenutna implementacija

### ASN-02 — lista dodela

| Deo | Stanje |
|---|---|
| API | [`MyAssignmentsEndpoints`](../../backend/Platform.Api/Endpoints/MyAssignmentsEndpoints.cs): `GET /api/me/assignments`, bez ID-ja studenta u zahtevu. Ruta traži `RequireAccess("assignment.list.visible")`; Access uzima subjekat iz sesije i bez nje odgovara `401` (log i audit `access.denied`). Servisi vraćaju `OverviewResult` (result pattern), a endpoint ishod mapira na `200`, `401` ili `503 service_unavailable` bez podataka; detalj ide samo u log sa istim `correlationId` kao `X-Correlation-ID`. Odgovor ima `Cache-Control: no-store`. |
| Odgovor | `assignmentId`, `courseId`, `publishedLabRevisionId`, `availableFromUtc`, `dueAtUtc`, `maxAttempts`, `isLocked`, `missingAssignmentIds`, `availability` (stabilne vrednosti `available`, `notYetAvailable`, `deadlinePassed`, `locked`, `archived`, `unavailable`), `courseName` i `labTitle` (samo za prikaz, `null` kad nisu dostupni). |
| Filtriranje | [`MyAssignmentsService`](../../backend/Platform.AssignmentOverview/Application/MyAssignmentsService.cs): samo kursevi na kojima je student aktivan student, samo `Active` dodele, bez duplikata, individualni rok (ASN-06, `IDeadlineExtensionStore`), grupe preko servisa vidljivosti tima 13 (ASN-05; bez njega se grupne dodele ne prikazuju). Dodela tuđeg kursa se odbacuje i kad je repozitorijum vrati. Detalji: [ASN-02 filtriranje](ASN-02-filtering.md). |
| Kursevi studenta | Podrazumevano razvojni upisi (`DevelopmentStudentCourseReader`). Uz `MyAssignments:UseCourseMembership=true` lista čita kurseve iz modula tima 21 i upis iz centralnih članstava (`MembershipStudentCourseReader`). Modul kurseva traži PostgreSQL, pa testovi i CI podrazumevano koriste razvojne upise. |
| Frontend | [`MyAssignmentsPage`](../../frontend/src/pages/MyAssignmentsPage.tsx), ruta `/my-assignments` iza `ProtectedRoute`. Klijent proverava oblik odgovora i zadržava samo poznata polja. Prikazuje naziv kursa, naziv laboratorije, rok u lokalnoj zoni, status, „Prvo uradite: …“ (samo dodele koje student vidi) i dugme „Započni pokušaj“ samo za `available`. Dugme je samo prečica; odluku donosi server. Detalji: [ASN-02 frontend](ASN-02-frontend.md). |

### ASN-07 — preduslovi

| Deo | Stanje |
|---|---|
| Model i pravilo „urađeno“ | [`AssignmentPrerequisite`](../../backend/Platform.AssignmentPrerequisites/Domain/AssignmentPrerequisite.cs) i [`CompletionPolicy`](../../backend/Platform.AssignmentPrerequisites/Domain/CompletionPolicy.cs). Urađeno znači: pokušaj istog studenta za tu dodelu, završen, ocenjen, sa ishodom `Passed` (ili `Partial` kad veza to dozvoljava). Jedan uspeh je dovoljan; kasniji neuspeh ga ne poništava. Detalji: [model preduslova](ASN-07-prerequisite-model.md). |
| Katalog i skladišta | [`AssignmentPrerequisiteCatalog`](../../backend/Platform.AssignmentPrerequisites/Application/AssignmentPrerequisiteCatalog.cs) proverava unos, isti kurs, duplikat i ciklus. Skladišta: memorija ili PostgreSQL (`AssignmentPrerequisites__UseDatabase=true`; tada se pri pokretanju u Developmentu primenjuje migracija i upisuju razvojni preduslovi). Provera ciklusa i upis su jedna transakcija pod zaključavanjem kursa. |
| API nastavnika | `GET`, `POST` i `DELETE` na `/api/courses/{courseId}/assignment-prerequisites`. Access radnja `assignment.prerequisite.manage` pušta samo aktivnog nastavnika kursa iz rute (centralna članstva); autor veze je iz sesije. Detalji: [API nastavnika](ASN-07-teacher-prerequisites-api.md). |
| Prikaz „zaključano“ | `AssignmentLockService` računa `isLocked` i `missingAssignmentIds` za dodele iz studentove liste; navode se samo dodele koje student vidi. Detalji: [prikaz zaključano](ASN-07-locked-view.md). |
| Provera pri startu | `POST /api/assignments/{id}/attempts` (kontroler tima 15) ide kroz `GuardedStartAttemptService`: dodela i vidljivost (tim 13), pravo pokretanja, pa preduslovi (`AssignmentPrerequisiteGate`), i tek onda `StartAttemptService` tima 15. Neispunjen preduslov daje `409 prerequisite_not_met` bez spiska preduslova, audit `access.denied` i nijedan pokušaj. Nepostojeća, skrivena i nedozvoljena dodela daju isti `403 access_denied`. Detalji: [provera pri startu](ASN-07-start-check.md). |
| Ishodi pokušaja | `IAttemptOutcomeReader` je ugovor prema ATT/EVAL, koji ne postoje. U Developmentu ga zamenjuje `DevelopmentAttemptOutcomeReader` (fiksni razvojni ishodi). Lista i start čitaju isti izvor. |

### Development i ostala okruženja

| | Development | Ostala okruženja |
|---|---|---|
| Lista dodela | razvojne dodele i upisi (ili kursevi i članstva uz `UseCourseMembership`) | `UnavailableMyAssignmentsService` → `503` |
| Zaključanost i start | razvojni ishodi, preduslovi u memoriji ili PostgreSQL-u | `UnavailableAssignmentLockService`, `UnavailablePrerequisiteGate` → `503` |
| API nastavnika | isto skladište kao lista i start | `UnavailablePrerequisiteManagement` → `503` |
| Individualni rok | `DevelopmentDeadlineExtensionStore` (#570) | `UnavailableDeadlineExtensionStore` |
| Nazivi | razvojni nazivi kurseva i laboratorija | naziv kursa od tima 21, naziv laboratorije `null` |

Van Developmenta nijedan odgovor ne sadrži izmišljene podatke: dok drugi timovi nemaju trajne dodele, pokušaje i ishode, API odgovara kontrolisanim `503`.

## 3. Dijagram arhitekture

Pune strelice postoje u kodu. Isprekidane označavaju zamenu za modul koji ne postoji (ATT/EVAL) ili vezu uključenu samo podešavanjem. Kutije sa duplim ivicama su ugovori na granici modula.

```mermaid
%%{init: {"flowchart": {"nodeSpacing": 25, "rankSpacing": 40}}}%%
flowchart TB
  UI["React: Moji zadaci<br/>MyAssignmentsPage"]
  TUI["Nastavnik<br/>HTTP klijent"]

  subgraph API["Platform.Api"]
    ACC["Access ACC-05<br/>assignment.list.visible<br/>assignment.prerequisite.manage<br/>assignment.attempt.start"]
    LIST["GET /api/me/assignments"]
    TEACH["/api/courses/{id}/assignment-prerequisites"]
    START["POST /api/assignments/{id}/attempts<br/>(kontroler tima 15)"]
  end

  subgraph OVERVIEW["Platform.AssignmentOverview (ASN-02, ASN-07)"]
    SVC["MyAssignmentsService"]
    LOCK["AssignmentLockService"]
    GUARD["GuardedStartAttemptService"]
    GATE["AssignmentPrerequisiteGate"]
  end

  subgraph PRE["Platform.AssignmentPrerequisites (ASN-07)"]
    CAT["AssignmentPrerequisiteCatalog"]
    POL["CompletionPolicy"]
    STORE[["IAssignmentPrerequisiteStore"]]
    READER[["IAttemptOutcomeReader"]]
  end

  ID["Identity: sesija<br/>IIdentityContext"]
  MEMB[["IMembershipReader<br/>centralna članstva ACC-02"]]
  COURSES["Kursevi tim 21<br/>ICourseService"]
  REPO[["IAssignmentRepository<br/>tim 13 i 15"]]
  VIS["VisibleAssignmentsService<br/>AssignmentLookupService (tim 13)"]
  DL[["IDeadlineExtensionStore<br/>tim 15"]]
  T15["StartAttemptService<br/>IAttemptStore (tim 15)"]
  DB[("PostgreSQL<br/>assignment_prerequisites")]
  OUT["ATT/EVAL<br/>ne postoji"]
  DEVOUT["DevelopmentAttemptOutcomeReader"]

  UI -->|GET + kolačić| LIST
  UI -->|POST start| START
  TUI -->|GET / POST / DELETE| TEACH
  LIST --> ACC
  TEACH --> ACC
  START --> ACC
  ACC --> ID
  ACC -->|nastavnik kursa| MEMB

  LIST --> SVC
  LIST --> LOCK
  SVC -. UseCourseMembership .-> COURSES
  SVC -->|upis| MEMB
  SVC --> VIS
  SVC --> REPO
  SVC --> DL
  LOCK --> STORE
  LOCK --> READER
  LOCK --> POL

  TEACH --> CAT
  CAT --> REPO
  CAT --> STORE

  START --> GUARD
  GUARD --> VIS
  GUARD --> GATE
  GATE --> STORE
  GATE --> READER
  GATE --> POL
  GUARD -->|samo otključano| T15

  STORE -->|EF Core, uz UseDatabase| DB
  READER -. Development .-> DEVOUT
  READER -. planirano .-> OUT
```

Lista, start i API nastavnika koriste isto skladište preduslova i isti izvor ishoda, pa ista veza daje isti ishod na sva tri mesta: veza dodata kroz API nastavnika odmah zaključava dodelu u listi i odbija start. To dokazuje [test celog toka](ASN-07-full-flow.md).

## 4. Dijagram toka podataka (DFD)

Tri granice poverenja: browser (nepouzdan), server i baza. Sve odluke o pristupu, upisu, roku i preduslovima donose se na serveru. Klijent šalje samo kolačić sesije, CSRF token i, kod izmena, ID-jeve iz rute i tela.

```mermaid
%%{init: {"flowchart": {"nodeSpacing": 25, "rankSpacing": 45}}}%%
flowchart LR
  subgraph CLIENT["Granica 1: browser (nepouzdan)"]
    STUDENT["Student"]
    TEACHER["Nastavnik"]
  end

  subgraph SERVER["Granica 2: server"]
    P0["P0 Sesija + Access<br/>subjekat iz sesije, CSRF,<br/>log i audit odbijanja"]
    P1["P1 Lista dodela<br/>kursevi, filteri, rok, grupe"]
    P2["P2 Zaključanost<br/>samo vidljivi ID-jevi"]
    P3["P3 API nastavnika<br/>isti kurs, bez samoreference,<br/>bez ciklusa i duplikata"]
    P4["P4 Start pokušaja<br/>vidljivost, pravo, preduslovi,<br/>pa StartAttemptService"]
    D2[("D2 Dodele<br/>razvojne, u memoriji")]
    D3[("D3 Ishodi pokušaja<br/>razvojni, u memoriji")]
    D4[("D4 Pokušaji<br/>razvojni, u memoriji")]
    D6[("D6 Članstva<br/>centralni izvor ACC-02")]
  end

  subgraph DATABASE["Granica 3: PostgreSQL"]
    D1[("D1 identity.sessions")]
    D5[("D5 assignment_prerequisites<br/>ili memorija")]
    D7[("D7 audit")]
  end

  STUDENT -->|GET /api/me/assignments + kolačić| P0
  STUDENT -->|POST start + kolačić + CSRF + Idempotency-Key| P0
  TEACHER -->|GET/POST/DELETE preduslovi + kolačić + CSRF| P0
  P0 <-->|hash tokena / sesija ili odbijanje| D1
  P0 <-->|nastavnik kursa?| D6
  P0 -->|odbijanje, correlationId, bez tokena| D7
  P0 -->|401 / 403| CLIENT

  P0 -->|ID studenta iz sesije| P1
  P1 <-->|kursevi i upis| D6
  P1 <-->|dodele kurseva| D2
  P1 -->|dodele iz liste| P2
  P2 <-->|veze| D5
  P2 <-->|ishodi studenta| D3
  P2 -->|JSON lista ili 503| STUDENT

  P0 -->|nastavnik iz sesije, ID kursa iz rute| P3
  P3 <-->|obe dodele na kursu?| D2
  P3 <-->|upis ili brisanje veze| D5
  P3 -->|201 / 204 / 400 / 404 / 409| TEACHER

  P0 -->|student iz sesije, ID dodele| P4
  P4 <-->|dodela, vidljivost| D2
  P4 <-->|veze| D5
  P4 <-->|ishodi studenta| D3
  P4 -->|samo ako je otključano| D4
  P4 -->|odbijen start| D7
  P4 -->|201 / 403 / 409 / 503| STUDENT
```

| Tok | Šta prelazi granicu | Kontrola |
|---|---|---|
| Student → P0 | kolačić sesije; za start i CSRF token i `Idempotency-Key` | sesija se proverava na serveru (`MfaPending` ne prolazi); `?studentId=` ili ID u telu se ignoriše |
| Nastavnik → P0 → P3 | kolačić, CSRF, ID kursa iz rute, dve dodele i zahtev u telu | Access proverava da je pozivalac aktivan nastavnik tog kursa; autor veze je iz sesije |
| P1/P2 → Student | samo polja liste i ID-jevi preduslova iz studentove liste | poseban DTO; skriveni preduslovi se ne navode |
| P4 → Student | kod ishoda (`code`) i, za uspeh, ID pokušaja | `409 prerequisite_not_met` ne navodi preduslove; nepostojeća, skrivena i nedozvoljena dodela daju isti `403` |
| P0, P4 → D7 | radnja, ishod, razlog, `correlationId` | bez tokena sesije i bez studentskih odgovora |

Otkaz zavisnosti (baza preduslova, izvor ishoda, nepovezan servis van Developmenta) nikad ne otključava dodelu: lista i start vraćaju `503` bez podataka, a pokušaj se ne pravi.

## 5. Perzistencija

ASN-02 dodele i upisi su u Developmentu privremeni podaci u memoriji ([`DevelopmentAssignmentData`](../../backend/Platform.AssignmentOverview/Infrastructure/DevelopmentAssignmentData.cs), [`DevelopmentLockData`](../../backend/Platform.AssignmentOverview/Infrastructure/DevelopmentLockData.cs)), poravnati sa razvojnim nalozima i kursevima tima 21. Razvojni student (`student@example.com`) je pri pokretanju upisan i u centralna članstva, a razvojni nastavnik (`teacher@example.com`) je nastavnik na oba njegova kursa.

ASN-07 veze su u tabeli `assignment_prerequisites.prerequisites` (migracija [`20261108162435_InitialAssignmentPrerequisites`](../../backend/Platform.AssignmentPrerequisites/Infrastructure/Persistence/Migrations/20261108162435_InitialAssignmentPrerequisites.cs)) kada je `AssignmentPrerequisites__UseDatabase=true`, inače u memoriji.

| Ograničenje | Značenje |
|---|---|
| PK `(assignment_id, required_assignment_id)` | jedna veza X → Y postoji samo jednom |
| CHECK ograničenja | zabranjena samoreferenca; `completion_requirement` je 1 ili 2; format `course_id` je ograničen |
| Kolone i indeksi | kurs, autor i vreme veze; indeksi po `course_id` i `required_assignment_id`; bez odgovora i bodova studenta |
| Integritet prema dodelama | nema stranog ključa, jer dodele nemaju tabelu; postojanje i isti kurs proverava katalog |

## 6. Verifikacija i testovi

Rezultati lokalno, 05.12.2026, na spoju grane sa PR-ovima #583–#586 (Debug, Docker pokrenut):

| Projekat | Šta proverava | Rezultat |
|---|---|---|
| [`Platform.MyAssignments.Tests`](../../backend/Platform.MyAssignments.Tests/) | HTTP lista: sesija, 401/MFA, IDOR, polja odgovora, `503` van Developmenta, `correlationId`, prava prijava i odjava (Testcontainers), trag odbijenih u logu i auditu, grupe, PostgreSQL skladište preduslova, API nastavnika, test celog toka, lista nad modulom kurseva, naziv laboratorije | 81/81 |
| [`Platform.AssignmentOverview.Tests`](../../backend/Platform.AssignmentOverview.Tests/) | filteri liste, rokovi i granični trenuci, grupe, zaključanost, gate i start sa preduslovima, bezbednosni testovi P1, P2 i P4 | 83/83 |
| [`Platform.AssignmentPrerequisites.Tests`](../../backend/Platform.AssignmentPrerequisites.Tests/) | model, graf, katalog, `CompletionPolicy`, EF model, migracija na čistoj bazi, PostgreSQL skladište (istovremeni upisi, nedostupna baza) | 99/99 |
| `Platform.Tests` (filter `Assignments`) | start pokušaja kroz HTTP sa preduslovima (`AssignmentStartPrerequisiteHttpTests`), komande tima 15 | 278/278 |
| `Platform.Access.Tests` | katalog radnji i pokrivenost svake rute tačno jednim Access zahtevom | 861 prošlo, 2 preskočena |
| Frontend (Vitest) | stranica „Moji zadaci“, provera oblika odgovora, prikaz statusa i naziva, start, tekst bez HTML-a | 891/891, `tsc` bez grešaka |

PostgreSQL testovi sami podižu bazu kroz Testcontainers, pa se izvršavaju i u CI-ju. Pokretanje iz korena repozitorijuma:

```powershell
dotnet test backend/Platform.MyAssignments.Tests
dotnet test backend/Platform.AssignmentOverview.Tests
dotnet test backend/Platform.AssignmentPrerequisites.Tests
dotnet test backend/Platform.Tests --filter "FullyQualifiedName~Assignments"
cd frontend; npm test
```

### 6.1 Pretnja — kontrola — test

| Pretnja | Kontrola | Test |
|---|---|---|
| Student traži tuđu listu (IDOR) | student samo iz sesije | `ClientCannotChooseTheStudent_SessionAlwaysWins` |
| Neprijavljen, opozvan ili MFA-pending korisnik | Access `401` pre servisa | `NoSessionCookie_Returns401_AndServiceIsNotCalled`, `Login_List_Logout_RevokedSessionIsRejected` |
| Student vidi dodelu tuđeg kursa, tuđe grupe ili arhiviranu | serverski filteri, tim 13 za grupe | `EnrolledStudent_GetsOnlyAssignmentsOfOwnCourses`, `GroupAssignment_OfOtherGroup_IsAbsentFromHttpResponse`, `ArchivedAssignment_IsNotShown` |
| Student zaobiđe zaključanost direktnim POST-om | provera preduslova pri startu na serveru | `LockedAssignment_Returns409PrerequisiteNotMet_AndCreatesNoAttempt`, `TeacherSetsPrerequisite_StudentIsLocked_CompletesRequired_AndAssignmentUnlocks` |
| Tuđi uspešan pokušaj otključa dodelu | ishod mora biti istog studenta | `OtherStudentPassedRequired_AssignmentStaysLocked` |
| Neocenjen ili neuspešan pokušaj otključa dodelu | samo završen, ocenjen i uspešan | `RequiredNotPassed_AssignmentStaysLocked_AndStartIsRejected` |
| Odgovor otkrije skrivene preduslove ili postojanje dodele | samo vidljivi ID-jevi; isti `403` za nepostojeću i skrivenu | `RealPrerequisiteStore_LockedAssignmentIsLocked_AndHiddenPrerequisiteIsNotListed`, `ForeignCourseAndUnknownAssignment_GetSame403` |
| Student ili tuđi nastavnik menja preduslove | Access: samo aktivni nastavnik kursa | `Student_IsDenied_AndNothingIsStored`, `TeacherOfAnotherCourse_IsDenied_AndNothingIsStored` |
| Preduslov sa drugog kursa, samoreferenca ili ciklus | katalog i skladište | `PrerequisiteFromAnotherCourse_IsRejected`, `AssignmentCannotDependOnItself`, `Cycle_IsRejected` |
| Izmena bez CSRF tokena | globalna CSRF provera | `Add_WithoutCsrfToken_IsRejected_AndNothingIsStored` |
| Otkaz zavisnosti otključa dodelu | fail-closed `503`, bez podataka | `PrerequisiteDatabaseUnreachable_Returns503_WithoutDataOrErrorDetails`, `OutcomeReaderThrows_Returns503_WithoutDataOrErrorDetails` |
| Van Developmenta izmišljeni podaci | `Unavailable*` servisi, `503` | `OutsideDevelopment_FailsClosed_InsteadOfReturningInventedData`, `OutsideDevelopment_Teacher_Gets503WithoutData` |
| Odbijen zahtev bez traga ili token u logu | log i audit `access.denied` sa `correlationId` | `DeniedRequest_LeavesAuditRecordWithSameCorrelationId_WithoutToken`, `LockedAssignment_IsAuditedAsDenied` |
| Serverski tekst izvršen kao HTML | React prikazuje tekst | `renders lab titles as plain text, never as HTML (SEC-05)` |

Detaljniji bezbednosni pregled ASN-07: [ASN-07-final-security-audit.md](ASN-07-final-security-audit.md).

## 7. Ograničenja

- **Podaci drugih timova:** dodele (tim 13/15), pokušaji (tim 15) i ishodi (ATT/EVAL) postoje samo kao razvojni podaci u memoriji. Zato van Developmenta lista, start i API nastavnika vraćaju `503`.
- **Kursevi tima 21:** lista nad modulom kurseva i članstvima je uključena samo podešavanjem i proverena testovima sa zamenjenim modulom kurseva, ne ručno nad pravom bazom.
- **Audit:** odbijanja (lista, start, API nastavnika) idu u centralni audit; uspešna promena preduslova ide samo u log.
- **Pravilo O7:** neurađen preduslov koji je kasnije arhiviran drži zavisnu dodelu zaključanom dok nastavnik ne ukloni vezu; upozorenje nastavniku (ASN-13) nije urađeno.
- **Frontend za nastavnika:** ne postoji; nastavnik koristi API.
- **Naziv laboratorije:** postoji samo za razvojne revizije; van Developmenta je `null`.

## 8. Demonstracija

1. Pokrenuti API i frontend (README), prijaviti se kao `student@example.com` i otvoriti „Moji zadaci“: dodele dva kursa, bez trećeg kursa; „SQL injection: napredno“ je zaključano, sa „Prvo uradite: SQL injection: osnove“.
2. Direktan `POST /api/assignments/{id}/attempts` za zaključanu dodelu: `409 prerequisite_not_met`, bez pokušaja.
3. Kao `teacher@example.com`, `POST /api/courses/{courseId}/assignment-prerequisites`: nova veza odmah zaključava dodelu u studentovoj listi. Isti zahtev kao student daje `403`.
4. Ceo tok automatski: `dotnet test backend/Platform.MyAssignments.Tests --filter "FullyQualifiedName~PrerequisiteFullFlowTests"`.
