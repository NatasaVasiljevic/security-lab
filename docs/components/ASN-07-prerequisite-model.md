# Project component: ASN-07, model preduslova i odluka šta znači „urađeno“

**Team:** 16

**Student:** Jovan Budiša (PR 160/2022)

**Specification requirements:** ASN-07 (povezano: ATT-03, ATT-06, EVAL-04, EVAL-05, EVAL-06, ASN-09, ASN-13)

## Responsibilities and boundaries

- Processes and user scenarios: nastavnik određuje da zadatak X na kursu može da se započne tek kada student uradi zadatak Y na istom kursu. Ovaj deo čuva te veze u bazi, odbija neispravne veze (samoreferenca, duplikat, ciklus, zadatak drugog kursa) i kao kod definiše šta znači da je student „uradio“ Y.
- Contracts with other modules:
  - `IAssignmentPrerequisiteStore` (nudimo): čitanje i upis tabele preduslova. `AddAsync` u jednom koraku proverava duplikat i ciklus i upisuje vezu. Implementacije: `PostgresAssignmentPrerequisiteStore` (EF Core, PostgreSQL) i `InMemoryAssignmentPrerequisiteStore` (testovi i Development podaci).
  - `AssignmentPrerequisiteCatalog` (nudimo): upis uz proveru pravila (`AddPrerequisiteRequest` → `AddPrerequisiteOutcome`), čitanje i brisanje veze.
  - `CompletionPolicy` (nudimo): `CountsAsDone`, `IsSatisfied` i `FindMissing`. Već ih koristi prikaz „zaključano“ (Tamara, `AssignmentLockService`); isto pravilo koristi i provera pri startu pokušaja (`GuardedStartAttemptService`, #571).
  - `IAssignmentRepository` (koristimo): postojanje i kurs zadatka, modul `Platform.Assignments` (tim 15).
  - `IAttemptOutcomeReader` i `AttemptOutcomeSnapshot` (tražimo, predlog): stanje pokušaja i ishod evaluacije od modula za pokušaje (ATT) i evaluaciju (EVAL).
- Implementation status: modul `Platform.AssignmentPrerequisites` sa domenskim modelom, pravilima, odlukom „urađeno“, oba skladišta, `DbContext`, migracijom i registracijom za DI je implementiran. Za KT2 modul ne koristi izuzetke za tok programa (result pattern, kao ASN-02), a provera ciklusa i upis su jedan atomski korak. Test projekat `Platform.AssignmentPrerequisites.Tests` ima jedinične testove, testove EF modela i integracione testove nad PostgreSQL-om. PostgreSQL skladište je povezano u `Platform.Api` (Development, uz `AssignmentPrerequisites__UseDatabase=true`: migracija i razvojni preduslovi pri pokretanju). Endpoint za nastavnika postoji ([API nastavnika](ASN-07-teacher-prerequisites-api.md)): samo nastavnik kursa, preduslov sa istog kursa, bez samoreference. Prava implementacija `IAttemptOutcomeReader` ne postoji jer ATT-06 i EVAL-04 nisu dodeljeni nijednom timu; koristi se zamenska komponenta koja poštuje ugovor.

## Odluka: šta znači „urađeno“

Zadatak Y je urađen za studenta S ako postoji **bar jedan** pokušaj koji ispunjava sva pravila O1–O4. Pravila su u kodu u `Domain/CompletionPolicy.cs`, a svako pravilo ima test u `CompletionPolicyTests`.

| # | Pravilo | Obrazloženje |
|---|---|---|
| O1 | Pokušaj pripada baš studentu S i baš zadatku Y. Pokušaj drugog studenta ili drugog zadatka se nikad ne računa, čak ni ako ga čitač greškom vrati. | Vlasništvo pokušaja (ATT-03). ID studenta dolazi iz sesije, nikad od klijenta. |
| O2 | Stanje pokušaja je `Completed` (završen, ATT-06). Stanja započet, u toku, predat, u evaluaciji i čeka ručni pregled znače „još nije urađeno“. Istekao i otkazan nisu urađeni. | Predaja nije isto što i rezultat. Specifikacija razdvaja status pokušaja od ishoda evaluacije (uvod 4.7). |
| O3 | Evaluacija tog pokušaja ima status `Completed` (EVAL-04). Tehnička greška nije ni prolaz ni pad (EVAL-06): zadatak ostaje zaključan dok se evaluacija ne ponovi (EVAL-09). | Greška evaluatora ne sme da otključa zadatak, a ni da se računa kao studentov neuspeh. |
| O4 | Ishod je `Passed` (uspešan). Ako je nastavnik za tu vezu izabrao `PassedOrPartial`, prihvata se i `Partial` (delimičan). `Failed` se nikad ne prihvata. | Podrazumevano je strože. Nastavnik može da ublaži uslov po vezi (kolona `completion_requirement`). |
| O5 | Jednom urađen zadatak ostaje urađen: kasniji neuspešan pokušaj ne zaključava ponovo. Ako se isti pokušaj ponovo oceni, važi poslednji važeći rezultat (EVAL-05). | Student ne gubi otključan zadatak zato što je vežbao ponovo. |
| O6 | Rok ne utiče na „urađeno“. Ako je pokušaj regularno započet (rok i individualno produženje proverava tim 15, ASN-03 i ASN-06) i završen, računa se. | Provera roka je odgovornost starta pokušaja, ne ovog pravila. |
| O7 | Ako je Y kasnije otkazan ili arhiviran (ASN-09), urađeni pokušaji ostaju urađeni. Student koji Y nije uradio ostaje zaključan za X dok nastavnik ne ukloni vezu. | Otkazivanje ne briše istoriju. Upozorenje nastavniku o neispunjivom preduslovu je ASN-13 (planirano). |

Otvorena pitanja za dogovor sa Kristinom i timom za pokušaje:

- Da li se uslov proverava samo pri startu pokušaja ili i pri predaji? Predlog: samo pri startu, a već započet pokušaj se ne prekida ako nastavnik kasnije doda preduslov (kao zamrzavanje uslova, ASN-08).
- Tačan oblik `IAttemptOutcomeReader`: da li ATT vraća poslednji rezultat po pokušaju ili treba posebno pitati EVAL.

## Ishodi umesto izuzetaka (KT2)

Neispravan unos, duplikat ili ciklus su očekivani slučajevi, pa se vraćaju kao vrednost, a ne kao izuzetak. Tako nijedan zahtev ne može da padne sa neobrađenim izuzetkom zbog ovog dela, i u kodu modula nema `try`/`catch`.

| Mesto | Šta vraća umesto izuzetka |
|---|---|
| `AssignmentPrerequisite.Create` | `PrerequisiteResult`: veza ili razlog (`InvalidCourseId`, `MissingAssignmentId`, `MissingRequiredAssignmentId`, `SelfReference`, `UnknownCompletionRequirement`, `InvalidCreatorId`). Konstruktor je privatan, pa neispravna veza ne može da postoji. |
| `AssignmentPrerequisiteCatalog.AddAsync` | `AddPrerequisiteOutcome`: `Added`, `Duplicate`, `WouldCreateCycle`, `AssignmentNotInCourse` ili `InvalidInput`. |
| `AssignmentPrerequisiteCatalog.GetForAssignmentAsync` / `RemoveAsync` | Za prazan ID prazna lista, odnosno `false`. |
| `CompletionPolicy` | Za neispravan ID studenta, nepostojeći pokušaj ili izvor pokušaja: „nije urađeno“. Zadatak ostaje zaključan (fail closed), a zahtev ne puca. |
| `PostgresAssignmentPrerequisiteStore.AddAsync` | `INSERT ... ON CONFLICT DO NOTHING`: 0 upisanih redova znači `Duplicate`, bez greške primarnog ključa. |
| `AddAssignmentPrerequisites` | `AssignmentPrerequisitesRegistration.MissingConnectionString` umesto izuzetka pri registraciji. |

Jedini preostali `throw` je u `AssignmentPrerequisitesDbContextFactory`, koju koristi samo alat `dotnet ef` kada nema connection string-a. To nije tok zahteva: poruka se ispisuje u terminalu i niko je ne hvata.

### Istovremeni upisi

`AddAsync` u PostgreSQL-u radi u jednoj transakciji:

1. `pg_advisory_xact_lock` zaključava kurs do kraja transakcije. Drugi upis u isti kurs čeka.
2. Pod zaključavanjem čita sve veze kursa i proverava duplikat i ciklus.
3. Upisuje vezu (`ON CONFLICT DO NOTHING`) i potvrđuje transakciju.

Rani izlaz (duplikat, ciklus) ne potvrđuje transakciju: `await using` je na kraju poništava i oslobađa zaključavanje, pa ni tu ne treba `try`/`finally`. Nivo izolacije `SERIALIZABLE` bi umesto čekanja vratio grešku serijalizacije, koju bi opet trebalo hvatati. Ako dva nastavnika istovremeno dodaju A→B i B→A, drugi vidi upis prvog i dobija `WouldCreateCycle`. Skladište u memoriji isto radi pod `Lock`-om.

## Model podataka

Tabela `assignment_prerequisites.prerequisites` u sopstvenoj šemi, sa sopstvenom tabelom istorije migracija (`assignment_prerequisites.__EFMigrationsHistory`). Migracije ovog modula zato ne diraju šeme drugih timova.

```mermaid
%%{init: {"theme": "dark", "themeVariables": {"lineColor": "#7c8ba1"}}}%%
erDiagram
  PREREQUISITES {
    uuid assignment_id PK "zadatak X, zaključan"
    uuid required_assignment_id PK "zadatak Y, mora prvo"
    varchar64 course_id "kurs oba zadatka"
    smallint completion_requirement "1 Passed, 2 PassedOrPartial"
    varchar64 created_by_id "ko je postavio uslov"
    timestamptz created_at_utc "kada"
  }
```

| Ograničenje | Šta sprečava |
|---|---|
| `pk_prerequisites (assignment_id, required_assignment_id)` | Ista veza X → Y postoji najviše jednom. |
| `ck_prerequisites_not_self` | Zadatak kao sopstveni preduslov, čak i kad se upisuje mimo aplikacije. |
| `ck_prerequisites_completion_requirement` | Nepoznata vrednost zahteva (samo 1 ili 2). |
| `ck_prerequisites_course_id_format` | ID kursa van dozvoljenog skupa znakova (isto pravilo kao u domenu). |
| `ix_prerequisites_course_id` | Brzo čitanje svih veza kursa (provera ciklusa, pregled za nastavnika). |
| `ix_prerequisites_required_assignment_id` | Brzo „šta Y otključava“ (prikaz „zaključano“, ASN-13). |

Nema stranog ključa ka tabeli dodela jer modul dodela (tim 15) još nema tabelu u bazi. Postojanje oba zadatka i to da su na istom kursu proverava `AssignmentPrerequisiteCatalog` preko `IAssignmentRepository`. Strani ključ se dodaje novom migracijom kad tabela dodela postoji.

### Odnos prema LAB-06 (tim 20)

Tim 20 već ima tabelu `authoring.lab_prerequisites` (laboratorija zahteva laboratoriju). ASN-07 je namerno posebna tabela:

| | LAB-06, tim 20 | ASN-07, ovaj deo |
|---|---|---|
| Veza između | laboratorija (sadržaj) | dodela na kursu (zadatak) |
| Važi za | sve kurseve | jedan kurs |
| Ko je postavlja | autor laboratorije | nastavnik kursa |
| „Urađeno“ | nije definisano (`StubCompletedLaboratories`) | definisano pravilima O1–O7 |

Ista laboratorija može biti zadata na dva kursa sa različitim redosledom. Veze LAB-06 mogu kasnije da posluže kao predlog nastavniku pri zadavanju (ASN-13), ali se ne primenjuju automatski.

## Component architecture

```mermaid
%%{init: {"theme": "dark", "themeVariables": {"lineColor": "#7c8ba1"}}}%%
flowchart LR
  classDef default fill:#1e293b,stroke:#94a3b8,color:#f8fafc
  subgraph MOD["Tim 16: ASN-07 model i „urađeno“ (Jovan)"]
    CAT["AssignmentPrerequisiteCatalog<br/>upis uz proveru pravila"]
    GRAPH["PrerequisiteGraph<br/>duplikat, ciklus"]
    POL["CompletionPolicy<br/>šta znači „urađeno“"]
    STORE[["IAssignmentPrerequisiteStore"]]
    PG["PostgresAssignmentPrerequisiteStore<br/>EF Core + migracija"]
    MEM["InMemoryAssignmentPrerequisiteStore"]
  end

  DB[("PostgreSQL<br/>assignment_prerequisites.prerequisites")]
  REPO[["IAssignmentRepository<br/>tim 15"]]
  READER[["IAttemptOutcomeReader<br/>predlog za ATT/EVAL"]]
  ATT["Pokušaji i evaluacija<br/>ATT-06, EVAL-04"]
  TEACH["API za nastavnika<br/>/api/courses/{id}/assignment-prerequisites"]
  CHECK["Provera pri startu pokušaja<br/>GuardedStartAttemptService"]
  LOCK["Prikaz „zaključano“<br/>AssignmentLockService (Tamara)"]

  CAT --> GRAPH
  CAT -->|oba zadatka na istom kursu| REPO
  CAT --> STORE
  STORE --> PG
  STORE -.-> MEM
  PG --> DB
  TEACH -->|dodaj ili ukloni vezu| CAT
  CHECK -->|preduslovi zadatka| STORE
  CHECK -->|FindMissing| POL
  CHECK -->|pokušaji studenta| READER
  READER -. implementacija .-> ATT
  LOCK -->|preduslovi dodela| STORE
  LOCK -->|FindMissing| POL
  LOCK -->|pokušaji studenta| READER

  style MOD fill:#0f172a,stroke:#60a5fa,stroke-width:3px,color:#f8fafc
  style CAT fill:#1e3a8a,stroke:#93c5fd,color:#ffffff
  style GRAPH fill:#1e3a8a,stroke:#93c5fd,color:#ffffff
  style POL fill:#1e3a8a,stroke:#93c5fd,color:#ffffff
  style PG fill:#1e3a8a,stroke:#93c5fd,color:#ffffff
  style MEM fill:#1e3a8a,stroke:#93c5fd,color:#ffffff
```

Blok sa plavim okvirom je moj deo. Pune strelice postoje u kodu, isprekidane su planirane veze sa delovima kolega i drugih timova. API nastavnika, prikaz „zaključano“ i provera pri startu koriste skladište i `CompletionPolicy`; u Developmentu `IAttemptOutcomeReader` daje privremene podatke, a van Developmenta API vraća 503 dok ATT ne ponudi pravi čitač. Kutije sa duplim ivicama su ugovori (interfejsi) na granici modula. `CompletionPolicy` ne zavisi ni od baze ni od drugih modula, pa je isto pravilo iskoristivo u proveri pri startu i u prikazu „zaključano“.

## Data flow diagram

```mermaid
%%{init: {"theme": "dark", "themeVariables": {"lineColor": "#7c8ba1"}}}%%
flowchart LR
  classDef default fill:#1e293b,stroke:#94a3b8,color:#f8fafc
  subgraph CLIENT["Granica poverenja: klijent (browser), nepouzdano"]
    T["Nastavnik"]
    S["Student"]
  end

  subgraph SERVER["Granica poverenja: server"]
    P1["P1 Upis preduslova<br/>AssignmentPrerequisiteCatalog"]
    P2["P2 Da li je urađeno<br/>CompletionPolicy"]
    P3["P3 Start pokušaja<br/>GuardedStartAttemptService"]
    P4["P4 Moji zadaci, „zaključano“<br/>(Tamara)"]
  end

  subgraph DATA["Granica poverenja: baza (PostgreSQL)"]
    D1[("D1 prerequisites<br/>ovaj deo")]
    D2[("D2 Dodele<br/>tim 15")]
    D3[("D3 Pokušaji i rezultati<br/>ATT/EVAL")]
  end

  T -->|X zahteva Y, API nastavnika| P1
  P1 -->|kurs zadataka X i Y| D2
  P1 -->|čita veze kursa, upisuje novu| D1
  P1 -->|dodato ili razlog odbijanja| T
  S -->|započni X, ID iz sesije| P3
  P3 -->|preduslovi zadatka X| D1
  P3 -. pokušaji studenta iz sesije .-> D3
  P3 -->|preduslovi i pokušaji| P2
  P2 -->|lista Y koji nedostaju ili otključano| P3
  P3 -->|start ili 409 prerequisite_not_met| S
  S -->|lista zadataka, ID iz sesije| P4
  P4 -->|preduslovi vidljivih dodela| D1
  P4 -->|preduslovi i pokušaji| P2
  P2 -->|Y koji nedostaju| P4
  P4 -->|isLocked, samo vidljivi Y| S
```

Pune strelice postoje u kodu, isprekidane su planirane (ATT/EVAL još ne postoji; u Developmentu ishode daje privremeni `IAttemptOutcomeReader`). Sve što dolazi od klijenta je nepouzdano. ID studenta se uzima iz sesije, a ID kursa se proverava prema dodelama na serveru, ne prema onome što klijent pošalje. Odluka „urađeno“ donosi se samo na serveru (ASN-07: „uslov se proverava na serveru, ne samo u interfejsu“). Baza je posebna granica: pravila iz domena ponavlja kroz ključ i CHECK ograničenja, pa ni upis mimo aplikacije ne može da napravi samoreferencu ili nepoznat zahtev.

## Security requirements

- Server-side access checks: odluka „urađeno“ se donosi samo na serveru (`CompletionPolicy`). Upis veze proverava da oba zadatka postoje i pripadaju istom kursu. Preduslove menja samo aktivan nastavnik kursa iz rute: modul Access (`assignment.prerequisite.manage`) to proverava pre poziva `AssignmentPrerequisiteCatalog` ([API nastavnika](ASN-07-teacher-prerequisites-api.md)).
- Input validation and sensitive data: prazni ID-jevi, samoreferenca, nepoznat zahtev, ID kursa ili korisnika van `^[A-Za-z0-9_-]{1,64}$` se odbijaju u domenu (`AssignmentPrerequisite.Create` vraća razlog), a ključna pravila ponovo u bazi. Tabela ne čuva odgovore, bodove ni lične podatke, samo ID-jeve, ko je postavio uslov i kada. `AttemptOutcomeSnapshot` nosi samo statuse i ishod, bez odgovora studenta i skrivenih rešenja (EVAL-03).
- Negative scenarios:

| Pretnja | Kontrola | Test |
|---|---|---|
| Tuđi uspešan pokušaj otključa zadatak | O1, poređenje ID-ja studenta | `AttemptOfAnotherStudent_DoesNotUnlock` |
| Uspeh na drugom zadatku otključa zadatak | O1, poređenje ID-ja zadatka | `AttemptOfAnotherAssignment_DoesNotUnlock` |
| Predaja bez rezultata otključa zadatak | O2, samo `Completed` | `AttemptThatIsNotCompleted_DoesNotCount` (7 slučajeva) |
| Greška evaluatora otključa zadatak | O3, tehnička greška nije prolaz | `EvaluationThatIsNotCompleted_DoesNotCount` |
| Delimičan ishod prođe kad nije dozvoljen | O4, poređenje sa zahtevom | `Outcome_IsComparedWithRequirement` (6 slučajeva) |
| Ciklus zauvek zaključa zadatke | `PrerequisiteGraph.WouldCreateCycle` | `TwoAssignmentCycle_IsDetected`, `ThreeAssignmentCycle_IsDetected`, `Cycle_IsRejected_AndNothingIsWritten` |
| Preduslov poveže zadatke dva kursa | provera kursa preko `IAssignmentRepository` | `RequiredAssignmentFromOtherCourse_IsRejected`, `CourseIdThatDoesNotMatchAssignments_IsRejected` |
| Dupla veza | provera pod zaključavanjem kursa i `ON CONFLICT DO NOTHING` | `Duplicate_IsRejected_AndStoredOnce`, `Duplicate_IsReportedAsOutcome`, `SameLinkInOtherCourse_IsDuplicate_WithoutException` |
| Dva istovremena upisa naprave ciklus ili duplikat | `pg_advisory_xact_lock` po kursu, provera i upis u istoj transakciji | `ConcurrentOppositeLinks_OnlyOneIsAdded` (memorija i PostgreSQL), `ConcurrentSameLink_IsStoredOnce` |
| Neispravan unos obori zahtev (500) | `Create` i katalog vraćaju ishod, ne izuzetak | `InvalidInput_IsRejected_WithoutException`, `EmptyAssignmentId_ReturnsNothing_WithoutException` |
| Neispravan ID studenta obori listu ili otključa zadatak | `CompletionPolicy` vraća „nije urađeno“ (fail closed) | `InvalidStudentId_UnlocksNothing` (3 slučaja), `MissingAttemptSource_UnlocksNothing`, `NullAttempt_DoesNotCount` |
| Samoreferenca upisana mimo aplikacije | `ck_prerequisites_not_self` u bazi | `AssignmentCannotRequireItself`, `SelfReference_IsRejectedByDatabase` |
| Nepoznat zahtev tiho otključa | `Create` vraća `UnknownCompletionRequirement`, CHECK u bazi | `UnknownCompletionRequirement_IsRejected`, `UnknownCompletionRequirement_IsRejectedByDatabase` |
| Ubacivanje znakova kroz ID kursa | dozvoljen skup znakova, `\z` umesto `$` | `InvalidCourseId_IsRejected` (6 slučajeva) |
| Model promenjen bez migracije | poređenje modela i migracija | `Migrations_MatchTheModel` |
| Migracija ne radi na novoj instalaciji | migracija na potpuno praznoj bazi (Testcontainers) | `CleanDatabase_GetsAllMigrations`, `Migration_CreatesKeyAndCheckConstraints`, `Migration_CreatesIndexes`, `MigrationHistory_IsInOwnSchema`, `MigrationRunTwice_ChangesNothing` |

## Pokretanje i demonstracija

Sve komande se pokreću iz korena repozitorijuma.

1. Testovi ovog dela:

```bash
   dotnet test backend/Platform.AssignmentPrerequisites.Tests/Platform.AssignmentPrerequisites.Tests.csproj
```

   Integracioni testovi (`Category=Integration`):
    - Svi (`PostgresStoreIntegrationTests`, `PostgresStoreFailureIntegrationTests`, `CleanDatabaseMigrationTests`, `AssignmentPrerequisitesDatabaseTests`) sami pokreću privremeni PostgreSQL u Docker-u (Testcontainers), pa rade i u CI-ju. Potreban je pokrenut Docker.
    - Povezivanje sa API-jem: `MyAssignmentsPrerequisiteDatabaseTests` u `Platform.MyAssignments.Tests`.

2. Tabela u bazi:

```bash
   docker compose up -d db
   dotnet tool restore
   dotnet ef database update --project backend/Platform.AssignmentPrerequisites --startup-project backend/Platform.AssignmentPrerequisites --context AssignmentPrerequisitesDbContext
   docker compose exec -T db psql -U securitylab_bootstrap -d securitylab -c "\d assignment_prerequisites.prerequisites"
```

3. Baza odbija samoreferencu i kad se zaobiđe aplikacija (očekivana greška `ck_prerequisites_not_self`):

```bash
   docker compose exec -T db psql -U securitylab_bootstrap -d securitylab -c "INSERT INTO assignment_prerequisites.prerequisites (assignment_id, required_assignment_id, course_id, completion_requirement, created_by_id, created_at_utc) VALUES ('a0000000-0000-0000-0000-000000000001', 'a0000000-0000-0000-0000-000000000001', 'course-oib', 1, 'demo', now());"
```

4. API sa preduslovima u bazi (Development). Podrazumevano su preduslovi u memoriji; uz podešavanje ispod API pri pokretanju primeni migraciju, upiše razvojne preduslove (ponovno pokretanje ne pravi duplikate) i „Moji zadaci“ čita zaključanost iz PostgreSQL-a. U Git Bash-u:

```bash
   docker compose up -d db
   AssignmentPrerequisites__UseDatabase=true dotnet run --project backend/Platform.Api --launch-profile Platform.Api
```

   U logu: `ASN-07: baza preduslova je spremna`. Ako baza nije pokrenuta, u logu je upozorenje, a `GET /api/me/assignments` vraća kontrolisan 503. Provera u bazi:

```bash
   docker compose exec -T db psql -U securitylab_bootstrap -d securitylab -c "SELECT course_id, assignment_id, required_assignment_id FROM assignment_prerequisites.prerequisites;"
```

Connection string: `ConnectionStrings__Assignments`, a ako ga nema, `ConnectionStrings__Identity` iz `.env` (ista lokalna baza). Nova migracija posle promene modela:

```bash
dotnet ef migrations add <Naziv> --project backend/Platform.AssignmentPrerequisites --startup-project backend/Platform.AssignmentPrerequisites --context AssignmentPrerequisitesDbContext --output-dir Infrastructure/Persistence/Migrations
```

## Evidence of work

- KT1: grana `feature/ASN-07-prerequisite-model`, PR ka `feature/ASN-02-ASN-07`. Domenski model, pravilo „urađeno“, oba skladišta, migracija, testovi i ovaj dokument.
- KT2: ista grana `feature/ASN-07-prerequisite-model`, novi PR ka `feature/ASN-02-ASN-07`.
  - Result pattern umesto izuzetaka u domenu, katalogu i `CompletionPolicy`; bez `try`/`catch` u modulu.
  - Provera ciklusa i upis u jednoj transakciji sa zaključavanjem kursa.
  - `DevelopmentLockData` i `AssignmentLockServiceTests` (Tamara) prave veze preko `AssignmentPrerequisite.Create`.
  - Migracija na praznoj bazi (Testcontainers).
  - PostgreSQL skladište povezano u `Platform.Api` (`AssignmentPrerequisites__UseDatabase=true`): migracija i razvojni preduslovi pri pokretanju, bez `try`/`catch` (`CanConnectAsync`).
  - PostgreSQL integracioni testovi prebačeni na Testcontainers, pa se izvršavaju i u CI-ju.
- Run instructions: odeljak „Pokretanje i demonstracija“ iznad.
- Tests and results: jedinični testovi domena, pravila i kataloga (66) prolaze, kao i testovi prikaza „zaključano“; testovi EF modela, integracioni testovi nad PostgreSQL-om (uključujući istovremene upise) i migracija na praznoj bazi (Testcontainers).
- Referencijalni integritet: dok dodele nemaju tabelu u bazi, katalog proverava da oba zadatka postoje i pripadaju istom kursu (`AssignmentNotInCourse`); strani ključ se dodaje novom migracijom kad tabela dodela postoji.
- Next steps:
  - Stvarni `IAttemptOutcomeReader` kada neki tim preuzme ATT-06 i EVAL-04.
  - Zapis promene preduslova u centralni audit (API nastavnika postoji, promena za sada ide samo u log).
  - Strani ključ ka tabeli dodela kad je tim 15 napravi.

