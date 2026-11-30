# KT2 handoff: blokeri i završna integracija

## 1. Spoljni blokeri

| # | Blokira | Šta tačno nedostaje | Odgovoran | Potreban ugovor / radnja |
|---|---|---|---|---|
| B1 | ASN-05 tokovi kroz HTTP | `Platform.Api` ne referencira `Platform.Assignments` (ni na `origin/main`); `IAssignmentRepository`, `IAttemptStore` i `IStartAttemptAuthorization` nemaju implementaciju | Team 13 (ASN-05), Team 15 (skladišta i pokušaji), Član 1 (host) | implementacije skladišta; hostovanje ASN servisa; registracija adaptera (§3) |
| B2 | Pouzdano poklapanje ASN i ACC-06 identifikatora | ASN čuva `CourseId`, `GroupId` i `studentId` kao stringove; ASN testovi koriste `"course-oib"` i `"group-a"`. Adapter prihvata samo GUID u obliku "D" (36 znakova) i sve ostalo odbija | Team 13 | potvrda da su ID-jevi ACC-06 GUID-ovi u obliku "D", ili dogovoreno mapiranje |
| B3 | Ograničenje sadržaja laboratorije po grupi | `GET /api/laboratories/{labId}/content` (`LabContentReadPolicy`) i `GET /api/catalog/{id}` (`CatalogVisibilityPolicy`) odlučuju po kursu. Nema ugovora koji LAB-u kaže da je laboratorija ograničena na grupu kroz zadatak. **Nije potvrđena ranjivost**, jer nije svaka objavljena laboratorija ograničena na grupu | LAB vlasnici (LAB-03, LAB-07), Team 13 | ugovor o vidljivosti sadržaja zadatka: da li i kako LAB pita ASN, odnosno ACC-06, pre isporuke |
| B4 | Upravljanje publikom priloga (M2-04) | Ne postoji modul priloga (AUT-05/AUT-10) ni ugovor koji povezuje prilog sa kursom. Za materijale postoji samo Access akcija `material.read` | vlasnik priloga (tim nije identifikovan u repozitorijumu), Access tim i Član 1 | `FindAsync(attachmentId) → (AttachmentId, CourseId)`; nova akcija, npr. `material.audience.manage`; isporuka sadržaja mora pozvati `IMaterialVisibilityService.CanAccessAsync` |
| B5 | Spisak studenata kursa u UI-ju | ACC-02 ima samo `POST /api/courses/{courseId}/members`; nema GET spiska. Nastavnik dodaje studenta po ID-ju naloga | vlasnik ACC-02 (Membership) | `GET` spisak aktivnih studenata kursa |
| B6 | Prava nad kursevima i članstvom u produkciji | Van Development-a: `DenyAllCourseAuthorization`, `NoCourseMembershipReader`, `DenyAllAccountStatusReader`. Niko ne vidi, ne kreira i ne arhivira kurs, niti upravlja grupama | Član 1 (Identity/Membership adapteri; grana `acc-integration-m1-02` već integriše IDN status), vlasnik ACC-02 | pravi `ICourseMembershipReader` (vraća samo članstvo traženog kursa), `IAccountStatusReader` i `ICourseAuthorization` |
| B7 | UI ne zna ko sme da kreira ili arhivira kurs | Nema API-ja za prava korisnika nad kursevima; dugmad se prikazuju svima, a server odbija (403/404) | Team 21 ACC-01 backend (dogovor Član 1 i Član 2) | npr. `GET /api/courses/permissions` ili polja prava u `CourseDto` |
| B8 | Centralni audit | `IAuditTrail` i `IVisibilityAuditWriter` pišu samo u log | Team 12 (AUD), Član 1 | adapter ka `IAuditWriter` po usaglašenom katalogu događaja |
| B9 | PostgreSQL u CI-u | CI ne postavlja `TEAM21_ACC_TEST_POSTGRES`, pa se 28 PostgreSQL testova preskače | Član 1 (M1-10) | `postgres:17` servis u CI-u; nalog sa `CREATEDB` |

## 2. Otvorene stavke Team 21 (unutar našeg vlasništva)

| # | Stavka | Detalj |
|---|---|---|
| T1 | **Frontend: zastareli detalji kursa posle osvežavanja** | `CoursesPage`: uspešan `reload()` (npr. „Osveži listu" ili osvežavanje posle izmene) ne zatvara panel „Detalji kursa" ako kurs više nije u listi sa servera. Na 401 i 403 se podaci brišu, ali ovaj slučaj nije pokriven. Potrebni su regresioni test i ispravka: posle uspešnog osvežavanja zatvoriti detalje čiji kurs nije u novoj listi |
| T2 | **Konsolidacija PostgreSQL fixture-a** | `Groups/DisposableGroupsDatabases.cs` (ACC-06) i `Courses/CoursePostgreSqlTests.cs` (ACC-01, migrira u bazu iz connection string-a) koriste različite obrasce. Treba ih zameniti jednim deljenim M1-10 fixture-om, uz zadržavanje pravila: briše se samo ono što je test napravio |
| T3 | Model snapshot grupa | U `GroupsDbContextModelSnapshot.cs` nedostaje `.IsConcurrencyToken()` za `GroupMember.IsDeleted`. Šema je ista (`HasPendingModelChanges == false`); liniju dodati uz sledeću autorizovanu migraciju grupa |
| T4 | Demo publike tipa `Assignment` | `DemoGroupsSeeder` upisuje sintetičke `MaterialAudience` redove tipa `Assignment`. Kada ASN bude hostovan, ne smeju postati drugi izvor istine pored `Assignment.Scope`/`GroupId` |

## 3. Završni handoff Članu 1 — kontrolna lista

Lanac grana: svaka M2 grana je napravljena od prethodne, pa vrh `feature/acc06-m2-09-asn-lab-integration` (`e670c219`) sadrži M2-01 do M2-09. M2-04 nema commit, a ova dokumentacija je na `feature/acc-m2-10-documentation`.

- [ ] Spojiti lanac u ACC integracionu granu po dogovoru, bez force-a. Od zajedničke osnove `f809a93c`, lanac M2 i `origin/feature/acc-integration-m1-10` ne menjaju nijedan isti fajl (provereno 2026-11-30), pa tekstualni konflikti nisu očekivani. Posle spajanja ipak proveriti ponašanje: IDN status adapter iz `m1-02` zajedno sa ACC-06 HTTP testovima (M2-08).
- [ ] Posle spajanja pokrenuti backend sa PostgreSQL-om i bez njega, kao i frontend test i build, i uporediti sa [README.md](README.md#poslednji-izvršeni-rezultati-2026-11-30).
- [ ] **T1:** dodati regresioni test za zastarele detalje kursa i ispraviti `CoursesPage` (Član 2, poseban zadatak).
- [ ] **T2 / B9:** M1-10 deljeni PostgreSQL fixture i CI servis; zatim prebaciti `DisposableGroupsDatabases` i `CoursePostgreSqlTests` na njega.
- [ ] **B6:** zameniti deny-all čitače pravim adapterima. `ICourseMembershipReader` mora vratiti samo članstvo **traženog** kursa; ACC-06 to dodatno proverava (M2-01, M2-03).
- [ ] **B1:** kada ASN bude hostovan, registrovati adapter u `GroupsModule.AddGroups`, bez paralelne registracije `InMemoryGroupMembership`:
  ```csharp
  services.AddScoped<Platform.Assignments.Contracts.IGroupMembership, AssignmentGroupMembershipAdapter>();
  ```
- [ ] Development profil samostalnog demo-a: dodati `Team21__DemoSeed__Enabled=true` (deljeni `launchSettings`/`appsettings`, odluka Člana 1). Isti opt-in sada pokriva i ACC-01 demo kurseve (`CourseDevelopmentSeed`).
- [ ] **B8:** centralni AUD adapter po usaglašenom katalogu.
- [ ] Do zatvaranja B1–B6 dokumentovati da ACC-06 štiti **reference** materijala i ASN odluke na servisnom nivou, ali **ne** stvarni ASN/LAB sadržaj kroz HTTP.

## 4. Šta se ne tvrdi

- Puna usklađenost sa SEC zahtevima, a posebno SEC-08 (odnosi se na pokušaje i revizije laboratorija).
- Usklađenost sa kriterijumima eliminacije (poseban dokument ne postoji u repozitorijumu).
- Puna ASN/LAB integracija i zaštita stvarnog sadržaja.
- Izvršavanje PostgreSQL testova u CI-u.
