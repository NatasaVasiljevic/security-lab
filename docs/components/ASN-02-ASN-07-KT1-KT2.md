# ASN-02 / ASN-07 — tehnički pregled za KT1 i KT2

Stanje provereno 05. i 06.12.2026. na grani `feature/ASN-02-ASN-07`, revizija `6833f18d` (posle PR-ova #560, #564, #571, #583 — API nastavnika za preduslove — i #584 — test celog toka). PR-ovi #585 (lista nad modulom kurseva i članstvima) i #586 (naziv vežbe u listi) su još otvoreni ka istoj grani; delovi koji postoje samo u njima su označeni brojem PR-a. Opis za KT1 (revizija `b7be493`) i međustanja od 04. i 05.12.2026. ostaju u Git istoriji ovog dokumenta.

## 1. Pregled

ASN-02 omogućava prijavljenom studentu pregled dodeljenih zadataka. Radi tok React stranica → API → serversko filtriranje po aktivnim upisima, statusu, roku i grupama, uz razvojne podatke u memoriji. ASN-07 modeluje uslov „zadatak X zahteva prethodno urađen Y“ i definiše šta se smatra urađenim zadatkom. Uslov se sprovodi na serveru na dva mesta: u listi (dodela je zaključana) i pri pokretanju pokušaja (direktan API poziv bez ispunjenog uslova se odbija). Nastavnik kursa uslov postavlja kroz API.

Obe komponente pripadaju [modularnom monolitu Security Lab](../ARCHITECTURE.md) i koriste ugovore za identitet, članstva, kurseve, dodele, rokove i rezultate pokušaja. Prema [KT2 smernicama](../CHECKPOINT_2.md), integracije sa modulima drugih timova koje još nemaju pravu implementaciju su označene kao razvojne zamene.

## 2. Trenutna implementacija

### ASN-02 — pregled dodela

| Deo | Implementirano stanje |
|---|---|
| Servis | [`MyAssignmentsService`](../../backend/Platform.AssignmentOverview/Application/MyAssignmentsService.cs) implementira `IMyAssignmentsService`. Preko `IStudentCourseReader` dobija aktivne kurseve, a preko `IAssignmentRepository` dodele. Prikazuje samo `Active` dodele, bez duplikata, sa individualnim rokom (`IDeadlineExtensionStore`, ASN-06) i bez dodela tuđih grupa (servis vidljivosti tima 13, ASN-05; bez njega se grupne dodele ne prikazuju). Ponovo odbacuje dodele tuđih kurseva čak i ako ih repozitorijum vrati. |
| API | [`MyAssignmentsEndpoints`](../../backend/Platform.Api/Endpoints/MyAssignmentsEndpoints.cs): `GET /api/me/assignments`, bez ulaznog ID-ja studenta. Ruta traži `RequireAccess("assignment.list.visible")`, a `IIdentityContext.Current` daje identitet iz proverene sesije. Neautentifikovan zahtev dobija `401`. Servisi vraćaju `OverviewResult` (result pattern, bez izuzetaka), a endpoint ishod mapira na `200`, `401` ili `503`. Neočekivan izuzetak servisa/čitača daje isti kontrolisani `503 service_unavailable` bez detalja; detalj ide samo u log sa istim `correlationId`. |
| Odgovor | `assignments` i `correlationId`; stavka sadrži `assignmentId`, `courseId`, `publishedLabRevisionId`, `availableFromUtc`, `dueAtUtc`, `maxAttempts`, `isLocked`, `missingAssignmentIds` (ASN-07), `availability` (ASN-10, stabilne vrednosti `available`, `notYetAvailable`, `deadlinePassed`, `locked`, `archived`, `unavailable`), `courseName` i `labTitle` (samo za prikaz, `null` kad nisu dostupni). Endpoint postavlja `Cache-Control: no-store`. `correlationId` u telu je isti kao `X-Correlation-ID` header. |
| Frontend | [`MyAssignmentsPage`](../../frontend/src/pages/MyAssignmentsPage.tsx), ruta `/my-assignments` iza `ProtectedRoute`, i [`getMyAssignments`](../../frontend/src/api/myAssignments.ts). Klijent proverava oblik odgovora, zadržava dozvoljena polja i prikazuje tabelu (naziv kursa, naziv laboratorije, rok u lokalnoj zoni, status), prazno stanje ili grešku. Kod zaključane dodele piše „Prvo uradite: …“ samo za dodele iz iste liste. Dugme „Započni pokušaj“ postoji samo za `available` i samo je prečica; odluku donosi server. |
| Registracija i podaci | [`AddMyAssignments`](../../backend/Platform.Api/Modules/MyAssignments/MyAssignmentsModule.cs) u Development režimu koristi `DevelopmentStudentCourseReader` i `DevelopmentAssignmentRepository`; uz `MyAssignments:UseCourseMembership=true` kursevi dolaze iz modula tima 21, a upis iz centralnih članstava (`MembershipStudentCourseReader`). Izvan Developmenta registruje `UnavailableMyAssignmentsService` i `UnavailableAssignmentLockService`, koji bez izuzetka vraćaju ishod „nedostupno“; endpoint tada vraća `503 service_unavailable` bez podataka. |

[`SessionCheckMiddleware`](../../backend/Platform.Api/Middleware/SessionCheckMiddleware.cs) proverava kolačić preko `ISessionManager`, a [`SessionIdentityContext`](../../backend/Platform.Identity/Services/Sessions/SessionIdentityContext.cs) čita potvrđeni identitet iz serverskog konteksta. `MfaPending` ne prolazi proveru endpointa. Parametar poput `?studentId=...` ne menja korisnika čije se dodele čitaju.

Ruta koristi `RequireAccess("assignment.list.visible")`, istu ACC-05 radnju kao lista `GET /api/assignments` (ASN-05). Radnja ima opseg `Authenticated` bez resursa: centralni Access middleware uzima subjekat iz sesije (`AssignmentSubjectProvider`) i bez aktivne sesije odbija zahtev sa `401` pre endpointa, uz log i audit zapis `access.denied` sa istim `correlationId`. Pristup podacima ograničava filtriranje po kursevima na serveru. Frontend ne donosi odluke o pristupu.

Modul kurseva tima 21 traži PostgreSQL, pa je `MyAssignments:UseCourseMembership` podrazumevano isključen: testovi i CI bez baze bi inače dobili praznu listu. Uključen, čitač vraća samo nearhivirane kurseve na kojima je student aktivan student, a pri grešci modula kurseva praznu listu.

### ASN-07 — preduslovi i pravilo „urađeno“

| Deo | Implementirano stanje |
|---|---|
| Model | [`AssignmentPrerequisite`](../../backend/Platform.AssignmentPrerequisites/Domain/AssignmentPrerequisite.cs) čuva kurs, zadatke X i Y, zahtev za završetak, autora veze i UTC vreme. Pravi se samo kroz `Create`, koji odbija nevalidne identifikatore, samoreferencu i nepoznat zahtev bez izuzetka. |
| Katalog | [`AssignmentPrerequisiteCatalog`](../../backend/Platform.AssignmentPrerequisites/Application/AssignmentPrerequisiteCatalog.cs) nudi dodavanje, čitanje i uklanjanje. Pri dodavanju proverava postojanje oba zadatka i isti kurs preko `IAssignmentRepository`, a duplikat i ciklus proverava skladište u istom koraku kao upis. |
| Odluka | [`CompletionPolicy`](../../backend/Platform.AssignmentPrerequisites/Domain/CompletionPolicy.cs) nudi `CountsAsDone`, `IsSatisfied` i `FindMissing`. Računa samo pokušaj odgovarajućeg studenta i zadatka, sa `AttemptState.Completed`, `EvaluationStatus.Completed` i ishodom `Passed`, odnosno `Partial` kada veza dozvoljava `PassedOrPartial`. |
| Skladišta | `InMemoryAssignmentPrerequisiteStore` i `PostgresAssignmentPrerequisiteStore`. Uz `AssignmentPrerequisites__UseDatabase=true` API u Developmentu registruje PostgreSQL skladište, primenjuje migraciju i upisuje razvojne preduslove pri pokretanju (#564); inače koristi memoriju. |
| API nastavnika | [`AssignmentPrerequisiteEndpoints`](../../backend/Platform.Api/Endpoints/AssignmentPrerequisiteEndpoints.cs): `GET`, `POST` i `DELETE` na `/api/courses/{courseId}/assignment-prerequisites`. Radnja `assignment.prerequisite.manage` (opseg `Course`, resurs `course` iz rute) pušta samo aktivnog nastavnika tog kursa; uloga se čita iz centralnih članstava. Autor veze je iz sesije. Detalji: [API nastavnika](ASN-07-teacher-prerequisites-api.md). |
| Prikaz „zaključano“ | `AssignmentLockService` računa `isLocked` i `missingAssignmentIds` za dodele iz studentove liste; navode se samo dodele koje student vidi. |
| Pokretanje pokušaja | `POST /api/assignments/{id}/attempts` (kontroler tima 15) ide kroz [`GuardedStartAttemptService`](../../backend/Platform.AssignmentOverview/Prerequisites/GuardedStartAttemptService.cs) (#571): dodela, pravo pokretanja, vidljivost (tim 13), preduslovi, pa tek onda `StartAttemptService` tima 15. |
| Spoljni podaci | [`IAttemptOutcomeReader`](../../backend/Platform.AssignmentPrerequisites/Contracts/IAttemptOutcomeReader.cs) i `AttemptOutcomeSnapshot` definišu ugovor za ATT/EVAL. Stvarna implementacija ne postoji; u Developmentu ishode daje `DevelopmentAttemptOutcomeReader`, a van njega lista, start i API nastavnika vraćaju `503`. |

Za ispunjen preduslov dovoljan je jedan odgovarajući uspešan pokušaj; kasniji neuspešan pokušaj ne poništava prethodni uspeh. Pokušaji drugih studenata ili zadataka ne računaju se. To je provereno na domenskim ulazima, a kroz javni HTTP tok u [testu celog toka](ASN-07-full-flow.md) (T-28, #584; izvor ishoda je testna zamena `InMemoryAttemptOutcomeReader`, jer ATT/EVAL ne postoji).

Lista, pokretanje i API nastavnika koriste isto skladište preduslova i isti izvor ishoda. Veza dodata kroz API nastavnika zato odmah zaključava dodelu u studentovoj listi i odbija start. Neispunjen preduslov pri startu daje `409 prerequisite_not_met` bez spiska preduslova, audit `access.denied` i nijedan pokušaj; nepostojeća, skrivena i nedozvoljena dodela daju isti `403 access_denied`. Otkaz zavisnosti se po ruti različito vidi: lista vraća `503` bez detalja, a start i API nastavnika ga još ne mapiraju ispravno (otvoreni nalazi R-1, R-2 i R-3, odeljak 6.1); ni tada se ne pravi pokušaj ni veza.

## 3. Dijagram arhitekture

Legenda: **puna strelica** označava postojeći poziv, ugovor ili adapter; **isprekidana strelica** označava vezu uključenu samo podešavanjem ili razvojnu zamenu za modul koji ne postoji. Memorijske implementacije važe samo u Development režimu.

```mermaid
%%{init: {"htmlLabels": false, "flowchart": {"htmlLabels": false, "nodeSpacing": 25, "rankSpacing": 40, "wrappingWidth": 300}}}%%
flowchart TB
  UI["React / TypeScript<br/>MyAssignmentsPage + API klijent"]
  TEACHER["Nastavnik<br/>HTTP klijent"]
  ACCESS["Access (ACC-05)<br/>assignment.list.visible<br/>assignment.prerequisite.manage<br/>assignment.attempt.start"]
  ID["Identity<br/>IIdentityContext + SessionManager"]
  SESS[("PostgreSQL<br/>identity.sessions")]
  MEMB[["IMembershipReader<br/>centralna članstva (ACC-02)"]]

  subgraph APIS["ASP.NET Core API"]
    LISTAPI["MyAssignmentsEndpoints<br/>GET /api/me/assignments"]
    TEACHAPI["AssignmentPrerequisiteEndpoints<br/>/api/courses/{id}/assignment-prerequisites"]
    STARTAPI["AssignmentAttemptsController (tim 15)<br/>POST /api/assignments/{id}/attempts"]
  end

  subgraph OVERVIEW["ASN-02 / ASN-07: Platform.AssignmentOverview"]
    LIST["MyAssignmentsService"]
    LOCK["AssignmentLockService"]
    GUARD["GuardedStartAttemptService"]
    GATE["AssignmentPrerequisiteGate"]
    DEVREADER[("IStudentCourseReader<br/>razvojni upisi, samo Development")]
  end

  subgraph PRE["ASN-07: Platform.AssignmentPrerequisites"]
    CAT["AssignmentPrerequisiteCatalog"]
    POLICY["CompletionPolicy"]
    STORE["IAssignmentPrerequisiteStore<br/>PostgreSQL adapter / memorija"]
    READER[["IAttemptOutcomeReader"]]
  end

  subgraph ASSIGN["Timovi 13 i 15"]
    REPO[["IAssignmentRepository<br/>razvojne dodele u memoriji"]]
    VIS["VisibleAssignmentsService<br/>AssignmentLookupService"]
    DL[["IDeadlineExtensionStore"]]
    START["StartAttemptService<br/>IStartAttemptAuthorization + IAttemptStore<br/>(pokušaji u memoriji, samo Development)"]
  end

  COURSES["Kursevi tima 21 (ACC-01)<br/>ICourseService"]
  DB[("PostgreSQL<br/>assignment_prerequisites")]
  DEVOUT["DevelopmentAttemptOutcomeReader<br/>samo Development"]
  ATT["ATT/EVAL<br/>ne postoji"]

  UI -->|"HTTP GET"| LISTAPI
  UI -->|"HTTP POST start"| STARTAPI
  TEACHER -->|"GET / POST / DELETE"| TEACHAPI
  LISTAPI --> ACCESS
  TEACHAPI --> ACCESS
  STARTAPI --> ACCESS
  ACCESS --> ID
  ID --> SESS
  ACCESS -->|"nastavnik kursa"| MEMB

  LISTAPI --> LIST
  LISTAPI --> LOCK
  LIST --> DEVREADER
  LIST -. "UseCourseMembership" .-> COURSES
  LIST --> VIS
  LIST --> REPO
  LIST --> DL
  VIS --> MEMB
  LOCK --> STORE
  LOCK --> POLICY
  LOCK --> READER

  TEACHAPI --> CAT
  CAT --> REPO
  CAT --> STORE

  STARTAPI --> GUARD
  GUARD --> VIS
  GUARD --> GATE
  GATE --> STORE
  GATE --> POLICY
  GATE --> READER
  GUARD -->|"vidljivi ID-jevi (P2)"| LIST
  GUARD -->|"samo otključano"| START
  START --> REPO
  START -->|"upis studenta"| MEMB

  STORE -->|"EF Core, uz UseDatabase"| DB
  READER -. "Development" .-> DEVOUT
  READER -. "planirano" .-> ATT
```

ASN-02 i ASN-07 su povezani u [`Program.cs`](../../backend/Platform.Api/Program.cs) kroz `AddMyAssignments`, `AddAssignmentPrerequisiteManagement`, `MapMyAssignmentsEndpoints` i `MapAssignmentPrerequisiteEndpoints`; ruta za pokretanje pripada timu 15 i dobija `GuardedStartAttemptService` iz DI. Zajednički `IAssignmentRepository` je isti za listu, katalog i start, pa katalog odbija dodelu koja ne postoji ili nije na istom kursu.

`StartAttemptService` tima 15 nije menjan: proverava postojanje dodele, autorizaciju, dostupnost i ograničenje pokušaja. Omotač štiti jer je jedina javna ruta za start povezana kroz njega; provera unutar samog `StartAttemptService` bi tu pretpostavku uklonila.

## 4. Dijagram toka podataka (DFD)

Legenda: **puni tokovi** postoje u kodu; **isprekidani tokovi** važe samo uz podešavanje ili sa razvojnom zamenom. Sve što dolazi iz klijenta je nepouzdano: klijent šalje kolačić sesije, za izmene i CSRF token, i ID-jeve iz rute i tela; identitet, pravo i preduslovi se određuju na serveru.

```mermaid
%%{init: {"htmlLabels": false, "flowchart": {"htmlLabels": false, "nodeSpacing": 25, "rankSpacing": 40, "wrappingWidth": 300}}}%%
flowchart LR
  subgraph CLIENT["Nepouzdan klijent"]
    STUDENT["Student"]
    WEB["React: Moji zadaci"]
    TEACHER["Nastavnik"]
  end

  subgraph SERVER["Serverska granica poverenja"]
    ACCESS["P0 Access + Identity<br/>subjekat iz sesije, CSRF<br/>log + audit access.denied"]
    P1["P1 Lista dodela<br/>MyAssignmentsService"]
    P2["P2 Zaključanost<br/>AssignmentLockService"]
    P3["P3 API nastavnika<br/>katalog preduslova"]
    P4["P4 Pokretanje pokušaja<br/>GuardedStartAttemptService<br/>+ StartAttemptService"]
    D1[("D1 Upisi i dodele<br/>in-memory, samo Development")]
    D2[("D2 Članstva<br/>centralni izvor ACC-02")]
    D3[("D3 Ishodi pokušaja<br/>in-memory, samo Development")]
    D4[("D4 Pokušaji<br/>in-memory, samo Development")]
    COURSES["Kursevi tima 21<br/>uz UseCourseMembership"]
  end

  subgraph DATABASE["Granica baze: PostgreSQL"]
    SESS[("D5 identity.sessions")]
    PREDB[("D6 assignment_prerequisites<br/>ili memorija")]
    AUDIT[("D7 audit")]
  end

  STUDENT <-->|"otvaranje / tabela ili greška"| WEB
  WEB <-->|"GET + kolačić /<br/>JSON ili 401 ili 503"| ACCESS
  WEB <-->|"POST start + kolačić + CSRF /<br/>201, 400, 401, 403, 409 ili 503;<br/>otkaz zavisnosti: 409 ili 500 (R-1, R-2)"| ACCESS
  TEACHER <-->|"GET/POST/DELETE + kolačić + CSRF /<br/>rezultat ili odbijanje"| ACCESS
  ACCESS <-->|"hash tokena /<br/>sesija ili odbijanje"| SESS
  ACCESS <-->|"nalog i kurs /<br/>uloga nastavnika"| D2
  ACCESS -->|"odbijanje, correlationId, bez tokena"| AUDIT

  ACCESS <-->|"ID iz sesije / filtrirana lista"| P1
  P1 <-->|"student i kursevi /<br/>aktivni upisi i dodele"| D1
  P1 <-.->|"student / kursevi i upis"| COURSES
  P1 <-->|"dodele iz liste /<br/>zaključanost i vidljivi ID-jevi"| P2
  P2 <-->|"dodele / veze"| PREDB
  P2 <-->|"student i dodele / ishodi"| D3

  ACCESS <-->|"nastavnik iz sesije, kurs iz rute /<br/>200, 201, 204, 400, 404, 409 ili 503;<br/>otkaz skladišta: 500 (R-3)"| P3
  P3 <-->|"ID-jevi / postojanje i kurs"| D1
  P3 <-->|"veza / upis, brisanje ili odbijanje"| PREDB

  ACCESS <-->|"student iz sesije, ID dodele /<br/>ishod starta"| P4
  P4 <-->|"dodela / vidljivost i pravo"| D1
  P4 <-->|"dodela / preduslovi"| PREDB
  P4 <-->|"student / vidljivi ID-jevi (P2)"| P1
  P4 <-->|"student i dodele / ishodi"| D3
  P4 -->|"samo ako je otključano"| D4
  P4 -->|"odbijen start"| AUDIT
```

Kod ASN-02, nepoznata/opozvana/istekla sesija ili čekanje na MFA dovode do `401` pre poziva servisa. Dodele tuđeg kursa, arhivirane dodele i dodele tuđe grupe se odbacuju na serveru. Izvan Development režima servisi vraćaju ishod „nedostupno“, a endpoint `503 service_unavailable` bez liste i bez detalja greške; to nije autorizacioni odgovor `403`. Svako odbijanje ostavlja trag u logu sa istim `correlationId` kao `X-Correlation-ID`, bez sesijskog tokena.

Kod ASN-07, katalog vraća `AssignmentNotInCourse`, `Duplicate`, `WouldCreateCycle` ili `InvalidInput` bez upisa, a API nastavnika ih vraća kao `400` ili `409`. Student, asistent i nastavnik drugog kursa dobijaju `403` od Access-a pre kataloga. Pri pokretanju, provera prava i vidljivosti ide pre preduslova, da student bez pristupa ne sazna šta je zaključano. Odgovor `409 prerequisite_not_met` sadrži samo kod; ID-jevi preduslova idu samo kroz listu i samo za dodele koje student vidi. Otkaz baze preduslova ili izvora ishoda nikad ne otključava dodelu i ne pravi pokušaj, ali HTTP odgovor zavisi od rute (provereno 05.12.2026. u Developmentu): lista vraća `503 service_unavailable` bez detalja; start za nedostupnu bazu preduslova ili `InvalidOperationException` vraća `409 assignment_unavailable` (R-2), a za drugi izuzetak, npr. `TimeoutException`, `500` sa stack trace-om (R-1); API nastavnika za nedostupnu bazu vraća `500` sa porukom `Npgsql`, hostom i portom (R-3). Van Developmenta start i API nastavnika do skladišta ne dolaze (`UnavailablePrerequisiteGate`, `UnavailablePrerequisiteManagement`) i vraćaju `503`. `CompletionPolicy` ne čita bazu samostalno: prima snapshot-e, proverava vlasništvo i vraća odluku bez studentskih odgovora.

## 5. Perzistencija

ASN-02 koristi [`DevelopmentAssignmentData`](../../backend/Platform.AssignmentOverview/Infrastructure/DevelopmentAssignmentData.cs) i [`DevelopmentLockData`](../../backend/Platform.AssignmentOverview/Infrastructure/DevelopmentLockData.cs): dva kursa razvojnog studenta, četiri njegove dodele (jedna zaključana) i jednu dodelu tuđeg kursa, sa istim ID-jevima kursa i naloga kao razvojni podaci tima 21 i identiteta. Pri pokretanju se razvojni student upisuje i u centralna članstva, a razvojni nastavnik postaje nastavnik na oba njegova kursa. Podaci nemaju trajnu perzistenciju.

ASN-07 koristi EF entitet `AssignmentPrerequisiteRow`, [`AssignmentPrerequisiteConfiguration`](../../backend/Platform.AssignmentPrerequisites/Infrastructure/Persistence/AssignmentPrerequisiteConfiguration.cs) i [`AssignmentPrerequisitesDbContext`](../../backend/Platform.AssignmentPrerequisites/Infrastructure/Persistence/AssignmentPrerequisitesDbContext.cs). Migracija [`20261108162435_InitialAssignmentPrerequisites`](../../backend/Platform.AssignmentPrerequisites/Infrastructure/Persistence/Migrations/20261108162435_InitialAssignmentPrerequisites.cs) pravi tabelu `assignment_prerequisites.prerequisites`; istorija migracija je u istoj zasebnoj šemi.

| Ograničenje / podatak | Značenje |
|---|---|
| PK `(assignment_id, required_assignment_id)` | Jedna veza X → Y može postojati samo jednom. |
| CHECK ograničenja | Zabranjena samoreferenca; `completion_requirement` je 1 ili 2; format `course_id` je ograničen. |
| Obavezne kolone i indeksi | Kurs, autor i vreme veze; indeksi po `course_id` i `required_assignment_id`. Ne skladište se odgovori ni bodovi studenta. |
| Integritet prema dodelama | Nema stranog ključa ka tabeli dodela, jer dodele nemaju tabelu. Postojanje i pripadnost istom kursu proverava katalog. |

`AddAssignmentPrerequisites` registruje katalog, kontekst i PostgreSQL store; API ga poziva iz `AddMyAssignments` kada je `AssignmentPrerequisites__UseDatabase=true`, a pri pokretanju u Developmentu primenjuje migraciju i upisuje razvojne preduslove (ponovno pokretanje ne pravi duplikate). Nedostupna baza ne ruši pokretanje: upozorenje ide u log (greška same migracije ipak zaustavlja pokretanje u Developmentu). Kontrolisan `503` posle toga vraća samo lista; start i API nastavnika daju `409` ili `500` (R-1–R-3, odeljak 6.1). PostgreSQL store proverava duplikat i ciklus i upisuje vezu u jednoj transakciji, pod zaključavanjem kursa (`pg_advisory_xact_lock`); odbijen ili otkazan upis ne ostavlja red ni zaključan kurs, a istovremeni upisi ne ostavljaju ciklus. Uputstvo za pokretanje sa bazom: [dokument modela](ASN-07-prerequisite-model.md#pokretanje-i-demonstracija) i README.

## 6. Verifikacija i testovi

Sledeći rezultati su **izvršeni lokalno 05. i 06.12.2026.** u Debug konfiguraciji i sa pokrenutim Docker-om, pa su izvršeni i Testcontainers i PostgreSQL integracioni testovi. Prvi broj je timska grana `6833f18d` (posle spajanja #584); drugi broj („spoj“) je ranija grana `6a2f9dba` sa primenjenim PR-ovima #584–#586 u izolovanoj kopiji (nije pravi merge i nije CI) i postoji samo gde je taj spoj izvršen.

| Paket / izvor | Šta proverava | Rezultat (grana / spoj) |
|---|---|---|
| [`Platform.AssignmentOverview.Tests`](../../backend/Platform.AssignmentOverview.Tests/MyAssignmentsServiceTests.cs) | Sopstveni/tuđi kurs, nepouzdan rezultat repozitorijuma, prazan ID, arhivirane dodele, duplikati, rokovi (individualni i granični trenuci), grupe i fail-closed bez provere grupa; `AssignmentLockService`; gate i guarded start; bezbednosni testovi P1, P1b, P2 i P4 (`GuardedStartSecurityTests`, `AssignmentLockServiceFailureTests`). | 83 / 83 prošlo, 0 neuspešnih. |
| [`Platform.MyAssignments.Tests`](../../backend/Platform.MyAssignments.Tests/) | HTTP lista: sesijski identitet, odbijene sesije/MFA, ignorisanje klijentskog ID-ja, polja odgovora i stabilne vrednosti `availability`, `503` izvan Development režima, isti `correlationId`; prava prijava i odjava (Testcontainers); trag odbijenog zahteva u logu i auditu; grupe; PostgreSQL skladište preduslova kroz HTTP; API nastavnika (#583, 16 testova); test celog toka (#584, 8 testova); u spoju još lista nad modulom kurseva (#585) i naziv laboratorije (#586), koji nisu spojeni. | 75 / 81 prošlo, 0 neuspešnih. |
| [`Platform.AssignmentPrerequisites.Tests`](../../backend/Platform.AssignmentPrerequisites.Tests/) | Model, graf, katalog, `CompletionPolicy`, EF model, migracija na čistoj bazi, PostgreSQL skladište (trajnost, duplikat, ciklus, istovremeni upisi, otkazivanje, nedostupna baza). | 99 prošlo, 0 preskočeno, 0 neuspešnih (Testcontainers; grana `6833f18d`). |
| `Platform.Tests` (filter `Assignments`) | Komande tima 15 i pokretanje kroz HTTP sa proverom preduslova (`AssignmentStartPrerequisiteHttpTests`, 8 testova). | 278 prošlo na grani, 0 neuspešnih (od toga `AssignmentStartPrerequisiteHttpTests` 8 / 8). |
| `Platform.Access.Tests` | Katalog radnji i da svaka ruta ima tačno jedan Access zahtev (uključujući nove rute API-ja nastavnika). | 861 prošlo, 2 preskočena, 0 neuspešnih (grana). |
| [`myAssignments.test.tsx`](../../frontend/src/__tests__/myAssignments.test.tsx) i ceo frontend | Zahtev bez ID-ja studenta, oblik i polja odgovora, lista/prazno stanje, greške, status i „Prvo uradite“ sa nazivom, start, tekst bez HTML-a (SEC-05). | Ceo frontend 891 prošlo i `tsc` bez grešaka, prema autoru PR-a #586; u ovom pregledu nije ponovo izvršeno. |

Većina ASN-02 HTTP testova koristi testni `ISessionManager`; `MyAssignmentsRealSessionTests` koristi pravu prijavu, sesiju u PostgreSQL-u i odjavu (posle odjave ista sesija dobija `401`). Dodele su i dalje privremeni podaci, pa to nije dokaz toka nad trajnim dodelama. Ceo backend (`SecurityLab.slnx`, Release) izvršen je na kodu PR-a #584 (`12f12be9`), čije je stablo identično grani posle spajanja (`6833f18d`): 7274 prošlo, 0 neuspešnih, 348 preskočenih (preskočeni nisu ASN-02/ASN-07 testovi).

Za ponavljanje backend provera iz korena repozitorijuma (Docker mora da radi za testove sa pravom bazom):

```powershell
dotnet test backend/Platform.AssignmentOverview.Tests
dotnet test backend/Platform.MyAssignments.Tests
dotnet test backend/Platform.AssignmentPrerequisites.Tests
dotnet test backend/Platform.Tests --filter "FullyQualifiedName~Assignments"
```

Za demonstraciju: na pripremljenoj razvojnoj instalaciji (README) prijaviti `student@example.com` i otvoriti „Moji zadaci“. Očekuju se četiri dodele sa dva kursa, bez trećeg kursa; „SQL injection: napredno“ je zaključano sa „Prvo uradite: SQL injection: osnove“. Direktan `POST /api/assignments/{id}/attempts` za zaključanu dodelu vraća `409 prerequisite_not_met` bez pokušaja. Ceo tok sa nastavnikom pokreće `dotnet test backend/Platform.MyAssignments.Tests --filter "FullyQualifiedName~PrerequisiteFullFlowTests"`.

### 6.1 ASN-07 bezbednosna verifikacija (Tim 16)

Oznake: **IMPLEMENTED** (kod postoji), **TESTED** (izvršen automatski test), **PARTIAL** (radi samo deo puta ili samo u Development režimu), **BLOCKED** (čeka drugi tim/člana), **PENDING TEAM DECISION** (potrebna odluka).

| Pretnja | Kontrola | Testovi | Status |
|---|---|---|---|
| Student pri pokretanju pogađa ID-jeve i po odgovoru sazna da dodela postoji | isti `403 access_denied` za nepostojeću, skrivenu i nedozvoljenu dodelu; preduslovi se tada ne čitaju | `Start_NonexistentHiddenAndUnauthorizedAssignments_GiveIdenticalDenial`; HTTP: `ForeignCourseAndUnknownAssignment_GetSame403` | IMPLEMENTED, TESTED (servis i HTTP) |
| Student van grupe ili kursa sazna preduslove dodele (P1) | vidljivost (ASN-05) pre gate-a; greška provere članstva je odbijanje | P1-T01…T07 u `GuardedStartSecurityTests`; HTTP: `NotEnrolled_LockedAssignment_Gets403_NotPrerequisiteNotMet` | IMPLEMENTED, TESTED |
| Odgovor otkrije ID-jeve skrivenih preduslova (P2) | u odgovor idu samo ID-jevi iz studentove liste; `409` pri startu sadrži samo kod | P2-T01…T06; HTTP: `RealPrerequisiteStore_LockedAssignmentIsLocked_AndHiddenPrerequisiteIsNotListed`, `LockedAssignment_BodyHasOnlyTheCode` | IMPLEMENTED, TESTED |
| Student direktnim HTTP pozivom pokrene zaključanu dodelu (P3) | ruta ide kroz `GuardedStartAttemptService` i gate preduslova | HTTP: `AssignmentStartPrerequisiteHttpTests.LockedAssignment_Returns409PrerequisiteNotMet_AndCreatesNoAttempt` (grana): `409 prerequisite_not_met`, 0 pokušaja; `PrerequisiteFullFlowTests.TeacherSetsPrerequisite_StudentIsLocked_CompletesRequired_AndAssignmentUnlocks` (T-28, #584, na grani): nastavnik kroz HTTP doda preduslov (`201`), lista pokaže zaključano, start `409 prerequisite_not_met` i 0 pokušaja; posle uspešne prethodne dodele lista pokaže otključano, a start vraća `201` i pravi tačno jedan pokušaj | IMPLEMENTED, TESTED (HTTP, Development). Testne zamene: `ISessionManager`, `IAccountStatusReader`, `IAntiforgery` i `IAttemptOutcomeReader` (`InMemoryAttemptOutcomeReader`); preduslovi i pokušaji su u razvojnim skladištima u memoriji. Pokušaj se zaista pokreće kroz HTTP, ali ATT/EVAL ne postoji, pa ovo nije produkcioni tok |
| Tuđi, neuspešan ili neocenjen pokušaj otključa dodelu | `CompletionPolicy`: isti student, završen, ocenjen, uspešan | servis: `AttemptOfAnotherStudent_DoesNotUnlock`, `Start_WhenOtherStudentCompletedPrerequisite_StillLocked`; HTTP (T-28, #584): `OtherStudentPassedRequired_AssignmentStaysLocked`, `RequiredNotPassed_AssignmentStaysLocked_AndStartIsRejected` | IMPLEMENTED, TESTED (servis i HTTP) |
| Otkaz zavisnosti liste vrati podatke ili otključa dodelu (P4, lista) | `503` bez podataka i detalja | `AssignmentLockServiceFailureTests`; HTTP: `PrerequisiteDatabaseUnreachable_Returns503_WithoutDataOrErrorDetails`, `OutcomeReaderThrows_Returns503_WithoutDataOrErrorDetails`, `RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails` | IMPLEMENTED, TESTED (HTTP) |
| Otkaz zavisnosti pri startu otključa dodelu ili napravi pokušaj (P4, start) | izuzetak zavisnosti ne otključava; `StartAttemptService` se ne poziva | servis: P4-T01…T11 (`GuardedStartSecurityTests`); HTTP: nema stalnog testa, probni HTTP test 05.12.2026.: 0 pokušaja | IMPLEMENTED, TESTED (servis); HTTP PARTIAL |
| Otkaz zavisnosti otkrije interne detalje ili se prikaže kao poslovni konflikt | kontrolisan `503` bez detalja | lista: HTTP testovi iz reda P4; API nastavnika i start: `DependencyFailureHttpTests` (4: `GET`, `POST`, `DELETE` uz nedostupno skladište, start uz `TimeoutException` izvora ishoda, 0 pokušaja); obrađivač izuzetaka daje `503` bez detalja | lista, API nastavnika i R-1 TESTED; R-2 (`409 assignment_unavailable` za `InvalidOperationException` na startu) **OPEN** |
| Student ili nastavnik drugog kursa menja ili briše preduslove | Access: samo aktivni nastavnik kursa iz rute; autor iz sesije; brisanje samo veze kursa iz rute | `Student_IsDenied_AndNothingIsStored`, `TeacherOfAnotherCourse_IsDenied_AndNothingIsStored`, `WithoutSession_Returns401_AndNothingIsStored`, `Teacher_AuthorIsTakenFromSession`, `Remove_LinkOfAnotherCourse_ReturnsNotFound_AndLinkStays`; T-28: `StudentCannotRemovePrerequisite_AssignmentStaysLocked` | IMPLEMENTED, TESTED (HTTP) |
| Preduslov sa drugog kursa, samoreferenca, ciklus ili duplikat | katalog i skladište, CHECK i PK u bazi | `PrerequisiteFromAnotherCourse_IsRejected`, `AssignmentCannotDependOnItself`, `Cycle_IsRejected`, `Duplicate_IsRejected`; `PostgresStoreIntegrationTests` | IMPLEMENTED, TESTED |
| Izmena preduslova bez CSRF tokena | globalna CSRF provera | `Add_WithoutCsrfToken_IsRejected_AndNothingIsStored` | IMPLEMENTED, TESTED |
| Prekoračen limit ili dupli pokušaj pri istovremenom startu | atomično `IAttemptStore` (tim 15) | samo razvojno skladište | BLOCKED (nema pravog skladišta) |

**CI (PR #535, GitHub Actions):** CI za `pull_request` gradi spoj grane sa `main`. Backend posao je padao zbog `AssignmentPortUnavailableException: Assignment port 'IDeadlineExtensionStore' is not available`: na `main` je `UnavailableDeadlineExtensionStore` bio registrovan u svim okruženjima, pa lista nikad nije vraćala podatke. Rešeno kroz #571 (`f5b633bc`: `DevelopmentDeadlineExtensionStore` u Developmentu, fail-closed van njega); posle toga backend i frontend CI za PR #535 prolaze (revizija `6b9adfdd`). Stanje 05.12.2026. u 23:20 UTC (GitHub API, check runs i anotacije): PR #584 (`12f12be9`) — backend, frontend i REV-05 uspešni pre spajanja; PR #590 (`8361b50a`) — sva tri uspešna. PR #535 na `6833f18d` — frontend uspešan, a backend i REV-05 **padaju na prevođenju**: CI gradi spoj sa `main`, a na `main` je u međuvremenu spojen #575 (tim 15, ASN-06), koji menja `IDeadlineExtensionStore.SaveAsync` da vraća `DeadlineSaveOutcome`. Na timskoj grani `DevelopmentDeadlineExtensionStore` (#571), `FakeDeadlineExtensionStore` (`Platform.AssignmentOverview.Tests`) i zamena u `MyAssignmentsDeadlineStoreUnavailableHttpTests` imaju stari potpis. To nije greška ASN-07 koda niti #584 (stablo `6833f18d` je identično `12f12be9`, čiji CI prema timskoj grani prolazi); potrebno je sinhronizovati `main` u timsku granu i prilagoditi te klase (odeljak 8). Lokalno su na `6833f18d` svi ASN-02/ASN-07 paketi prošli (tabela iznad).

**Šta ovi testovi ne dokazuju:** atomičnost upisa pokušaja (ne postoji pravi `IAttemptStore`), rad sa pravim ATT/EVAL modulom i trajnim dodelama, i listu nad pravom bazom tima 21 (testovi zamenjuju modul kurseva). Završni bezbednosni pregled i stanje njegovih nalaza: [ASN-07-final-security-audit.md](ASN-07-final-security-audit.md).

## 7. Trenutna ograničenja

- **ASN-02 podaci:** nema trajnih dodela (tim 13/15); razvojni repozitorijum važi samo u Development režimu. Lista nad modulom kurseva tima 21 i centralnim članstvima je uključena samo podešavanjem i nije ručno proverena nad pravom bazom.
- **ATT/EVAL:** nedostaje stvarni `IAttemptOutcomeReader` i pravo skladište pokušaja; u Developmentu ishodi i pokušaji su u memoriji, a van njega lista, start i API nastavnika vraćaju `503`.
- **Audit:** odbijanja (lista, start, API nastavnika) idu u centralni audit; uspešna promena preduslova ide samo u log.
- **Pravilo O7 (PENDING TEAM DECISION):** neurađen preduslov koji je kasnije arhiviran trajno drži zavisnu dodelu zaključanom dok nastavnik ne ukloni vezu; arhivirana dodela nije u studentovoj listi, pa student ne vidi koji preduslov fali, a upozorenje nastavniku (ASN-13) je samo planirano.
- **Dizajn (prihvaćen kompromis):** svako odbijeno pokretanje zbog preduslova jednom učitava celu studentovu ASN-02 listu da bi odredilo koje ID-jeve sme da prikaže.
- **Frontend za nastavnika:** ne postoji; nastavnik koristi API.
- **Naziv laboratorije:** postoji samo za razvojne revizije; van Developmenta je `null` (PR #586).
- **Obrada grešaka (R-2 OPEN):** neuhvaćen izuzetak (baza, timeout) daje `503` bez detalja u svakom okruženju preko obrađivača (R-1 i R-3 rešeni). Start i dalje vraća `409 assignment_unavailable` kada zavisnost baci `InvalidOperationException` (R-2, tim 15; [završni bezbednosni pregled](ASN-07-final-security-audit.md)). Pokušaj se ni tada ne pravi.

## 8. Planirani rad

**Zvanični tehnički zahtevi** iz [CHECKPOINT_2.md](../CHECKPOINT_2.md) obuhvataju dovršenje komponente prema specifikaciji, demonstraciju funkcionalnog toka i integracija, pozitivne i negativne testove sa serverskom autorizacijom/validacijom, objašnjenje koda, dizajna i testova, ažurne dijagrame i uputstva za pokretanje, kao i zaštitu tajni u logovima i Git istoriji. Za ASN-02/ASN-07 ostaje:

| Oblast | Preostalo |
|---|---|
| Podaci drugih timova | Trajne dodele (tim 13/15), pravo skladište pokušaja (tim 15) i `IAttemptOutcomeReader` nad ATT/EVAL; tada `Unavailable*` servisi van Developmenta mogu da se zamene pravim. |
| Kursevi i upisi | Ručna provera liste nad pravom bazom tima 21 i uključivanje `UseCourseMembership` kao podrazumevanog kada baza postoji u svim okruženjima. |
| Sprovođenje pri startu | Provera unutar samog `StartAttemptService` preko interfejsa tima 15, da ne zavisi od toga što je ruta povezana kroz omotač. |
| Upravljanje preduslovima | Audit uspešnih promena, upozorenje nastavniku (ASN-13) i odluka o pravilu O7; strani ključ ka tabeli dodela kad ona postoji. |
| Frontend | Prikaz za nastavnika; vremenska zona kursa kad je backend doda. |
| Usklađivanje sa `main` | Sinhronizovati `main` u timsku granu i prilagoditi `DevelopmentDeadlineExtensionStore`, `FakeDeadlineExtensionStore` i `MyAssignmentsDeadlineStoreUnavailableHttpTests` novom `SaveAsync` (#575); dotad CI za #535 ne prolazi. |
| Obrada grešaka | `AssignmentAttemptsController`: `InvalidOperationException` iz zavisnosti pustiti do obrađivača (`503`) umesto `409` (R-2; tim 15) i dodati regresioni test. |

Detalji pojedinačnih delova: [ASN-02 filtriranje](ASN-02-filtering.md), [ASN-02 API](ASN-02-api.md), [ASN-02 frontend](ASN-02-frontend.md), [ASN-07 model](ASN-07-prerequisite-model.md), [prikaz „zaključano“](ASN-07-locked-view.md), [provera pri startu](ASN-07-start-check.md), [API nastavnika](ASN-07-teacher-prerequisites-api.md), [test celog toka](ASN-07-full-flow.md) i [završni bezbednosni pregled](ASN-07-final-security-audit.md).
