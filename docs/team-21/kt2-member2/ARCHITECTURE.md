# KT2 arhitektura: ACC-01 i ACC-06

Oznake statusa (IMPLEMENTIRANO, VERIFIKOVANO, TEST DOUBLE, BLOKIRANO) objašnjene su u [README.md](README.md#oznake-statusa).

## 1. Komponente

```mermaid
flowchart TB
  subgraph FE["frontend/src (Član 2)"]
    CP["pages/CoursesPage<br/>ACC-01"]
    A6["components/acc06<br/>Acc06, GroupManagement, StudentMaterials"]
    HK["hooks/useTeam21Action<br/>jedan zahtev, abort na unmount"]
    TH["api/team21Http<br/>transport, Team21Result, bezbedne greške"]
    CA["api/courses"]
    GA["api/acc06"]
    AC["auth/AuthContext, apiClient, csrf<br/>deljeno, nije menjano"]
  end

  subgraph HOST["backend/Platform.Api (deljeni host, Član 1)"]
    MW["SessionCheckMiddleware<br/>CsrfProtectionMiddleware<br/>Access RequireAccess"]
    INT["Modules/Team21/Integration<br/>SessionCurrentActor<br/>Team21AccessSubjectProvider"]
  end

  subgraph API["backend/Team21.Acc.Api"]
    CE["Courses/CourseEndpoints"]
    GE["Groups/GroupEndpoints<br/>Groups/MaterialEndpoints"]
    AD["Groups/AssignmentGroupMembershipAdapter<br/>ASN-05 IGroupMembership"]
    DS["Groups/DemoSeedHostedService<br/>Development + opt-in"]
  end

  subgraph INF["backend/Team21.Acc.Infrastructure"]
    CS["CourseService<br/>ICourseAuthorization"]
    GS["GroupService"]
    MV["MaterialVisibilityService"]
    RD["GroupMembershipReader<br/>MaterialAccessRuleReader<br/>CourseStateReader"]
    DB["CoursesDbContext schema courses<br/>GroupsDbContext schema groups"]
  end

  CORE["backend/Team21.Acc.Core<br/>ugovori, Result, entiteti"]
  ASN["Platform.Assignments<br/>ASN-05, Team 13/15<br/>nije hostovan"]
  PG[("PostgreSQL 17")]

  CP --> CA --> TH
  A6 --> GA --> TH
  A6 --> CA
  CP --> HK
  A6 --> HK
  TH --> AC
  AC -->|"HTTP, session cookie, X-CSRF-TOKEN"| MW
  MW --> CE
  MW --> GE
  INT -.->|"ICurrentActor iz sesije"| API
  CE --> CS
  GE --> GS
  GE --> MV
  GS --> RD
  MV --> RD
  CS --> DB
  GS --> DB
  RD --> DB
  DB --> PG
  ASN -.->|"IGroupMembership"| AD
  AD --> RD
  API --> CORE
  INF --> CORE
```

**Smer zavisnosti:** `Api → Infrastructure → Core`. Core nema zavisnosti od EF-a ni ASP.NET-a. `Team21.Acc.Api` zavisi samo od ugovora drugih timova (`Platform.Access`, `Platform.Assignments`). `Platform.Assignments` nema project referenci, pa ciklus nije moguć (M2-03).

| Komponenta | Status |
|---|---|
| ACC-01 i ACC-06 endpointi, servisi, EF konteksti i migracije | IMPLEMENTIRANO, VERIFIKOVANO (InMemory, SQLite, PostgreSQL) |
| `SessionCurrentActor` kroz pravi host | IMPLEMENTIRANO (Član 1), VERIFIKOVANO kroz HTTP (M2-08) |
| `AssignmentGroupMembershipAdapter` | IMPLEMENTIRANO, VERIFIKOVANO sa pravim ASN servisima na **servisnom** nivou (M2-09; IN09 direktan pristup po ID-ju, BL-EXT-01); **nije registrovan u DI**, jer ASN nije hostovan u `Platform.Api` |
| ACC-01 i ACC-06 frontend preko `AuthContext.request` | IMPLEMENTIRANO, VERIFIKOVANO (Vitest). Result Pattern (RP-03): svaki API poziv vraća `Team21Result<T>` (`{ ok: true, data }` ili `{ ok: false, error }`, isti oblik kao deljeni `ApiResult<T>`); u Team 21 frontend modulima nema `throw` |
| `ICourseMembershipReader` | Host (Član 1) u **svim** okruženjima registruje `Team21CourseMembershipReader` nad ACC-02 skladištem (`Program.cs`). `FakeCourseMembershipReader` i `NoCourseMembershipReader` su samo podrazumevane registracije modula, koje host zamenjuje. **Otvoreno (BL-M1-04, Član 1 sa Team 10):** čitač vraća „nije član“ i kada izvor nije dostupan. Team 10 je prihvatio novi ugovor `ICourseMembershipLookup` (ishodi Found / NotFound / Unavailable / Failed); na ovoj osnovi još nije integrisan (HANDOFF §6) |
| `IAccountStatusReader` | Host registruje `SessionAccountStatusReader` (IDN status iz sesije); `DenyAllAccountStatusReader` je samo podrazumevana registracija modula |
| `ICourseAuthorization` | Host registruje `Team21CourseAuthorization` (Član 1); `DenyAllCourseAuthorization` je samo podrazumevana registracija modula |
| Uspešne grupne izmene i audit | IMPLEMENTIRANO, VERIFIKOVANO (SQLite, PostgreSQL, automatizovani HTTP): `GroupService` → obavezna zavisnost `IGroupMutationAudit` → `TransactionalGroupAudit` (Član 1, `Program.cs`) → `audit.audit_events`, u **istoj** transakciji; commit samo posle potvrđenog upisa (BL-SH-01-M2) |
| Odbijanja (`IAuditTrail`) i vidljivost (`IVisibilityAuditWriter`) | Pišu samo u log (`LoggingAuditTrail`, `LoggingVisibilityAuditWriter`). Mapiranje na centralni `access.denied` je odobrio Team 12 (#321, komentar 7357193135). Član 1 je centralni adapter implementirao lokalno (prijavljeno, HANDOFF §6), ali on **nije na ovoj osnovi** i M2 servisi ga ne koriste. Potvrđena grupna odbijanja dolaze posle objave adaptera, a odbijanja koja zavise od članstva i vidljivost posle BL-M1-04. Unavailable i Failed nikad nisu potvrđen `access.denied` |

## 2. DFD sa granicama poverenja

```mermaid
flowchart LR
  subgraph TB0["TB0: klijent, nepouzdan"]
    U["Korisnik"]
    SPA["React SPA<br/>samo reference materijala"]
  end

  subgraph TB1["TB1: Platform.Api proces"]
    P1["P1 Validacija sesije<br/>SessionCheckMiddleware"]
    P2["P2 CSRF provera<br/>samo POST, PUT, PATCH, DELETE"]
    P3["P3 Access politike<br/>aktivan nalog, ACC-05 default deny"]
    P4["P4 ACC-01 CourseService<br/>ICourseAuthorization"]
    P5["P5 ACC-06 GroupService<br/>samo aktivan nastavnik kursa"]
    P6["P6 MaterialVisibilityService<br/>pravilo iz baze, nikad iz zahteva"]
    AUD["Lokalni audit log<br/>odbijanja i vidljivost"]
  end

  subgraph TB2["TB2: PostgreSQL"]
    D1[("courses.Courses")]
    D2[("groups.Groups, GroupMembers<br/>MaterialAudiences, GroupMaterialAccess")]
    D3[("Identity: sesije")]
    D4[("audit.audit_events<br/>centralni AUD")]
  end

  subgraph TB3["TB3: moduli drugih timova"]
    X1["IDN status naloga<br/>iz sesije"]
    X2["ACC-02 članstvo u kursu<br/>autoritativno skladište"]
    X3["ASN-05 servisi<br/>nisu hostovani"]
    X4["LAB sadržaj<br/>pristup po kursu"]
  end

  U --> SPA
  SPA -->|"cookie sesije + X-CSRF-TOKEN"| P1
  P1 -->|"hash tokena"| D3
  P1 --> P2 --> P3
  P3 --> P4
  P3 --> P5
  P3 --> P6
  P4 --> D1
  P5 --> D2
  P6 --> D2
  P5 -->|"uloga u kursu"| X2
  P5 -->|"status naloga"| X1
  P6 --> X2
  P4 -->|"uspeh, ista transakcija"| D4
  P5 -->|"uspeh, ista transakcija"| D4
  P5 -->|"odbijanje"| AUD
  P6 -->|"odbijanje"| AUD
  X3 -.->|"IGroupMembership"| D2
  X4 -.->|"nema ugovora o grupi"| X3
```

Pravila na granicama poverenja:

- **TB0 → TB1:**
  - Identitet dolazi samo iz session kolačića (`SessionCurrentActor`). Zaglavlja poput `X-Test-User` ili `X-User-Id` nikad ne određuju aktera (M2-08 H01, H02; postojeći `SessionCurrentActorHostIntegrationTests`).
  - Svaka izmena zahteva CSRF token vezan za sesiju (M2-08 H05).
  - Kurs, grupa i materijal dolaze iz URL-a, ali pripadnost proverava server.
- **TB1 → TB2:**
  - Upiti uvek filtriraju po kursu.
  - Soft delete čuva istoriju.
  - Filtrirani jedinstveni indeksi i `IsDeleted` kao concurrency token rešavaju trke (M2-02).
- **Atomska grupna izmena (BL-SH-01-M2):**
  - Redosled je Begin → SaveChanges → audit upis kroz istu `DbTransaction` → Commit.
  - Ako audit ne potvrdi upis: nema commit-a; odgovor je 503 „Group change could not be recorded.“
  - Ako pozivalac otkaže zahtev pre ili tokom commit-a: otkazivanje se propagira.
  - Ako otkaz nastane tokom COMMIT-a:
    - kada server izričito odbije (obična greška servera), izmena sigurno nije sačuvana i odgovor je 503;
    - kada ishod nije siguran (prekid veze, izgubljena potvrda), odgovor je 503 „The group change could not be confirmed.“ Server ni frontend **ne ponavljaju** zahtev automatski; frontend (razlog `unconfirmed`) traži ponovno čitanje stanja.
  - Posle neuspeha se tracker čisti. Ako čišćenje ne uspe, ta instanca servisa odbija dalje pozive sa 503.
  - Izgubljena potvrda posle stvarnog COMMIT-a je u testovima **simulirana** interceptorom, a ne stvarnim prekidom mreže.
- **Tehnički otkaz zavisnosti:** `GroupService` vraća `Error.Unavailable` (503, fiksna poruka; BL-M2-01); `MaterialVisibilityService` vraća `Error.Internal` (500, fiksna poruka; M2-04-FINAL). Oba su fail-closed: nikad dozvola ni prazna lista; loguje se samo tip izuzetka i korelacija; programerski defekt i otkazivanje pozivaoca se propagiraju.
- **Najmanja prava (PostgreSQL):**
  - Runtime uloga ima `USAGE` na šemama `groups` i `audit`; `SELECT, INSERT` na tabelama grupa; `UPDATE` samo na kolonama soft delete-a i izmene (`IsDeleted`, `DeletedAt`, `DeletedBy`, `UpdatedAt`, `UpdatedBy`); `SELECT, INSERT` na `audit.audit_events`, bez `UPDATE`, `DELETE` i `TRUNCATE`.
  - Migracije radi poseban nalog.
  - Grupe i audit moraju biti u istoj fizičkoj bazi da bi transakcija bila zajednička (#321, komentar 7317502509).
  - Bez `INSERT` na auditu mutacija daje 503 i ništa nije potvrđeno (`GroupLeastPrivilegeAuditPostgreSqlTests`).
- **TB1 → TB3:**
  - Odgovor spoljnog čitača se ne prihvata naslepo: članstvo mora pripadati traženom kursu (M2-01, M2-03).
  - Kada čitač padne, pristup se odbija (M2-03 AD10, M2-09 IN06).
- **Odgovori:**
  - Svako odbijanje nastavnika, studenta ili autsajdera daje 404, isto kao nepostojeći resurs.
  - Arhivirano stanje daje 409.
  - Tela odgovora ne sadrže interne detalje (M2-08).

## 3. Matrica Subjekat–Akcija–Resurs

Zajednička pravila za sve redove:
- Anonimni zahtev uvek dobija **401** (P1).
- Nalog koji nije aktivan, sa važećom sesijom, dobija **403** od Access politike (P3; `SessionCurrentActorHostIntegrationTests`).
- CSRF koji nedostaje ili nije važeći daje **403** pre servisa (M2-08 H05).

U tabeli: D = dozvoljeno, N = odbijeno.

| Subjekat (aktivan nalog) | Akcija | Resurs | Odluka | Dokaz |
|---|---|---|---|---|
| Nastavnik kursa | `group.read`, `group.create`, `group.member.add`, `group.member.remove` | grupe svog kursa | **D**; izmene u arhiviranom kursu ili grupi daju 409 | M2-08 H01, H07; `GroupService*Tests` |
| Nastavnik kursa | bilo koja grupna akcija | grupa drugog kursa (zamenjen ID) | **N** 404 | M2-08 H03, `ValidTeacherCannotReadGroupFromAnotherCourseThroughSwappedId` |
| Nastavnik kursa | `group.member.remove` | student druge grupe preko putanje pogrešne grupe | **N** 404, članstvo ostaje | M2-08 H04 |
| Nastavnik drugog kursa, student, autsajder | `group.create`, `group.member.add`, `group.member.remove` | grupe kursa | **N** 404, Denied u lokalni log (centralni `access.denied` nije implementiran) | M2-08 H02; `GroupService*Tests` |
| Asistent kursa (i sa `CanReview`) | `group.create`, `group.member.add`, `group.member.remove` | grupe kursa | **N** 404, Denied u lokalni log: `CheckTeacherAccessAsync` traži ulogu Teacher | M2-08 H02 (asistent i asistent sa pravom pregleda), H10 (L4) |
| Student, član grupe A | `material.read` | referenca ograničena na grupu A | **D** | M2-08 H08, H09 |
| Student, član grupe B | `material.read` (lista i direktan pristup) | referenca ograničena na grupu A | **N**; nema je u listi, direktno 404 | M2-08 H08 |
| Student bez grupe | `material.read` | referenca za ceo kurs (`CourseWide`) | **D** | `CanAccess_CourseWideMaterial_EnrolledStudentSucceeds` |
| Student | `material.read` | `RestrictedToGroups` bez ijedne dozvole | **N** | `CanAccess_RestrictedMaterialWithoutAllowedGroups_DeniesStudent` |
| Student posle uklanjanja iz grupe | `material.read` | referenca grupe | **N** već od sledećeg zahteva | M2-08 H09, `CanAccess_GroupMembershipRemovedBetweenRequests_RevokesAccess` |
| Nastavnik, asistent sa `CanReview` | `material.read` | sve reference kursa, i u arhiviranom kursu | **D** | `CanAccess_TeacherOutsideAllowedGroup_Succeeds`, `CanAccess_ReviewingAssistantOutsideAllowedGroup_Succeeds`, `CanAccess_ArchivedCourse_PrivilegedViewerRetainsAccess` |
| Asistent bez `CanReview` | `material.read` | referenca ograničena na grupu | **N** | `CanAccess_AssistantWithoutReviewRight_ReturnsNotFound` |
| Student | `material.read` | arhiviran kurs | **N** | `FilterVisible_StudentInArchivedCourse_ReturnsNotFound`, `CanAccess_StudentInAllowedGroupOfArchivedCourse_ReturnsNotFound` |
| Bilo ko | `material.read` | nepoznata vrsta ili nepoznata akcija | **N** (ACC-05) | `CanAccess_UnknownAction_ReturnsNotFound` |
| Ovlašćen korisnik (`ICourseAuthorization`) | `course.read`, `course.create`, `course.archive` | kurs | **D**; ponovno arhiviranje je idempotentno | `CourseServiceTests` |
| Neovlašćen korisnik | `course.create` / `course.archive` | kurs | **N** 403 / 404 | `Create_UserWithoutPermission_ReturnsForbidden`, `Archive_UserWithoutPermission_ReturnsNotFound` |
| Nastavnik kursa (svako okruženje hosta) | `course.*` | kurs | odluka `Team21CourseAuthorization` (Član 1) nad ACC-02 i IDN izvorima; deny-all je samo podrazumevana registracija modula | testovi Člana 1; vidi [HANDOFF.md](HANDOFF.md) B6 |
| Student grupe A / B (ASN-05, servisni nivo) | lista zadataka, pokretanje pokušaja, direktan pristup po ID-ju | zadatak grupe A | A: **D**; B: **N** „Access denied.", bez pokušaja | M2-09 IN01, IN02; IN09 (BL-EXT-01). Servisni nivo, ne HTTP: ASN nije hostovan |

**Reference i sadržaj nisu isto.** ACC-06 endpointi vraćaju samo **reference** materijala (vrsta i ID). Sadržaj ASN zadataka i LAB/AUT priloga isporučuju njihovi moduli. Ova matrica zato ne dokazuje zaštitu stvarnog sadržaja (vidi [HANDOFF.md](HANDOFF.md), M2-04 i M2-09). Za priloge M2-04-FINAL dokazuje ACC-06 odluku nad referencama (`AttachmentVisibilityHttpTests`) i ugovor sa budućim vlasnikom sadržaja: sadržaj se čita tek kada `CanAccessAsync` uspe (`AttachmentContentBoundaryTests`, provajder samo u testovima). Tehničku grešku pojedinačnog čitača `MaterialVisibilityService` vraća kao `Error.Internal` (500, fiksna poruka), a ne kao odbijanje ili dozvolu. Greška audita ne menja odbijanje (404). Programerski defekti i otkazivanje pozivaoca se propagiraju.
