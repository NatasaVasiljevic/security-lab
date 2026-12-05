# Komponenta projekta: LAB-03 model veze laboratorija–kurs

**Tim:** Tim 13

**Student:** Mihailo Vojinović / PR84-2021

**Zahtevi iz specifikacije:** LAB-03 (Ј) — vezivanje laboratorije za kurs; kriterijum: nije moguce otvoriti laboratoriju van dozvoljenog konteksta. Zajednicki zahtevi koje ovaj deo pokriva: SEC-01 (serverska autorizacija, IDOR), SEC-05 (validacija ulaza), ACC-04 (autorizacija nad konkretnim resursom), ACC-05 (podrazumevano odbijanje), OPS-07 (poruke o gresci bez tajni).

**Grana:** `feature/LAB-03-model-kursa`

**KT2 demonstracija:** [LAB-03-KT2-DEMO.md](LAB-03-KT2-DEMO.md) (skript `scripts/lab03-demo.ps1`, koraci, ocekivani statusi, audit i log).

**Dopuna čuvanja kursa (REV-05 integracija):** migracija `AddLaboratoryCourse`
u `Platform.LaboratoryPersistence` sada čuva `CourseId` kroz PostgreSQL adapter.
Stari redovi ostaju sa NULL kursom, koji se učitava kao `Guid.Empty` i odbija
pri otvaranju i kreiranju revizije. Uobičajene izmene ne menjaju vezu sa kursom.
Odeljak "Zahtev za Tim 20" ispod je istorijski zapis (uradjeno); detalji nove
migracije i administrativnog dopunjavanja starih podataka opisani su u
[REV-05 dokumentaciji](REV-05-use-cases-api.md). Zadržan je legacy `Rehydrate`
za bezbedno učitavanje starih podataka, bez automatske dodele kursa.

## Odgovornosti i granice

- **Procesi i scenariji:** nastavnik pravi laboratoriju na kursu na kome predaje (`POST /api/laboratories` sa `courseId`). Laboratorija ne moze da nastane bez kursa, a kurs se posle kreiranja ne menja.
- **Sta ovaj deo radi:**
  - `Laboratory.CourseId` (`Guid`, nepromenljiv; `Laboratory.Create` i `Rehydrate` za `Guid.Empty` vracaju neuspesan `LaboratoryResult`, bez izuzetka).
  - `LabCoursePolicy.DecideCreate(CourseRole)` — samo `Teacher` na tom kursu sme da kreira; svaki ishod ima stabilan kod (`CourseTeacher`, `NotCourseTeacher`).
  - `LaboratoryService.CreateAsync` pita `ICourseMembership` za ulogu pozivaoca bas na trazenom kursu.
  - `InMemoryLaboratoryRepository` cuva `CourseId`; `LaboratoryResponse` ga vraca.
  - Development podaci: dva demo kursa u `Program.cs`.
- **Sta ovaj deo NE radi:** ne proverava kontekst pri otvaranju laboratorije (to je Vojinov deo, ispod), ne menja PostgreSQL skladiste (kolonu je dodala REV-05 migracija) ni frontend. Odbijeno kreiranje se od KT2 upisuje u `Platform.Audit` (vidi "KT2: Audit odbijanja").
- **Ugovori sa drugim delovima:**
  - `ICourseMembership` iz `Platform.LabVisibility.Contracts` (dogovoreno; privremeni ugovor dok ACC ne objavi clanstvo).
  - `ILaboratoryRepository` (LAB-01) — ugovor se ne menja, samo `Laboratory` nosi `CourseId`.
  - `IIdentityContext` / `IAccessDecision` (LAB-01) — prva, gruba provera u `AccessCheckFilter`. Od PR #468 to je `SessionAccessDecision` (IDN sesija, propusta svakog prijavljenog korisnika za `laboratory.*`); `FakeAccessDecision` po platformskoj ulozi radi samo u Development rezimu uz `Laboratories:UseTestIdentity=true`.
- **Stanje implementacije:** kreiranje sa kursom je implementirano i pokriveno jedinicnim i HTTP testovima. PostgreSQL cuva `CourseId` (REV-05 migracija `AddLaboratoryCourse`).

## Dijagram arhitekture

```mermaid
flowchart LR
  subgraph Klijent["Klijent (nepouzdan)"]
    FE["Frontend / curl"]
  end

  subgraph Api["Platform.Api — modul Laboratories"]
    ACC5["UseAccessControl (ACC-05)<br/>RequireAccess laboratory.* (#185)"]
    F["AccessCheckFilter (RequireLabAccess)<br/>SessionAccessDecision (IDN sesija)<br/>ili FakeAccessDecision (samo UseTestIdentity)"]
    E["LaboratoriesEndpoints<br/>POST /api/laboratories<br/>(400 INVALID_BODY / INVALID_COURSE)"]
    S["LaboratoryService.CreateAsync<br/>kreiranje — Mihailo"]
    P["LabCoursePolicy<br/>CourseTeacher / NotCourseTeacher<br/>kreiranje — Mihailo"]
    E2["LaboratoriesEndpoints<br/>GET /api/laboratories/{id}<br/>(404 NOT_FOUND)"]
    S2["LaboratoryService.GetAsync<br/>otvaranje — Vojin"]
    P2["LabOpenPolicy<br/>CourseStudent / StudentDraft / CourseTeacher<br/>NoCourse / NotCourseMember / NotOwner<br/>otvaranje — Vojin"]
    E3["LaboratoriesEndpoints<br/>PATCH /api/laboratories/{id}/title<br/>(404 NOT_FOUND)"]
    S3["LaboratoryService.RenameAsync<br/>preimenovanje — Vojin"]
    P3["LabRenamePolicy<br/>CourseTeacher / NotCourseTeacher<br/>NoCourse / NotOwner<br/>preimenovanje — Vojin"]
    AU[["ILabAccessAudit<br/>AuditLabAccessAudit<br/>audit odbijanja — Mihailo"]]
    D["Laboratory (domen)<br/>CourseId obavezan, LaboratoryResult"]
    R[["ILaboratoryRepository"]]
    IM["InMemoryLaboratoryRepository<br/>(Development)"]
    PG["PostgresLaboratoryRepository"]
  end

  subgraph LV["Platform.LabVisibility"]
    CM[["ICourseMembership"]]
    ICM["InMemoryCourseMembership<br/>(Development / Testing)"]
    ACM["AccCourseMembership<br/>(ACC-02, samo aktivno clanstvo)"]
    PUB[["ILabPublicContentReader<br/>objavljenost"]]
  end

  subgraph T20["Platform.LaboratoryPersistence"]
    ST["ILaboratoryStore"]
    DB[("PostgreSQL: laboratories<br/>kolona CourseId (REV-05)")]
  end

  AUD[("Platform.Audit (AUD-01)<br/>access.denied, lab03.kod")]
  PA["Platform.Access<br/>katalog radnji i politike"]
  LOG[("Serverski log")]

  FE -->|"POST {title, courseId}<br/>IDN sesija ili X-Test-User"| ACC5 --> F --> E --> S
  S -->|"uloga na kursu"| CM
  CM --> ICM
  CM --> ACM
  S --> P
  S --> D
  S --> R
  R --> IM
  R --> PG --> ST --> DB
  S -->|"akcija, kurs, korisnik, kod"| LOG
  LV -.->|"registruje radnje"| PA
  ACC5 -.-> PA

  FE -->|"GET /{id}"| ACC5
  F -->|"laboratory.read"| E2 --> S2
  S2 -->|"ucitaj laboratoriju po id"| R
  S2 -->|"uloga na CourseId iz sacuvane laboratorije"| CM
  S2 -->|"samo za studenta kursa"| PUB
  S2 --> P2
  S2 -->|"akcija, laboratorija, kurs, korisnik, kod"| LOG

  FE -->|"PATCH /{id}/title"| ACC5
  F -->|"laboratory.rename"| E3 --> S3
  S3 -->|"uloga na CourseId iz sacuvane laboratorije"| CM
  S3 --> P3

  S -->|"odbijeno"| AU
  S2 -->|"odbijeno"| AU
  S3 -->|"odbijeno"| AU
  AU -->|"IAuditWriter, CancellationToken.None"| AUD

  classDef mihailo stroke:#2f6fb3,stroke-width:2px
  classDef vojin stroke:#c2410c,stroke-width:2px,stroke-dasharray:4 3
  class S,P,AU mihailo
  class E2,S2,P2,E3,S3,P3 vojin
```

Oznake: puni plavi okvir je Mihailov deo (kreiranje, audit odbijanja), isprekidani narandzasti okvir je Vojinov deo (otvaranje, preimenovanje). Ostali cvorovi su zajednicki ili pripadaju drugim timovima.

- `LaboratoryService` zavisi samo od ugovora (`ICourseMembership`, `ILaboratoryRepository`, `ILabPublicContentReader`, `ILabAccessAudit`), ne od tehnickih adaptera.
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
- Identitet dolazi iz IDN sesije (`SessionLabIdentityContext`, od PR #468). Razvojno `X-Test-User` zaglavlje (fake) radi samo u Development rezimu uz `Laboratories:UseTestIdentity=true`. Bez prijave zahtev se odbija pre P2 (401).
- P1 je gruba provera: sa IDN sesijom (`SessionAccessDecision`) propusta svakog prijavljenog korisnika, pa je P3 jedina provera ko sme da pravi laboratoriju na kursu. Samo u test rezimu (`FakeAccessDecision`) P1 trazi platformsku ulogu `Teacher` (403).
- D1 je u Development i Testing rezimu stub u memoriji; inace `AccCourseMembership` (ACC-02), koji daje ulogu samo za aktivno clanstvo.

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
  F-->>N: 401 bez prijave (403 po platformskoj ulozi samo uz UseTestIdentity)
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
- `FakeAccessDecision` (test rezim) daje `laboratory.read` i ulozi `Student`; `SessionAccessDecision` (IDN sesija, od #468) propusta svakog prijavljenog korisnika. Gruba provera je samo prvi uslov, a kurs, objavljenost i vlasnistvo odlucuje `LaboratoryService`.
- **Odlucuje uloga na kursu** (specifikacija, pogl. 2): korisnik koji je na kursu nastavnik i autor otvara svoj nacrt i kad salje platformsku ulogu `Student`.
- Pretraga (LAB-05) od PR #423 (Milija Jovanović) koristi isti `LabOpenPolicy` sa stvarnom objavljenoscu iz `ILabPublicContentReader`, pa student kursa u pretrazi vidi objavljene laboratorije svog kursa.

### KT2: preimenovanje samo za nastavnika kursa koji je autor

`RenameAsync` vise ne koristi `LaboratoryVisibility.IsVisibleTo` (samo autor), vec `LabRenamePolicy.DecideRename(courseId, roleOnCourse, isCreator)`. Uloga se cita preko `ICourseMembership` za `laboratory.CourseId` iz sacuvane laboratorije, nikad iz zahteva. Odbijanje vraca isti 404 kao nepostojeca laboratorija; razlog ide samo u serverski log (`Laboratory rename denied: action=... laboratoryId=... courseId=... by=... reason=...`). Provera pristupa je pre validacije naslova.

| Uslov | Odluka | Kod |
| --- | --- | --- |
| laboratorija nema kurs (`Guid.Empty`) | odbij | `NoCourse` |
| uloga na kursu nije `Teacher` (student, nije clan, nepoznata uloga) | odbij | `NotCourseTeacher` |
| nastavnik na kursu, ali nije autor | odbij | `NotOwner` |
| nastavnik na kursu i autor | dozvoli | `CourseTeacher` |

Posledica: autor koji vise nije nastavnik na kursu ne moze da preimenuje svoju laboratoriju, a laboratorija bez kursa se ne menja ni autoru. Sa IDN sesijom (`SessionAccessDecision`) svaki prijavljen korisnik stize do `LabRenamePolicy`, pa student dobija 404 (`NotCourseTeacher`). Samo u test rezimu (`UseTestIdentity`, `FakeAccessDecision`: `laboratory.rename` samo za `Teacher`) platformski `Student` dobija 403 pre servisa; tamo LAB-03 pravilo vidi korisnik koji globalnu proveru prolazi (npr. platformski `Teacher` koji je na kursu student dobija 404). `LaboratoryVisibility.cs` (LAB-05) nije menjan i posle ove izmene ga vise niko ne koristi.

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
- LAB-03 `access.denied` se ne pise za odbijanja koja nisu odluka LAB-03 politike (neprijavljen korisnik, nepostojeca laboratorija, neispravan unos).
- **Dva audit zapisa za odbijenu izmenu.** Odbijeno kreiranje ili preimenovanje daje dva zapisa sa razlicitim znacenjem:
  1. LAB-03 `access.denied` (`ILabAccessAudit`) = **odluka politike**: koja radnja, kurs i `policyId lab03.<kod>`;
  2. LAB-01 `laboratory.created` / `laboratory.renamed` sa ishodom `Denied` (`ILaboratoryMutationAudit`, LAB-01, PR #440) = **pokusaj izmene**, kao i svaki drugi ishod izmene (uspeh, neispravan naslov, neuspeh skladista).

  Odbijeno otvaranje (`GET`) nije izmena, pa daje samo `access.denied`.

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

Pretpostavke na granici: jedini ulaz od klijenta je `id` iz putanje (i identitet: IDN sesija, ili `X-Test-User` samo u Development rezimu uz `UseTestIdentity`). Kurs i autor nikad ne dolaze iz zahteva, vec iz D1. D2 je u Development i Testing rezimu stub u memoriji, inace `AccCourseMembership` (samo aktivno clanstvo). Sa IDN sesijom P2 propusta svakog prijavljenog korisnika, pa je P4 jedina provera po kursu.

### Zasto 404, a ne 403

403 bi potvrdio da laboratorija sa tim ID-em postoji, pa bi korisnik van kursa mogao da proverava (nabraja) tudje ID-eve. Zato odbijanje vraca isti status i isto telo kao nepostojeca laboratorija (isti `LabResult.NotFound`), a pravi razlog vidi samo server u logu. Isto pravilo LAB-01 vec koristi za tudju laboratoriju.

### Zasto se kurs uzima iz sacuvane laboratorije

Kurs iz zahteva bi kontrolisao klijent: korisnik bi poslao kurs na kome jeste clan i tako otvorio laboratoriju sa drugog kursa (IDOR). GET ruta zato i nema `courseId`; provera uvek koristi `laboratory.CourseId` iz skladista.

### Prazan `CourseId`

Laboratorija ucitana kroz legacy `Rehydrate` bez kursa (stari PostgreSQL red sa NULL kursom, iz vremena pre REV-05 migracije) ima `CourseId = Guid.Empty`. Takvu laboratoriju ne otvara niko, ni autor (`NoCourse`), a clanstvo se za nju uopste ne pita (fail-closed). Nove laboratorije uvek imaju kurs, jer ga PostgreSQL cuva od migracije `AddLaboratoryCourse`.

### Globalna provera i studenti

KT1: `FakeAccessDecision` je davao `laboratory.read` samo platformskoj ulozi `Teacher`, pa je student preko HTTP-a dobijao `403` pre `GetAsync`. KT2: `laboratory.read` je dozvoljen i studentu, pa student stize do `GetAsync`, gde odlucuju kurs i objavljenost; studentski slucajevi su sada pokriveni i HTTP testovima. `Platform.Access` nije menjan.

Od PR #468 aplikacija koristi IDN sesiju (`SessionLabIdentityContext` + `SessionAccessDecision`), koja propusta svakog prijavljenog korisnika za sve `laboratory.*` radnje. **U produkciji su zato LAB-03 politike (`LabCoursePolicy`, `LabOpenPolicy`, `LabRenamePolicy`) jedina provera po kursu i vlasnistvu**; 403 po platformskoj ulozi postoji samo u test rezimu (`Laboratories:UseTestIdentity=true`, samo Development), koji koriste testovi i demo.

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

Rezultat: tekuci rezultat svih testova modula je u "Dokaz rada" (531 proslo, 0 palo, 3 preskocena, main `502f96b2`). Kontrolna provera iz KT1: sa starim `GetAsync` (samo vlasnistvo) padaju `Open_WhenStudentEnrolledOnCourse_ReturnsLaboratory` i `Open_WhenLaboratoryHasNoCourse_ReturnsNotFoundEvenToCreator`; negativni testovi prolaze i sa starim pravilom jer je ono strozije, pa cuvaju granicu od buduceg popustanja.

### Demonstracija

Ceo LAB-03 tok (kreiranje, otvaranje, preimenovanje, odbijanja i audit) demonstrira se po uputstvu [LAB-03-KT2-DEMO.md](LAB-03-KT2-DEMO.md): skript `scripts/lab03-demo.ps1` pokrece testove i zivi tok kroz API i radi u Windows PowerShell 5.1 i PowerShell 7. Primeri komandi su samo tamo, da se uputstvo ne duplira.

### Stanje posle KT2 (otvaranje i preimenovanje)

Uradjeno:

- **Student kursa otvara objavljenu laboratoriju** (#304), nacrt ne (`StudentDraft`, LAB-04).
- **Preimenovanje** samo za nastavnika kursa koji je autor (#357, `LabRenamePolicy`).
- **Audit odbijanja** u `Platform.Audit` (#375, Mihailo).
- **Gruba provera u produkciji:** IDN sesija (`SessionAccessDecision`, #468) umesto `FakeAccessDecision`; fake ostaje samo za testove i demo (`UseTestIdentity`).
- **Pretraga (LAB-05)** koristi stvarnu objavljenost (#423, Milija).
- **PostgreSQL** cuva `CourseId` (REV-05 migracija `AddLaboratoryCourse`).
- **Frontend** `createLab(title, courseId, user)` salje `{ title, courseId }`.
- **Aktivno clanstvo:** van Development i Testing rezima `AccCourseMembership` (ACC-02) daje ulogu samo za aktivno clanstvo.

Ostaje otvoreno (detalji u "Poznata ogranicenja (KT2)"): izvor objavljenosti (REV / AUT-07), `CreatedBy` u odgovoru studentu (LAB-09), lista `GET /` (i dalje prazna, namerno; ako se implementira, filtrira po istoj politici kao pretraga) i arhiviran kurs.

### Fajlovi (otvaranje i preimenovanje)

- `backend/Platform.Api/Modules/Laboratories/Application/LabOpenPolicy.cs` (nov)
- `backend/Platform.Api/Modules/Laboratories/Application/LabRenamePolicy.cs` (nov, KT2)
- `backend/Platform.Api/Modules/Laboratories/Application/LaboratoryService.cs` (`GetAsync`, `RenameAsync`, `IsPublishedAsync`)
- `backend/Platform.Api/Modules/Laboratories/Infrastructure/FakeAccessDecision.cs` (KT2: `laboratory.read` i za `Student`)
- `backend/Laboratories.Tests/LabOpenPolicyTests.cs`, `LabRenamePolicyTests.cs` (novi)
- `backend/Laboratories.Tests/LaboratoryServiceTests.cs`, `LaboratoriesHttpTests.cs` (nove sekcije `Open_*`, `Rename_*`, `GetLabById_*`, `PatchLabTitle_*`)

## Rute i centralni ACC-05 middleware (issue #185)

Svaka ruta modula ima tacno jedan `RequireAccess` (ACC-05) i, kao i ranije, `RequireLabAccess` sa istom radnjom. `DelegatesToLegacyAuthorization()` je uklonjen sa grupe ruta (to je bila oznaka, ne provera; ACC-05 je odbija). `Platform.Access` nije menjan.

| Ruta (i alias `/api/labs`) | Radnja | Scope / resurs | Politika |
| --- | --- | --- | --- |
| `GET /api/laboratories/` | `laboratory.list` | Authenticated / — | `LaboratoryAccessPolicy` |
| `POST /api/laboratories/` | `laboratory.create` | Authenticated / — | `LaboratoryAccessPolicy` |
| `GET /api/laboratories/{id}` | `laboratory.read` | Authenticated / — | `LaboratoryAccessPolicy` |
| `PATCH /api/laboratories/{id}/title` | `laboratory.rename` | Authenticated / — | `LaboratoryAccessPolicy` |
| `GET /api/laboratories/search`, `/search/filters` (LAB-05) | `laboratory.search` | Authenticated / — | `LaboratoryAccessPolicy` |

- `LaboratoryAccessPolicy` ponavlja postojecu LAB proveru: pita isti `IAccessDecision` koji koristi `RequireLabAccess`. Od PR #468 to je `SessionAccessDecision` (IDN sesija: svaki prijavljen korisnik i poznata radnja), a `FakeAccessDecision` (platformska uloga) samo u Development rezimu uz `Laboratories:UseTestIdentity=true`. Centralna odluka zato ne olabavljuje pravila modula, ali sa IDN sesijom ni ona ni `RequireLabAccess` ne proveravaju kurs: to rade LAB-03 politike u servisu.
- `LaboratorySubjectProvider` daje centralnom middleware-u subjekat iz istog identiteta modula: iz IDN sesije (`SessionLabIdentityContext` preko `LabCaller`), a u test rezimu iz `X-Test-User`. Vazi samo za rute ciji je `RequireAccess` jedna od `laboratory.*` radnji ili `LabDraftManage` (po metapodatku rute, ne po putanji); ostale rute, i LabVisibility rute pod `/api/labs`, idu originalnom provajderu.
- Radnje, politika i dekorator se registruju u `AddLaboratories()`, bez izmena `Program.cs`. Na grani ACC-05 `AddLaboratories()` se poziva pre `AddAccessControl()`.

Redosled provera za jedan zahtev:

```mermaid
flowchart LR
  R["Zahtev"] --> M["AccessControlMiddleware (ACC-05)<br/>LaboratorySubjectProvider → DefaultDenyAccessDecision<br/>→ LaboratoryAccessPolicy → IAccessDecision modula"]
  M -->|"401 bez identiteta / 403 bez dozvole"| X["Odbijeno"]
  M --> F["RequireLabAccess<br/>(ista provera, ostaje)"]
  F --> B["Citanje tela (400)"]
  B --> S["LaboratoryService<br/>LabCoursePolicy (kreiranje), LabOpenPolicy (citanje), LabRenamePolicy (preimenovanje)"]
```

Ishodi: bez identiteta 401 u oba rezima. Sa IDN sesijom svaki prijavljen korisnik prolazi ACC-05 i `RequireLabAccess`, a LAB-03 politike vracaju 403 (kreiranje) ili 404 (citanje, preimenovanje). U test rezimu (`UseTestIdentity`) platformski `Student` na create/rename dobija 403 vec od ACC-05 / `RequireLabAccess`. Telo 401/403 pise ACC-05 middleware (`ProblemDetails` sa `correlationId`), bez podataka o laboratoriji. Testovi: `LaboratoriesAccessTests` (metapodaci svake rute, 401/403 kroz centralni middleware, politika i dekorator); svi postojeci `Laboratories.Tests` prolaze bez izmene ocekivanih ishoda.

## Bezbednosni zahtevi

- **Provere na serveru:** dve provere, redom:
  1. `AccessCheckFilter` (gruba): sa IDN sesijom (`SessionAccessDecision`, #468) samo prijava i poznata radnja; platformska uloga `Teacher` za `laboratory.create` trazi se samo u test rezimu (`UseTestIdentity`, `FakeAccessDecision`).
  2. `LaboratoryService`: uloga na trazenom kursu kroz `ICourseMembership` i `LabCoursePolicy`. **U produkciji je ovo jedina provera ko sme da pravi laboratoriju na kursu.**
  Provera kursa je pre provere naslova, pa ko nije nastavnik ne dobija ni gresku validacije naslova.
- **Validacija ulaza:** `courseId` je obavezan; nedostaje ili `Guid.Empty` daje `400 INVALID_COURSE`. Neispravan Guid u JSON-u daje `400 INVALID_BODY` (postojece citanje tela iz LAB-01). Domen dodatno odbija `Guid.Empty` (`Laboratory.Create` vraca neuspesan `LaboratoryResult`, bez izuzetka), pa laboratorija bez kursa ne moze nastati ni zaobilazenjem servisa.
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
| Laboratorija van kursa (van dozvoljenog konteksta) | `courseId` obavezan u API-ju i domenu | `PostLabs_WithoutCourse_Returns400AndStoresNothing`, `Create_WithEmptyCourse_ReturnsFailure`, `Rehydrate_WithEmptyCourse_ReturnsFailure` |
| Premestanje laboratorije na drugi kurs kroz PATCH | Ugovor bez `CourseId`, kurs nepromenljiv | `PatchLabTitle_CannotChangeIdCreatorOrCourseThroughBody`, `Rename_KeepsCourse` |
| Nepoznata uloga daje pristup | Podrazumevano odbijanje | `DecideCreate_WithUnknownRole_DeniesByDefault` |

Preostali rizik: vidi "Poznata ogranicenja (KT2)". Odbijeno kreiranje se upisuje u `Platform.Audit` (#375); PostgreSQL cuva `CourseId` (REV-05).

### Test scenariji (format iz specifikacije 8.1)

| Requirement ID | Preduslov | Akcija | Ocekivano | Dokaz (test) |
| --- | --- | --- | --- | --- |
| LAB-03 | marko je nastavnik na kursu C | POST sa `courseId = C` | 201, `courseId = C` u odgovoru i skladistu | `PostLabs_WhenTeacherCreatesOnOwnCourse_Returns201WithCourse`, `Create_WhenCallerTeachesCourse_StoresCourse` |
| LAB-03 | nastavnik | POST bez `courseId` / sa `Guid.Empty` | 400 `INVALID_COURSE`, nista sacuvano | `PostLabs_WithoutCourse_Returns400AndStoresNothing`, `Create_WithoutCourse_ReturnsInvalidCourseAndStoresNothing` |
| LAB-03 | jelena (Teacher) nije clan kursa C | POST sa `courseId = C` | 403, nista sacuvano | `PostLabs_WhenTeacherIsNotMemberOfCourse_Returns403AndStoresNothing` |
| LAB-03 | ana je studentkinja na kursu C | POST sa `courseId = C` | 403, nista sacuvano | `PostLabs_WhenStudentCreates_Returns403AndStoresNothing` |
| LAB-03, SEC-01 | marko nije clan kursa D | POST sa `courseId = D` | 403, nista sacuvano | `PostLabs_WhenTeacherSwapsCourseId_Returns403AndStoresNothing` |

Rezultat: vidi "Dokaz rada" (tekuci rezultat svih testova modula).

## Zahtev za Tim 20 (Platform.LaboratoryPersistence) — istorijski, uradjeno

> **Uradjeno.** PostgreSQL cuva `CourseId` kroz REV-05 migraciju `AddLaboratoryCourse` (vidi zaglavlje i [REV-05 dokumentaciju](REV-05-use-cases-api.md)). Stari redovi bez kursa ucitavaju se kao `Guid.Empty` i ne otvaraju se nikome. Tekst ispod je zapis prvobitnog plana iz KT1 i vise ne opisuje trenutno stanje.

U KT1 ovaj deo **nije menjao** `Platform.LaboratoryPersistence`. Da bi PostgreSQL cuvao kurs, bilo je potrebno:

1. `StoredLaboratory` (`Application/StorageContracts.cs`): dodati `Guid CourseId`.
2. `LaboratoryRecord`: dodati `public Guid CourseId { get; set; }`.
3. `LaboratoryConfiguration`: `builder.Property(x => x.CourseId).IsRequired();` i `builder.HasIndex(x => x.CourseId);` (pretraga laboratorija po kursu).
4. `PostgresLaboratoryStore`: upisati `CourseId` u `AddAsync` i procitati ga u `ToStored`. `UpdateAsync` **ne sme** da menja `CourseId` (isto kao `CreatedBy`).
5. Migracija `AddLaboratoryCourseId` nad tabelom `laboratories`, kolona `CourseId uuid`:
   - postojeci redovi nemaju kurs: kolonu prvo dodati kao nullable, popuniti stvarnim kursom (ili ukloniti razvojne redove), pa tek onda postaviti `NOT NULL`;
   - **ne** koristiti `Guid.Empty` kao podrazumevanu vrednost (to bi bila laboratorija van kursa);
   - spoljni kljuc ka tabeli kurseva dodati kada ACC objavi svoju tabelu.
6. Posle toga u `PostgresLaboratoryRepository` (Platform.Api): proslediti `laboratory.CourseId` u `StoredLaboratory` i citati preko `Laboratory.Rehydrate(id, courseId, ...)`. Tada se brise privremeni `Rehydrate` bez kursa iz `Laboratory.cs`.

Jedina izmena u kodu Tima 20 iz ovog dela (KT1) bila je jedna linija u testu (`Platform.LaboratoryPersistence.Tests/LaboratoryPersistenceIntegrationTests.cs`, `NewLab`), jer konstruktor `Laboratory` sada trazi kurs; bez nje se resenje ne kompajlira.

## Otvorene stavke

- **Frontend (`frontend/src/api/labs.ts`, `createLab`) — reseno.** `createLab(title, courseId, user)` salje `{ title, courseId }`, pa su backend i frontend uskladjeni.
- **Audit — reseno (#375).** Odbijanje se upisuje kao `access.denied` sa `denialReason = policy_denied` i `policyId = lab03.<kod>`, bez izmene `Platform.Audit`.
- **Globalna uloga — reseno sa #468.** U produkciji `SessionAccessDecision` ne gleda platformsku ulogu, a o kursu odlucuju LAB-03 politike (uloga po kursu, kao u specifikaciji, poglavlje 2). `FakeAccessDecision` sa platformskom ulogom ostaje samo za testove i demo.
- **Status upisa — reseno van Development rezima:** `AccCourseMembership` (ACC-02) daje ulogu samo za aktivno clanstvo. **Otvoreno:** arhiviran kurs (ACC-02) se ne proverava; to zavisi od ACC ugovora.

## Result pattern (issue #323)

- LAB-03 fajlovi nemaju `throw` ni `catch`: `LabCoursePolicy`, `LabOpenPolicy`, `LabRenamePolicy`, `LaboratoryService`, `ILabAccessAudit`, `AuditLabAccessAudit`, `LaboratoryAccessPolicy`, `LaboratorySubjectProvider`.
- Politike vracaju odluku sa kodom (`LabCourseDecision`, `LabOpenDecision`, `LabRenameDecision`), servis vraca `LabResult`, a domen `Laboratory.Create` / `Rehydrate` vraca `LaboratoryResult` (LAB-01).
- Audit vraca `AuditWriteResult` (`Recorded` / `Rejected` / `Unavailable`); sve osim `Recorded` je samo alarm u logu. Upis ide sa `CancellationToken.None`, pa writer nema razlog da baci `OperationCanceledException`.
- Jedina dva `catch`-a u modulu su u LAB-01 `LaboratoriesEndpoints.cs` i nisu LAB-03 kod: `catch (JsonException)` (System.Text.Json nema metodu bez izuzetka) i `SafeErrors` (poslednja odbrana od greske u tudjoj biblioteci, genericki 500 bez detalja). Oba su obrazlozena u komentarima tog fajla.

## Poznata ogranicenja (KT2)

- **Izvor objavljenosti (zavisnost REV / AUT, review #304).** `IsPublishedAsync` cita javni sadrzaj LabVisibility modula, koji trenutno puni samo demo seed. Objava preko REV ne azurira LabVisibility, a AUT-07 `ApplyLabPublication` je registrovan, ali ga van testova niko ne poziva (izvor objave je stub). Zato student za stvarno objavljenu laboratoriju dobija 404, a slucaj "objavljena, 200" dokazuje se HTTP testom (vidi [LAB-03-KT2-DEMO.md](LAB-03-KT2-DEMO.md), korak 9).
- **`CreatedBy` u odgovoru studentu (LAB-09).** Student koji otvori objavljenu laboratoriju dobija isti `LaboratoryResponse` kao nastavnik, ukljucujuci `CreatedBy` (ID autora). Treba poseban studentski odgovor ili preusmerenje na studentski prikaz (AUT-04, `GetStudentLabView`).
- **Preostali rizik: razlika u vremenu odgovora.** Tudja i nepostojeca laboratorija daju isti 404 i isto telo, ali za tudju server pita clanstvo, za studenta i objavljenost, i sinhrono pise audit (`access.denied`, a kod preimenovanja i LAB-01 zapis) bez sopstvenog roka. Za nepostojecu ne radi nista od toga. Kad je Audit baza spora ili nedostupna, razlika moze da otkrije da laboratorija postoji. Rizik je nizak; resenje (rok za audit upis ili asinhroni upis) treba dogovoriti sa Audit timom.
- **Audit akter u test rezimu.** Sa `X-Test-User` nema IDN sesije, pa je akter u auditu `Anonymous`; sa IDN sesijom akter je pravi korisnik.
- **ID laboratorije nije u `access.denied`.** Audit zapis i serverski log povezuju se preko correlation ID-a (vidi "KT2: Audit odbijanja").
- **Arhiviran kurs** se ne proverava (ACC-02 ugovor).
- **Lista `GET /api/laboratories/`** i dalje vraca praznu listu; filtrirana lista je pretraga (LAB-05).

## Doprinos

| Clan | PR | Sadrzaj | Commitovi |
| --- | --- | --- | --- |
| Vojin Jovanović (PR 156/2021) | #111 | provera konteksta pri otvaranju (`LabOpenPolicy`) | `5eec9689` |
| Vojin Jovanović | #186 | rute na `RequireAccess` (issue #185) | `c427d3ae` |
| Vojin Jovanović | #304 | student kursa otvara objavljenu laboratoriju; review | `2ffe1417`, `638b41f7` |
| Vojin Jovanović | #357 | preimenovanje samo za nastavnika kursa koji je autor (`LabRenamePolicy`) | `0c0ef945` |
| Vojin Jovanović | #451 | KT2 demo: `LAB-03-KT2-DEMO.md`, `scripts/lab03-demo.ps1` | `b659574f`, `3c90cd88`, `2f1383f8`, `0eeb1c9f` |
| Mihailo Vojinović (PR84-2021) | #138 | kurs obavezan pri kreiranju (`LabCoursePolicy`, `Laboratory.CourseId`) | `e1859bdd` |
| Mihailo Vojinović | #375 | audit odbijanja (`ILabAccessAudit`, `AuditLabAccessAudit`) | `2bd5f1c4` |
| Mihailo Vojinović | ovaj PR | azurirana dokumentacija komponente za KT2 | — |

## Upotreba AI alata

U skladu sa pravilima polaganja (10.1): kao pomoc pri pisanju koda, testova i dokumentacije koristili smo Claude Code. Sav kod smo pregledali, pokrenuli i testirali, i svako za svoj deo ga razume i moze da obrazlozi. Odluke o pravilima pristupa (ko sme da kreira, otvori i preimenuje laboratoriju, zasto 404 umesto 403, sta ide u audit) su nase.

## Dokaz rada

- **Fajlovi (LAB-03):**
  - `backend/Platform.Api/Modules/Laboratories/Domain/Laboratory.cs` (`CourseId`)
  - `backend/Platform.Api/Modules/Laboratories/Application/LabCoursePolicy.cs`, `LabOpenPolicy.cs`, `LabRenamePolicy.cs`
  - `backend/Platform.Api/Modules/Laboratories/Application/LaboratoryService.cs` (`CreateAsync`, `GetAsync`, `RenameAsync`)
  - `backend/Platform.Api/Modules/Laboratories/Application/ILabAccessAudit.cs`, `Infrastructure/AuditLabAccessAudit.cs`
  - `backend/Platform.Api/Modules/Laboratories/Api/LaboratoryAccessPolicy.cs`, `LaboratorySubjectProvider.cs` (#185)
  - `backend/Platform.Api/Modules/Laboratories/Api/LaboratoryContracts.cs`, `LaboratoriesEndpoints.cs`
  - `backend/Platform.Api/Modules/Laboratories/Infrastructure/InMemoryLaboratoryRepository.cs`, `FakeAccessDecision.cs`
  - `backend/Platform.Api/Program.cs` (samo Development podaci)
  - `backend/Laboratories.Tests/`: `LabCoursePolicyTests.cs`, `LabOpenPolicyTests.cs`, `LabRenamePolicyTests.cs`, `AuditLabAccessAuditTests.cs`, `TestLabAccessAudit.cs`, sekcije u `LaboratoryServiceTests.cs` i `LaboratoriesHttpTests.cs`
  - demo: [LAB-03-KT2-DEMO.md](LAB-03-KT2-DEMO.md), `scripts/lab03-demo.ps1`
- **Pokretanje testova** (iz korena repozitorijuma, .NET SDK 10):

  ```powershell
  dotnet build backend/SecurityLab.slnx
  dotnet test backend/Laboratories.Tests
  ```

- **Rezultat (04.12.2026, main `502f96b2`):** `dotnet build backend/SecurityLab.slnx` bez gresaka; `Laboratories.Tests` **531 proslo, 0 palo, 3 preskocena** (534 ukupno). Preskoceni su PostgreSQL testovi `PostgreSql_PostCatalogPatchCatalog_UsesOnePersistentStore` (LAB-02 katalog), jer baza nije podignuta.
- **Demonstracija:** po uputstvu [LAB-03-KT2-DEMO.md](LAB-03-KT2-DEMO.md) (`scripts/lab03-demo.ps1`, 17/17 provera).
- **Sledeci koraci:** izvor objavljenosti sa REV / AUT timom; studentski odgovor bez `CreatedBy` (LAB-09); provera arhiviranog kursa (ACC-02); dogovor sa Audit timom oko roka za upis.
