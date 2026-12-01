# Komponenta projekta: LAB-03 model veze laboratorija–kurs

**Tim:** Tim 13

**Student:** Mihailo Vojinović / PR84-2021

**Zahtevi iz specifikacije:** LAB-03 (Ј) — vezivanje laboratorije za kurs; kriterijum: nije moguce otvoriti laboratoriju van dozvoljenog konteksta. Zajednicki zahtevi koje ovaj deo pokriva: SEC-01 (serverska autorizacija, IDOR), SEC-05 (validacija ulaza), ACC-04 (autorizacija nad konkretnim resursom), ACC-05 (podrazumevano odbijanje), OPS-07 (poruke o gresci bez tajni).

**Grana:** `feature/LAB-03-model-kursa`

**Dopuna čuvanja kursa (REV-05 integracija):** migracija `AddLaboratoryCourse`
u `Platform.LaboratoryPersistence` sada čuva `CourseId` kroz PostgreSQL adapter.
Stari redovi ostaju sa NULL kursom, koji se učitava kao `Guid.Empty` i odbija
pri otvaranju i kreiranju revizije. Uobičajene izmene ne menjaju vezu sa kursom.
Raniji opis zahteva za Tim 20 ispod ostaje zapis prvobitnog plana; detalji nove
migracije i administrativnog dopunjavanja starih podataka opisani su u
[REV-05 dokumentaciji](REV-05-use-cases-api.md). Zadržan je legacy `Rehydrate`
za bezbedno učitavanje starih podataka, bez automatske dodele kursa.

## Odgovornosti i granice

- **Procesi i scenariji:** nastavnik pravi laboratoriju na kursu na kome predaje (`POST /api/laboratories` sa `courseId`). Laboratorija ne moze da nastane bez kursa, a kurs se posle kreiranja ne menja.
- **Sta ovaj deo radi:**
  - `Laboratory.CourseId` (`Guid`, nepromenljiv; `Guid.Empty` se odbija u konstruktoru i u `Rehydrate`).
  - `LabCoursePolicy.DecideCreate(CourseRole)` — samo `Teacher` na tom kursu sme da kreira; svaki ishod ima stabilan kod (`CourseTeacher`, `NotCourseTeacher`).
  - `LaboratoryService.CreateAsync` pita `ICourseMembership` za ulogu pozivaoca bas na trazenom kursu.
  - `InMemoryLaboratoryRepository` cuva `CourseId`; `LaboratoryResponse` ga vraca.
  - Development podaci: dva demo kursa u `Program.cs`.
- **Sta ovaj deo NE radi:** ne proverava kontekst pri otvaranju laboratorije, ne menja PostgreSQL skladiste (Tim 20), ne menja frontend (vidi Otvorene stavke), ne upisuje dogadjaj u `Platform.Audit`.
- **Ugovori sa drugim delovima:**
  - `ICourseMembership` iz `Platform.LabVisibility.Contracts` (dogovoreno; privremeni ugovor dok ACC ne objavi clanstvo).
  - `ILaboratoryRepository` (LAB-01) — ugovor se ne menja, samo `Laboratory` nosi `CourseId`.
  - `IIdentityContext` / `IAccessDecision` (LAB-01) — prva provera po platformskoj ulozi ostaje u `AccessCheckFilter`.
- **Stanje implementacije:** kreiranje sa kursom je implementirano i pokriveno jedinicnim i HTTP testovima. PostgreSQL jos ne cuva `CourseId` (vidi Zahtev za Tim 20).

## Dijagram arhitekture

```mermaid
flowchart LR
  subgraph Klijent["Klijent (nepouzdan)"]
    FE["Frontend / curl"]
  end

  subgraph Api["Platform.Api — modul Laboratories"]
    ACC5["UseAccessControl (ACC-05)<br/>DelegatesToLegacyAuthorization"]
    F["AccessCheckFilter<br/>IIdentityContext + IAccessDecision<br/>(401 / 403 po ulozi)"]
    E["LaboratoriesEndpoints<br/>POST /api/laboratories<br/>(400 INVALID_BODY / INVALID_COURSE)"]
    S["LaboratoryService.CreateAsync<br/>kreiranje — Mihailo"]
    P["LabCoursePolicy<br/>CourseTeacher / NotCourseTeacher<br/>kreiranje — Mihailo"]
    E2["LaboratoriesEndpoints<br/>GET /api/laboratories/{id}<br/>(404 NOT_FOUND)"]
    S2["LaboratoryService.GetAsync<br/>otvaranje — Vojin"]
    P2["LabOpenPolicy<br/>CourseStudent / CourseTeacher<br/>NoCourse / NotCourseMember / NotOwner<br/>otvaranje — Vojin"]
    D["Laboratory (domen)<br/>CourseId obavezan"]
    R[["ILaboratoryRepository"]]
    IM["InMemoryLaboratoryRepository<br/>(Development)"]
    PG["PostgresLaboratoryRepository<br/>(Tim 20 adapter)"]
  end

  subgraph LV["Platform.LabVisibility"]
    CM[["ICourseMembership"]]
    ICM["InMemoryCourseMembership<br/>(DEV stub)"]
  end

  subgraph T20["Platform.LaboratoryPersistence (Tim 20)"]
    ST["ILaboratoryStore"]
    DB[("PostgreSQL: laboratories<br/>bez kolone CourseId")]
  end

  PA["Platform.Access<br/>katalog radnji i politike"]
  LOG[("Serverski log")]

  FE -->|"POST {title, courseId}<br/>X-Test-User"| ACC5 --> F --> E --> S
  S -->|"uloga na kursu"| CM --> ICM
  S --> P
  S --> D
  S --> R
  R --> IM
  R --> PG --> ST --> DB
  S -->|"akcija, kurs, korisnik, kod"| LOG
  LV -.->|"registruje radnje"| PA
  ACC5 -.-> PA

  FE -->|"GET /{id}<br/>X-Test-User"| ACC5
  F -->|"laboratory.read"| E2 --> S2
  S2 -->|"ucitaj laboratoriju po id"| R
  S2 -->|"uloga na CourseId iz sacuvane laboratorije"| CM
  S2 --> P2
  S2 -->|"akcija, laboratorija, kurs, korisnik, kod"| LOG

  classDef mihailo stroke:#2f6fb3,stroke-width:2px
  classDef vojin stroke:#c2410c,stroke-width:2px,stroke-dasharray:4 3
  class S,P mihailo
  class E2,S2,P2 vojin
```

Oznake: puni plavi okvir je kreiranje (Mihailo), isprekidani narandzasti okvir je otvaranje (Vojin). Ostali cvorovi su zajednicki ili pripadaju drugim timovima.

- `LaboratoryService` zavisi samo od ugovora (`ICourseMembership`, `ILaboratoryRepository`), ne od tehnickih adaptera.
- `LabCoursePolicy` nema zavisnosti: ulaz je uloga, izlaz je odluka sa kodom. Zato se testira bez HTTP-a i bez skladista.
- Kada ACC objavi pravi ugovor za clanstvo, menja se samo registracija `ICourseMembership`; servis i politika ostaju isti.

## DFD: kreiranje laboratorije na kursu

```mermaid
flowchart LR
  N(["Nastavnik"])

  subgraph TB1["Granica poverenja: klijent → server (HTTP)"]
    direction LR
    P1["P1 Identitet i uloga<br/>AccessCheckFilter"]
    P2["P2 Citanje i validacija tela<br/>JSON, ≤ 4 KB, courseId ≠ Empty"]
    P3["P3 Uloga na kursu<br/>ICourseMembership + LabCoursePolicy"]
    P4["P4 Kreiranje i cuvanje<br/>Laboratory + ILaboratoryRepository"]
  end

  D1[("D1 Clanstvo na kursu")]
  D2[("D2 Laboratorije<br/>Id, CourseId, Title, CreatedBy")]
  D3[("D3 Serverski log")]
  D4[("D4 Audit (AUD-01)<br/>access.denied")]

  N -->|"title, courseId, X-Test-User"| P1
  P1 -->|"401 / 403"| N
  P1 -->|"potvrden pozivalac"| P2
  P2 -->|"400 INVALID_BODY / INVALID_COURSE"| N
  P2 -->|"courseId, title"| P3
  P3 -->|"(courseId, userId)"| D1
  D1 -->|"CourseRole"| P3
  P3 -->|"403 Access denied (isti za svaki razlog)"| N
  P3 -->|"kod odbijanja"| D3
  P3 -->|"laboratory.create, courseId, lab03.kod"| D4
  P3 -->|"dozvoljeno"| P4
  P4 -->|"nova laboratorija"| D2
  P4 -->|"kod CourseTeacher"| D3
  P4 -->|"201 + LaboratoryResponse sa courseId"| N
```

Pretpostavke na granici (koje mogu biti pogresne):

- `courseId` dolazi od klijenta i nije pouzdan: server ga ne prihvata dok ne proveri ulogu bas na tom kursu (P3).
- Identitet u Development rezimu dolazi iz `X-Test-User` zaglavlja (fake). Van Development rezima niko nije prepoznat (`AnonymousIdentityContext`), pa se zahtev odbija pre P2.
- D1 je u Development rezimu stub u memoriji; tacnost clanstva zavisi od ACC modula.

### Sekvenca POST zahteva

```mermaid
sequenceDiagram
  actor N as Nastavnik
  participant F as AccessCheckFilter
  participant E as Endpoint
  participant S as LaboratoryService
  participant M as ICourseMembership
  participant P as LabCoursePolicy
  participant R as ILaboratoryRepository

  N->>F: POST /api/laboratories {title, courseId}
  F-->>N: 401 / 403 ako uloga nije Teacher
  F->>E: dozvoljeno
  E-->>N: 400 INVALID_BODY ako telo nije ispravan JSON
  E->>S: CreateAsync(courseId, title, caller)
  S-->>E: InvalidCourse ako courseId nedostaje ili je Guid.Empty
  S->>M: GetRoleAsync(courseId, callerId)
  M-->>S: CourseRole
  S->>P: DecideCreate(role)
  P-->>S: odluka + kod
  S-->>E: Forbidden ako nije nastavnik (kod u log)
  S->>R: AddAsync(laboratory)
  S-->>E: Ok(laboratory)
  E-->>N: 201 Created + courseId
```

## Provera konteksta pri otvaranju (Vojin)

**Student:** Vojin Jovanović / PR 156/2021

**Grana:** `feature/LAB-03-provera-konteksta`

### Odgovornost

- `LaboratoryService.GetAsync` posle ucitavanja laboratorije pita `ICourseMembership` za ulogu pozivaoca na `laboratory.CourseId` i odluku prepusta `LabOpenPolicy.DecideOpen`.
- Odbijanje vraca isti `404 NOT_FOUND` kao nepostojeca laboratorija. Razlog se pise samo u serverski log: `action`, `laboratoryId`, `courseId`, `callerId`, `reason`.
- Nije menjano: lista laboratorija, `Platform.Access` i Mihailov deo (kreiranje). U KT2 su dopunjeni `FakeAccessDecision` i `RenameAsync` (vidi ispod).

Pravila `LabOpenPolicy.DecideOpen(courseId, roleOnCourse, isCreator, isPublished)`, redom; podrazumevano odbijanje:

| Uslov | Odluka | Kod |
| --- | --- | --- |
| laboratorija nema kurs (`Guid.Empty`) | odbij | `NoCourse` |
| student na kursu, laboratorija objavljena | dozvoli | `CourseStudent` |
| student na kursu, laboratorija nije objavljena (nacrt, LAB-04) | odbij | `StudentDraft` |
| nastavnik na kursu i autor laboratorije (i nacrt) | dozvoli | `CourseTeacher` |
| nastavnik na kursu, ali nije autor | odbij | `NotOwner` (pravilo vlasnistva iz LAB-01) |
| nije clan kursa / nepoznata uloga | odbij | `NotCourseMember` |

Vlasnistvo iz LAB-01 (nastavnik vidi samo svoje laboratorije) vazi samo za nastavnike na kursu; studenti nikad nisu autori, pa za njih odlucuje upis na kurs i objavljenost. Autor koji vise nije clan kursa gubi pristup svojoj laboratoriji.

### KT2: student kursa otvara objavljenu laboratoriju

- Student upisan na kurs sada otvara **objavljenu** laboratoriju svog kursa kroz pravi API (`GET /api/laboratories/{id}`, 200). Nacrt mu se ne otvara: dobija isti 404 kao za nepostojecu laboratoriju (`StudentDraft` samo u logu).
- **Objavljena** = laboratorija nije `LabStatus.Archived`, a `ILabPublicContentReader` (LabVisibility, isti izvor kao katalog LAB-02, LAB-06 i studentski prikaz AUT-04) vraca sadrzaj sa `content.LabId == laboratory.Id`, `State == Published` **i** `content.CourseId == laboratory.CourseId` (ista provera kao u `CompetencyLinkService`, PRG-04). Sadrzaj sa drugog kursa ili druge laboratorije i povucen (`Archived`) sadrzaj ne otvaraju laboratoriju. Citac je obavezna zavisnost servisa i pita se samo za studenta kursa.
- `FakeAccessDecision` (zamena za ACC) sada daje `laboratory.read` i ulozi `Student`; uloga je samo prvi uslov, a kurs, objavljenost i vlasnistvo odlucuje `LaboratoryService`. `laboratory.rename` ostaje samo za nastavnika.
- **Odlucuje uloga na kursu** (specifikacija, pogl. 2): korisnik koji je na kursu nastavnik i autor otvara svoj nacrt i kad salje platformsku ulogu `Student`.
- Pretraga (LAB-05) se ne menja: za platformskog studenta i dalje ne vraca laboratorije, a `isPublished` joj je za sada `false` (vidi KT2 stavke).

### KT2: preimenovanje samo za nastavnika kursa koji je autor

`RenameAsync` vise ne koristi `LaboratoryVisibility.IsVisibleTo` (samo autor), vec `LabRenamePolicy.DecideRename(courseId, roleOnCourse, isCreator)`. Uloga se cita preko `ICourseMembership` za `laboratory.CourseId` iz sacuvane laboratorije, nikad iz zahteva. Odbijanje vraca isti 404 kao nepostojeca laboratorija; razlog ide samo u serverski log (`Laboratory rename denied: action=... laboratoryId=... courseId=... by=... reason=...`). Provera pristupa je pre validacije naslova.

| Uslov | Odluka | Kod |
| --- | --- | --- |
| laboratorija nema kurs (`Guid.Empty`) | odbij | `NoCourse` |
| uloga na kursu nije `Teacher` (student, nije clan, nepoznata uloga) | odbij | `NotCourseTeacher` |
| nastavnik na kursu, ali nije autor | odbij | `NotOwner` |
| nastavnik na kursu i autor | dozvoli | `CourseTeacher` |

Posledica: autor koji vise nije nastavnik na kursu ne moze da preimenuje svoju laboratoriju, a laboratorija bez kursa se ne menja ni autoru. Platformski `Student` i dalje dobija 403 iz globalne provere (`FakeAccessDecision`, `laboratory.rename` samo za `Teacher`); LAB-03 pravilo vidi korisnik koji globalnu proveru prolazi (npr. platformski `Teacher` koji je na kursu student dobija 404). `LaboratoryVisibility.cs` (LAB-05) nije menjan i posle ove izmene ga vise niko ne koristi.

Testovi: `LabRenamePolicyTests` (svaki kod); servisni `Rename_WhenCourseTeacherIsAuthor_SavesNewTitle`, `Rename_WhenStudentOnCourse_...`, `Rename_WhenCourseTeacherIsNotAuthor_...`, `Rename_WhenNotCourseMember_...`, `Rename_WhenAuthorLeftCourse_...`, `Rename_WhenCallerIsAnonymous_ReturnsUnauthenticated`, `Rename_WhenLaboratoryHasNoCourse_ReturnsNotFoundEvenToAuthor`, `Rename_WhenLaboratoryDoesNotExist_ReturnsNotFound`; HTTP `PatchLabTitle_WhenCourseTeacherIsNotAuthor_Returns404SameAsMissingAndKeepsTitle`, `PatchLabTitle_WhenTeacherRoleUserIsStudentOnCourse_Returns404AndKeepsTitle`, `PatchLabTitle_WhenAuthorLeftCourse_Returns404AndKeepsTitle`, `PatchLabTitle_WhenAnonymous_Returns401AndKeepsTitle`, uz postojece `PatchLabTitle_WhenTeacherRenamesLab_UpdatesTitleAndKeepsSameId`, `PatchLabTitle_WhenAnotherTeacherRenames_Returns404AndKeepsTitle`, `PatchLabTitle_WhenLabDoesNotExist_Returns404` i `PatchLabTitle_WhenStudentRenames_Returns403AndKeepsTitle`.

**Lista (`GET /api/laboratories/`, `laboratory.list`) nije menjana:** uvek vraca praznu listu, pa ne otkriva laboratorije van kursa. Lista filtrirana po kursu vec postoji kao LAB-05 pretraga (`GET /search`, `LaboratorySearchService`, koristi `LabOpenPolicy`); prava lista bi dupla pretragu ili menjala LAB-05 kod.

### KT2: Audit odbijanja (Mihailo Vojinović)

**Student:** Mihailo Vojinović / PR84-2021

Kad LAB-03 pravilo odbije pristup, odluka se pored serverskog loga upisuje i u centralni audit (AUD-01) kroz `IAuditWriter`, kao `access.denied` dogadjaj. Pokrivena su tri odbijanja: kreiranje (`LabCoursePolicy`), otvaranje (`LabOpenPolicy`) i preimenovanje (`LabRenamePolicy`). Kod je u `ILabAccessAudit` / `AuditLabAccessAudit`; politike nisu menjane.

| Polje | Vrednost |
| --- | --- |
| tip / ishod | `access.denied` / `Denied` |
| `action` | `laboratory.create`, `laboratory.read` ili `laboratory.rename` |
| `denialReason` | `policy_denied` |
| `policyId` | `lab03.<kod>`, npr. `lab03.not_course_member`, `lab03.student_draft`, `lab03.not_owner`, `lab03.not_course_teacher`, `lab03.no_course` |
| `policyVersion` | `v1` |
| kurs | `CourseId` laboratorije (za kreiranje: kurs iz zahteva, posle provere); prazan kurs se ne salje |

- U audit ne idu naslov, sadrzaj ni licni podaci. Odgovor korisniku je isti kao ranije (403 za kreiranje, 404 za otvaranje i preimenovanje); kod razloga je samo u auditu i logu.
- Result pattern, bez izuzetaka: `IAuditWriter` po ugovoru (CONTRACTS.md) ne baca za ocekivane greske, nego vraca `AuditWriteResult`. Sve osim `Recorded` (`Rejected`, `Unavailable`) je samo tehnicki alarm u log bez sadrzaja, a odbijanje ostaje isto. Upis se poziva sa `CancellationToken.None` (obaveza proizvodjaca 3: odluka je vec doneta, otkazan HTTP zahtev ne gubi zapis), pa writer nema razlog da baca `OperationCanceledException`.
- Upis nema sopstveni rok: spor Audit (npr. baza koja ne odgovara) moze da uspori odgovor na **odbijanje** do roka same baze; dozvoljeni zahtevi nisu pogodjeni jer se audit pise samo za odbijanja.
- Audit se ne pise za odbijanja koja nisu odluka LAB-03 politike (neprijavljen korisnik, nepostojeca laboratorija, neispravan unos).

**Ograničenja:**

- **Akter i vreme** odredjuje Audit iz serverskog konteksta: akter iz IDN sesije (`ServerAuditContextProvider`), vreme iz Audit-ovog `TimeProvider`-a. Draft ih namerno nema. U Development rezimu sa `X-Test-User` (bez IDN sesije) akter je `Anonymous`; zadavanje aktera preko `ITrustedAuditWriter` iz zaglavlja bi krsilo ugovor Audit-a.
- **ID laboratorije** nije u auditu: `access.denied` nema polje za njega, a `Platform.Audit` ne menjamo. Audit zapis i serverski log (`Laboratory ... denied: ... laboratoryId=... reason=...`) povezuju se preko **correlation ID-a**: isti ID je u auditu (iz `CorrelationMiddleware`) i u log scope-u tog zahteva.

Testovi: `AuditLabAccessAuditTests` (sadrzaj draft-a, prevod koda, upis bez otkazivanja, alarm za `Rejected` i `Unavailable` i bez alarma za `Recorded`, draft prihvata pravi Audit katalog), servisni `Audit_*` u `LaboratoryServiceTests` (tri odbijanja sa tacnim kodom, dozvoljene akcije bez dogadjaja, neuspeh audita ne menja odgovor) i HTTP `Audit_*` u `LaboratoriesHttpTests` (dogadjaj upisan, status i telo isti, kod razloga nije u odgovoru).

### DFD: otvaranje laboratorije

```mermaid
flowchart LR
  A(["Student / Nastavnik"])

  subgraph TB["Granica poverenja: klijent → API (HTTP)"]
    direction LR
    P1["P1 API ruta<br/>GET /api/laboratories/{id}<br/>id mora biti Guid"]
    P2["P2 Provera pristupa<br/>AccessCheckFilter: laboratory.read"]
    P3["P3 LaboratoryService.GetAsync<br/>ucitavanje laboratorije"]
    P4["P4 Provera kursa<br/>ICourseMembership + LabOpenPolicy"]
  end

  D1[("D1 Laboratorije<br/>Id, CourseId, CreatedBy")]
  D2[("D2 Clanstvo na kursu")]
  D3[("D3 Serverski log<br/>sa ID-em laboratorije")]
  D4[("D4 Audit (AUD-01)<br/>access.denied")]

  A -->|"id, X-Test-User"| P1
  P1 -->|"404 ako id nije Guid"| A
  P1 -->|"id"| P2
  P2 -->|"401 / 403 po globalnoj ulozi"| A
  P2 -->|"potvrden pozivalac, id"| P3
  P3 -->|"id"| D1
  D1 -->|"laboratorija ili nista"| P3
  P3 -->|"404 ako ne postoji"| A
  P3 -->|"CourseId i CreatedBy iz sacuvane laboratorije"| P4
  P4 -->|"(CourseId, userId)"| D2
  D2 -->|"CourseRole"| P4
  P4 -->|"kod odbijanja"| D3
  P4 -->|"laboratory.read / rename, courseId, lab03.kod"| D4
  P4 -->|"404 NOT_FOUND, isto kao nepostojeca"| A
  P4 -->|"200 LaboratoryResponse"| A
```

Pretpostavke na granici: jedini ulaz od klijenta je `id` iz putanje (i identitet iz `X-Test-User` u Development rezimu). Kurs i autor nikad ne dolaze iz zahteva, vec iz D1. D2 je u Development rezimu stub u memoriji.

### Zasto 404, a ne 403

403 bi potvrdio da laboratorija sa tim ID-em postoji, pa bi korisnik van kursa mogao da proverava (nabraja) tudje ID-eve. Zato odbijanje vraca isti status i isto telo kao nepostojeca laboratorija (isti `LabResult.NotFound`), a pravi razlog vidi samo server u logu. Isto pravilo LAB-01 vec koristi za tudju laboratoriju.

### Zasto se kurs uzima iz sacuvane laboratorije

Kurs iz zahteva bi kontrolisao klijent: korisnik bi poslao kurs na kome jeste clan i tako otvorio laboratoriju sa drugog kursa (IDOR). GET ruta zato i nema `courseId`; provera uvek koristi `laboratory.CourseId` iz skladista.

### Prazan `CourseId`

Laboratorija ucitana kroz privremeni `Rehydrate` bez kursa (PostgreSQL pre migracije Tima 20) ima `CourseId = Guid.Empty`. Takvu laboratoriju ne otvara niko, ni autor (`NoCourse`), a clanstvo se za nju uopste ne pita. Posledica: dok Tim 20 ne doda kolonu, u PostgreSQL rezimu se ne otvara nijedna laboratorija (fail-closed).

### Globalna provera i studenti

KT1: `FakeAccessDecision` je davao `laboratory.read` samo platformskoj ulozi `Teacher`, pa je student preko HTTP-a dobijao `403` pre `GetAsync`. KT2: `laboratory.read` je dozvoljen i studentu, pa student stize do `GetAsync`, gde odlucuju kurs i objavljenost; studentski slucajevi su sada pokriveni i HTTP testovima. `Platform.Access` nije menjan.

### Test scenariji (format iz specifikacije 8.1)

| Requirement ID | Preduslov | Akcija | Ocekivano | Dokaz (test) |
| --- | --- | --- | --- | --- |
| LAB-03 | ana je studentkinja na kursu laboratorije | `GetAsync` | Ok, ista laboratorija | `Open_WhenStudentEnrolledOnCourse_ReturnsLaboratory` |
| LAB-03 | marko je nastavnik kursa i autor | `GetAsync` / `GET /{id}` | Ok / 200 sa `courseId` | `Open_WhenCourseTeacherIsCreator_ReturnsLaboratory`, `GetLabById_WhenCourseTeacherOpens_Returns200WithCourse` |
| LAB-03, SEC-01 | mila nije ni na jednom kursu, zna ID | `GetAsync` | NotFound, bez laboratorije | `Open_WhenStudentIsNotOnAnyCourse_ReturnsNotFoundEvenWithKnownId` |
| LAB-03, SEC-01 | luka je student na drugom kursu | `GetAsync` | NotFound | `Open_WhenStudentEnrolledOnOtherCourse_ReturnsNotFound` |
| LAB-03 | neprijavljen korisnik | `GetAsync` / `GET /{id}` | Unauthenticated / 401 | `Open_WhenCallerIsAnonymous_ReturnsUnauthenticated`, `GetLabById_WhenAnonymous_Returns401` (LAB-01) |
| LAB-03, SEC-01 | jelena je nastavnica drugog kursa | `GET /{id}` tudje i nepostojece laboratorije | isti 404, isto telo, bez naslova, ID-a i kursa | `GetLabById_WhenTeacherOfOtherCourseOpens_Returns404SameAsMissing`, `Open_ForeignAndMissingLaboratory_GiveSameResult` |
| LAB-03 | laboratorija bez kursa (`Rehydrate` bez kursa) | `GetAsync` od strane autora | NotFound | `Open_WhenLaboratoryHasNoCourse_ReturnsNotFoundEvenToCreator` |
| LAB-03 | — | `DecideOpen` za svaki ishod | kodovi `CourseStudent`, `StudentDraft`, `CourseTeacher`, `NotOwner`, `NotCourseMember`, `NoCourse`; nepoznata uloga odbijena | `LabOpenPolicyTests` |
| LAB-03 (KT2) | ana je studentkinja kursa, laboratorija objavljena | `GET /{id}` | 200 | `GetLabById_WhenCourseStudentOpensPublishedLab_Returns200` |
| LAB-03, LAB-04 (KT2) | ana je studentkinja kursa, laboratorija je nacrt | `GET /{id}` / `GetAsync` | 404 identican nepostojecoj (status i telo) | `GetLabById_WhenStudentReadsDraft_Returns404SameAsMissing`, `Open_WhenStudentEnrolledAndLaboratoryIsDraft_ReturnsNotFound` |
| LAB-03, SEC-01 (KT2) | luka je student drugog kursa, laboratorija objavljena | `GET /{id}` / `GetAsync` | 404 identican nepostojecoj | `GetLabById_WhenStudentOfOtherCourseOpensPublishedLab_Returns404SameAsMissing`, `Open_WhenStudentOfOtherCourseAndLaboratoryIsPublished_ReturnsNotFound` |
| LAB-03 (KT2) | objavljen sadrzaj pripada drugom kursu | `GetAsync` | NotFound | `Open_WhenPublishedContentBelongsToOtherCourse_ReturnsNotFound` |
| LAB-03 (KT2) | neprijavljen korisnik, laboratorija objavljena | `GET /{id}` | 401 | `GetLabById_WhenStudentIsAnonymous_Returns401` |
| LAB-03 (KT2) | marko je nastavnik kursa i autor, nacrt | `GET /{id}` / `GetAsync` | 200 / Ok | `GetLabById_WhenTeacherAuthorOpensDraft_Returns200`, `Open_WhenCourseTeacherIsCreator_OpensDraft` |
| LAB-03 (KT2) | marko je na kursu nastavnik i autor, salje platformsku ulogu `Student` | `GET /{id}` | 200 (odlucuje uloga na kursu) | `GetLabById_WhenCourseTeacherAuthorUsesStudentPlatformRole_OpensOwnDraft` |
| LAB-03 (review #304) | ana je studentkinja kursa, javni sadrzaj je `Archived` | `GET /{id}` / `GetAsync` | 404 identican nepostojecoj | `GetLabById_WhenCourseStudentOpensArchivedContent_Returns404SameAsMissing`, `Open_WhenStudentEnrolledAndContentIsArchived_ReturnsNotFound` |
| LAB-03 (review #304) | laboratorija je `LabStatus.Archived`, javni sadrzaj `Published` | `GetAsync` | NotFound | `Open_WhenLaboratoryIsArchivedButContentIsPublished_ReturnsNotFound` |
| LAB-03 (review #304) | citac vraca sadrzaj druge laboratorije (`content.LabId` razlicit) | `GetAsync` | NotFound | `Open_WhenPublishedContentIsForAnotherLaboratory_ReturnsNotFound` |

Rezultat: `Laboratories.Tests` 150/150 prolazi (2026-11-06, grana `feature/LAB-03-provera-konteksta`). Kontrolna provera: sa starim `GetAsync` (samo vlasnistvo) padaju `Open_WhenStudentEnrolledOnCourse_ReturnsLaboratory` i `Open_WhenLaboratoryHasNoCourse_ReturnsNotFoundEvenToCreator`; negativni testovi prolaze i sa starim pravilom jer je ono strozije, pa cuvaju granicu od buduceg popustanja.

### Demonstracija

Tok preko HTTP-a demonstrira se na nastavniku koji nije nastavnik kursa laboratorije: prolazi globalnu proveru (`Teacher`), a LAB-03 provera ga odbija sa 404. KT2: studentski slucajevi (objavljena 200, nacrt i drugi kurs 404) demonstriraju se HTTP testovima: `dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~GetLabById_"`.

```powershell
# 1) nastavnik 1111 pravi laboratoriju na kursu aaaa -> 201, zapamtiti "id"
curl.exe -i -X POST http://localhost:5080/api/laboratories `
  -H "Content-Type: application/json" `
  -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher" `
  -d '{\"title\":\"Kontrola pristupa\",\"courseId\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"}'

# 2) isti nastavnik otvara -> 200
curl.exe -i http://localhost:5080/api/laboratories/<ID> `
  -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher"

# 3) korisnik 3333 sa ulogom Teacher (nije clan kursa aaaa) -> 404
curl.exe -i http://localhost:5080/api/laboratories/<ID> `
  -H "X-Test-User: 33333333-3333-3333-3333-333333333333:Teacher"

# 4) isti korisnik, nepostojeci ID -> isti 404 i isto telo kao u koraku 3
curl.exe -i http://localhost:5080/api/laboratories/00000000-0000-0000-0000-000000000001 `
  -H "X-Test-User: 33333333-3333-3333-3333-333333333333:Teacher"

# 5) studentski slucajevi i politika kroz testove
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~LaboratoryServiceTests.Open_|FullyQualifiedName~LabOpenPolicyTests"
```

U Development podacima nema nastavnika drugog kursa, pa se u koracima 3 i 4 koristi korisnik 3333 sa platformskom ulogom `Teacher` (na kursu `bbbb` je student, na `aaaa` nije clan). Tacan scenario "nastavnik drugog kursa" pokriva HTTP test `GetLabById_WhenTeacherOfOtherCourseOpens_Returns404SameAsMissing`.

### Sta ostaje za KT2

- **ACC: `laboratory.read` za studente.** Uradjeno u KT2 preko `FakeAccessDecision`; kad ACC objavi pravu odluku po kursu, ona zamenjuje fake, a provera u `GetAsync` ostaje.
- **LAB-04 (nacrt):** reseno u KT2 za `GET /{id}`: student kursa otvara samo objavljenu laboratoriju (`StudentDraft` za nacrt).
- **Ogranicenje: izvor objavljenosti (zavisnost REV / AUT tima, review #304).** `IsPublishedAsync` cita javni sadrzaj LabVisibility modula (`lab_public_content`), koji trenutno puni samo demo seed. Objava preko REV (odobrena revizija) ne azurira LabVisibility, pa student za **stvarno objavljenu** laboratoriju i dalje dobija 404. Potreban je jedan izvor istine za objavljenost, ili da objava u REV azurira LabVisibility; dogovor sa REV i AUT timom.
- **Rizik LAB-09 (`CreatedBy` u odgovoru):** student koji otvori objavljenu laboratoriju dobija isti `LaboratoryResponse` kao nastavnik, ukljucujuci `CreatedBy` (ID autora). Studentski prikaz treba da sadrzi samo dozvoljene metapodatke (LAB-09 / AUT-04, `GetStudentLabView`); dogovoriti poseban studentski odgovor ili preusmerenje na studentski prikaz.
- **Pretraga (LAB-05):** povezati `ILabPublicContentReader` sa pretragom, da student kursa vidi objavljene laboratorije svog kursa (sada `isPublished: false` i platformski student ne vidi nista, isto kao pre). Dogovor sa Milijom, ukljucujuci da li pretraga prelazi na ulogu po kursu.
- **`RenameAsync`:** uradjeno u KT2 (`LabRenamePolicy`, vidi "KT2: preimenovanje samo za nastavnika kursa koji je autor").
- **Lista (`GET /`):** i dalje vraca praznu listu (namerno nije menjana u KT2). Ako se implementira, mora da filtrira po istoj politici kao pretraga (LAB-05: rezultati postuju prava pristupa korisnika); dogovor sa Milijom.
- **PostgreSQL:** dok Tim 20 ne doda kolonu `CourseId`, sve laboratorije iz baze su bez kursa i ne otvaraju se nikome (vidi Prazan `CourseId`).
- **Audit:** kodovi odbijanja idu u serverski log; za `Platform.Audit` vazi isti predlog kao za kreiranje (Otvorene stavke).
- **Status upisa i stanje kursa:** `ICourseMembership` vraca samo ulogu; ispisan student (ACC-15) ili arhiviran kurs (ACC-02) zavise od ACC ugovora.
- **Preostali rizik:** clanstvo se pita samo za postojecu laboratoriju, pa se odgovori za postojecu i nepostojecu mogu neznatno razlikovati po vremenu. Za stub u memoriji to je zanemarljivo; proveriti kad clanstvo bude u bazi.

### Fajlovi (otvaranje)

- `backend/Platform.Api/Modules/Laboratories/Application/LabOpenPolicy.cs` (nov)
- `backend/Platform.Api/Modules/Laboratories/Application/LaboratoryService.cs` (samo `GetAsync`)
- `backend/Laboratories.Tests/LabOpenPolicyTests.cs` (nov)
- `backend/Laboratories.Tests/LaboratoryServiceTests.cs`, `LaboratoriesHttpTests.cs` (nove sekcije, postojeci testovi nisu menjani)

## Rute i centralni ACC-05 middleware (issue #185)

Svaka ruta modula ima tacno jedan `RequireAccess` (ACC-05) i, kao i ranije, `RequireLabAccess` sa istom radnjom. `DelegatesToLegacyAuthorization()` je uklonjen sa grupe ruta (to je bila oznaka, ne provera; ACC-05 je odbija). `Platform.Access` nije menjan.

| Ruta (i alias `/api/labs`) | Radnja | Scope / resurs | Politika |
| --- | --- | --- | --- |
| `GET /api/laboratories/` | `laboratory.list` | Authenticated / — | `LaboratoryAccessPolicy` |
| `POST /api/laboratories/` | `laboratory.create` | Authenticated / — | `LaboratoryAccessPolicy` |
| `GET /api/laboratories/{id}` | `laboratory.read` | Authenticated / — | `LaboratoryAccessPolicy` |
| `PATCH /api/laboratories/{id}/title` | `laboratory.rename` | Authenticated / — | `LaboratoryAccessPolicy` |

- `LaboratoryAccessPolicy` ponavlja postojecu LAB proveru: pita isti `IAccessDecision` koji koristi `RequireLabAccess` (`FakeAccessDecision` u Development-u, `DenyAllAccessDecision` van njega). Centralna odluka zato ne olabavljuje pravila: student i dalje ne kreira, ne cita i ne preimenuje laboratorije preko HTTP-a.
- `LaboratorySubjectProvider` daje centralnom middleware-u subjekat iz istog identiteta modula (`IIdentityContext`: `X-Test-User` u Development-u, niko van njega). Vazi samo za rute ciji je `RequireAccess` jedna od cetiri `laboratory.*` radnje (po metapodatku rute, ne po putanji); ostale rute, i LabVisibility rute pod `/api/labs`, idu originalnom provajderu.
- Radnje, politika i dekorator se registruju u `AddLaboratories()`, bez izmena `Program.cs`. Na grani ACC-05 `AddLaboratories()` se poziva pre `AddAccessControl()`.

Redosled provera za jedan zahtev:

```mermaid
flowchart LR
  R["Zahtev"] --> M["AccessControlMiddleware (ACC-05)<br/>LaboratorySubjectProvider → DefaultDenyAccessDecision<br/>→ LaboratoryAccessPolicy → IAccessDecision modula"]
  M -->|"401 bez identiteta / 403 bez dozvole"| X["Odbijeno"]
  M --> F["RequireLabAccess<br/>(ista provera, ostaje)"]
  F --> B["Citanje tela (400)"]
  B --> S["LaboratoryService<br/>LabCoursePolicy (kreiranje), LabOpenPolicy + vlasnistvo (citanje), vlasnistvo (preimenovanje)"]
```

Ishodi su isti kao pre: bez identiteta 401, student na create/read/rename 403, student na listu 200, van Development-a 401. Telo 401/403 sada pise ACC-05 middleware (`ProblemDetails` sa `correlationId`), bez podataka o laboratoriji. Testovi: `LaboratoriesAccessTests` (metapodaci svake rute, 401/403 kroz centralni middleware, politika i dekorator); svi postojeci `Laboratories.Tests` prolaze bez izmene ocekivanih ishoda.

## Bezbednosni zahtevi

- **Provere na serveru:** dve provere, redom:
  1. `AccessCheckFilter`: platformska uloga `Teacher` za `laboratory.create`.
  2. `LaboratoryService`: uloga na trazenom kursu kroz `ICourseMembership` i `LabCoursePolicy`.
  Provera kursa je pre provere naslova, pa ko nije nastavnik ne dobija ni gresku validacije naslova.
- **Validacija ulaza:** `courseId` je obavezan; nedostaje ili `Guid.Empty` daje `400 INVALID_COURSE`. Neispravan Guid u JSON-u daje `400 INVALID_BODY` (postojece citanje tela iz LAB-01). Domen dodatno odbija `Guid.Empty` (`ArgumentException`), pa laboratorija bez kursa ne moze nastati ni zaobilazenjem servisa.
- **Mass assignment:** `RenameLaboratoryRequest` nema `CourseId`, a `UpdateAsync` ne menja kurs; laboratorija se ne moze premestiti na drugi kurs.
- **Osetljivi podaci:** odbijanje vraca isti `403 Access denied` za nepostojeci kurs, kurs na kome korisnik nije clan i kurs na kome je student. Odgovor ne sadrzi ID kursa ni ulogu. Razlog (`NotCourseTeacher`) se pise samo u serverski log, uz radnju, kurs i korisnika; bez tajni.
- **Negativni scenariji:** vidi tabele ispod.

### Pretnja → kontrola → test → dokaz

| Pretnja | Kontrola | Test |
| --- | --- | --- |
| Nastavnik menja `courseId` u telu i pravi laboratoriju na tudjem kursu (IDOR) | Uloga se proverava bas na trazenom kursu | `PostLabs_WhenTeacherSwapsCourseId_Returns403AndStoresNothing`, `Create_WhenTeacherUsesCourseNotTaught_ReturnsForbiddenAndStoresNothing` |
| Nastavnik koji nije clan kursa pravi laboratoriju | Podrazumevano odbijanje u `LabCoursePolicy` | `PostLabs_WhenTeacherIsNotMemberOfCourse_Returns403AndStoresNothing`, `DecideCreate_WhenNotTeacherOnCourse_Denies` |
| Oslanjanje samo na globalnu ulogu (nastavnik na platformi, student na kursu) | Odlucuje uloga na kursu | `Create_WhenCallerIsStudentOnCourse_ReturnsForbiddenEvenWithTeacherPlatformRole` |
| Student pravi laboratoriju | Filter po ulozi + politika kursa | `PostLabs_WhenStudentCreates_Returns403AndStoresNothing` |
| Nabrajanje kurseva preko razlicitih odgovora | Isti 403 za svaki razlog | `PostLabs_DenialIsSameForExistingAndUnknownCourse` |
| Laboratorija van kursa (van dozvoljenog konteksta) | `courseId` obavezan u API-ju i domenu | `PostLabs_WithoutCourse_Returns400AndStoresNothing`, `Create_WithEmptyCourse_Throws`, `Rehydrate_WithEmptyCourse_Throws` |
| Premestanje laboratorije na drugi kurs kroz PATCH | Ugovor bez `CourseId`, kurs nepromenljiv | `PatchLabTitle_CannotChangeIdCreatorOrCourseThroughBody`, `Rename_KeepsCourse` |
| Nepoznata uloga daje pristup | Podrazumevano odbijanje | `DecideCreate_WithUnknownRole_DeniesByDefault` |

Preostali rizik: dok Tim 20 ne doda kolonu, PostgreSQL ne cuva `CourseId` (vidi ispod); clanstvo je DEV stub; nema dogadjaja u `Platform.Audit`.

### Test scenariji (format iz specifikacije 8.1)

| Requirement ID | Preduslov | Akcija | Ocekivano | Dokaz (test) |
| --- | --- | --- | --- | --- |
| LAB-03 | marko je nastavnik na kursu C | POST sa `courseId = C` | 201, `courseId = C` u odgovoru i skladistu | `PostLabs_WhenTeacherCreatesOnOwnCourse_Returns201WithCourse`, `Create_WhenCallerTeachesCourse_StoresCourse` |
| LAB-03 | nastavnik | POST bez `courseId` / sa `Guid.Empty` | 400 `INVALID_COURSE`, nista sacuvano | `PostLabs_WithoutCourse_Returns400AndStoresNothing`, `Create_WithoutCourse_ReturnsInvalidCourseAndStoresNothing` |
| LAB-03 | jelena (Teacher) nije clan kursa C | POST sa `courseId = C` | 403, nista sacuvano | `PostLabs_WhenTeacherIsNotMemberOfCourse_Returns403AndStoresNothing` |
| LAB-03 | ana je studentkinja na kursu C | POST sa `courseId = C` | 403, nista sacuvano | `PostLabs_WhenStudentCreates_Returns403AndStoresNothing` |
| LAB-03, SEC-01 | marko nije clan kursa D | POST sa `courseId = D` | 403, nista sacuvano | `PostLabs_WhenTeacherSwapsCourseId_Returns403AndStoresNothing` |

Rezultat: `dotnet test backend/SecurityLab.slnx` — `Laboratories.Tests` 134/134 prolazi (2026-11-05, grana `feature/LAB-03-model-kursa`).

## Zahtev za Tim 20 (Platform.LaboratoryPersistence)

Ovaj deo **ne menja** `Platform.LaboratoryPersistence`. Da bi PostgreSQL cuvao kurs, potrebno je:

1. `StoredLaboratory` (`Application/StorageContracts.cs`): dodati `Guid CourseId`.
2. `LaboratoryRecord`: dodati `public Guid CourseId { get; set; }`.
3. `LaboratoryConfiguration`: `builder.Property(x => x.CourseId).IsRequired();` i `builder.HasIndex(x => x.CourseId);` (pretraga laboratorija po kursu).
4. `PostgresLaboratoryStore`: upisati `CourseId` u `AddAsync` i procitati ga u `ToStored`. `UpdateAsync` **ne sme** da menja `CourseId` (isto kao `CreatedBy`).
5. Migracija `AddLaboratoryCourseId` nad tabelom `laboratories`, kolona `CourseId uuid`:
   - postojeci redovi nemaju kurs: kolonu prvo dodati kao nullable, popuniti stvarnim kursom (ili ukloniti razvojne redove), pa tek onda postaviti `NOT NULL`;
   - **ne** koristiti `Guid.Empty` kao podrazumevanu vrednost (to bi bila laboratorija van kursa);
   - spoljni kljuc ka tabeli kurseva dodati kada ACC objavi svoju tabelu.
6. Posle toga u `PostgresLaboratoryRepository` (Platform.Api): proslediti `laboratory.CourseId` u `StoredLaboratory` i citati preko `Laboratory.Rehydrate(id, courseId, ...)`. Tada se brise privremeni `Rehydrate` bez kursa iz `Laboratory.cs`.

Do tada: `PostgresLaboratoryRepository` nije menjan. Ucitava laboratorije kroz privremeni `Rehydrate` bez kursa (`CourseId = Guid.Empty`), a pri upisu se `CourseId` ne cuva. Takva laboratorija nema kurs, pa je provera pri otvaranju odbija.

Jedina izmena u kodu Tima 20 je jedna linija u testu (`Platform.LaboratoryPersistence.Tests/LaboratoryPersistenceIntegrationTests.cs`, `NewLab`), jer konstruktor `Laboratory` sada trazi kurs; bez nje se resenje ne kompajlira.

## Otvorene stavke

- **Frontend (`frontend/src/api/labs.ts`, `createLab`) — nije menjan.** Salje samo `{ title }`, pa posle ove izmene kreiranje sa frontenda dobija `400 INVALID_COURSE`. `createLab` koristi i tim za LAB-07. Plan migracije (OPS-08: ne ukidati javni ugovor bez plana):
  1. dogovor sa LAB-07 timom oko izvora `courseId` (izbor kursa u formi ili kurs iz konteksta stranice);
  2. `createLab(title, courseId, user)` salje `{ title, courseId }`;
  3. poruka za `INVALID_COURSE` u mapi gresaka;
  4. frontend testovi za 400 i 403.
  Do tada backend i frontend nisu uskladjeni; spajanje u main treba uskladiti sa tim izmenama.
- **Audit:** `Platform.Audit` ima `access.denied`, ali `denialReason` dozvoljava samo `unauthenticated`, `account_not_active`, `unknown_action`, `no_policy`, `policy_error`. Predlog Audit timu: dodati razlog npr. `course_role_insufficient`. Do tada se odluka pise u serverski log.
- **Globalna uloga:** `FakeAccessDecision` i dalje trazi platformsku ulogu `Teacher` za `laboratory.create`. Specifikacija (poglavlje 2) razlikuje ulogu po kursu od globalnog statusa; konacnu odluku po kursu donosi ACC.
- **Status upisa i stanje kursa:** `ICourseMembership` vraca samo ulogu. Aktivan upis (ACC-21) i arhiviran kurs (ACC-02) se ne proveravaju; to zavisi od ACC ugovora.

## Dokaz rada

- **Fajlovi:**
  - `backend/Platform.Api/Modules/Laboratories/Domain/Laboratory.cs`
  - `backend/Platform.Api/Modules/Laboratories/Application/LabCoursePolicy.cs` (nov)
  - `backend/Platform.Api/Modules/Laboratories/Application/LaboratoryService.cs`
  - `backend/Platform.Api/Modules/Laboratories/Api/LaboratoryContracts.cs`, `LaboratoriesEndpoints.cs`
  - `backend/Platform.Api/Modules/Laboratories/Infrastructure/InMemoryLaboratoryRepository.cs`
  - `backend/Platform.Api/Program.cs` (samo Development podaci)
  - `backend/Laboratories.Tests/*` (`LabCoursePolicyTests.cs` nov)
- **Pokretanje testova** (iz korena repozitorijuma, .NET SDK 10):

  ```powershell
  dotnet build backend/SecurityLab.slnx
  dotnet test backend/SecurityLab.slnx
  ```

- **Rucna demonstracija** (Development):

  ```powershell
  # nastavnik 1111 na prvom demo kursu -> 201 sa courseId
  curl.exe -i -X POST http://localhost:5080/api/laboratories `
    -H "Content-Type: application/json" `
    -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher" `
    -d '{\"title\":\"Kontrola pristupa\",\"courseId\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"}'

  # isti nastavnik na drugom kursu (nije nastavnik) -> 403
  curl.exe -i -X POST http://localhost:5080/api/laboratories `
    -H "Content-Type: application/json" `
    -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher" `
    -d '{\"title\":\"Kontrola pristupa\",\"courseId\":\"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb\"}'

  # bez kursa -> 400 INVALID_COURSE
  curl.exe -i -X POST http://localhost:5080/api/laboratories `
    -H "Content-Type: application/json" `
    -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher" `
    -d '{\"title\":\"Kontrola pristupa\"}'
  ```

  Demo podaci: kurs `aaaa…` (1111 nastavnik, 2222 student), kurs `bbbb…` (3333 student).
- **Sledeci koraci:** Tim 20 kolona i migracija; frontend `createLab` sa LAB-07 timom; audit razlog sa Audit timom; zamena `InMemoryCourseMembership` pravim ACC ugovorom.
