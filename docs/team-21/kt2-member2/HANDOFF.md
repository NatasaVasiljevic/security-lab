# KT2 handoff: blokeri i završna integracija

## 1. Spoljni blokeri

| # | Blokira | Šta tačno nedostaje | Odgovoran | Potreban ugovor / radnja |
|---|---|---|---|---|
| B1 | ASN-05 tokovi kroz HTTP | `Platform.Api` ne referencira `Platform.Assignments` (ni na `origin/main`); `IAssignmentRepository`, `IAttemptStore` i `IStartAttemptAuthorization` nemaju implementaciju | Team 13 (ASN-05), Team 15 (skladišta i pokušaji), Član 1 (host) | implementacije skladišta; hostovanje ASN servisa; registracija adaptera (§3) |
| B2 | Pouzdano poklapanje ASN i ACC-06 identifikatora | ASN čuva `CourseId`, `GroupId` i `studentId` kao stringove; ASN testovi koriste `"course-oib"` i `"group-a"`. Adapter prihvata samo GUID u obliku "D" (36 znakova) i sve ostalo odbija | Team 13 | potvrda da su ID-jevi ACC-06 GUID-ovi u obliku "D", ili dogovoreno mapiranje |
| B3 | Ograničenje sadržaja laboratorije po grupi | `GET /api/laboratories/{labId}/content` (`LabContentReadPolicy`) i `GET /api/catalog/{id}` (`CatalogVisibilityPolicy`) odlučuju po kursu. Nema ugovora koji LAB-u kaže da je laboratorija ograničena na grupu kroz zadatak. **Nije potvrđena ranjivost**, jer nije svaka objavljena laboratorija ograničena na grupu | LAB vlasnici (LAB-03, LAB-07), Team 13 | ugovor o vidljivosti sadržaja zadatka: da li i kako LAB pita ASN, odnosno ACC-06, pre isporuke |
| B4 | Upravljanje publikom priloga (M2-04) | Ne postoji modul priloga (AUT-05/AUT-10) ni ugovor koji povezuje prilog sa kursom. Za materijale postoji samo Access akcija `material.read` | vlasnik priloga (tim nije identifikovan u repozitorijumu), Access tim i Član 1 | `FindAsync(attachmentId) → (AttachmentId, CourseId)`; nova akcija, npr. `material.audience.manage`; isporuka sadržaja mora pozvati `IMaterialVisibilityService.CanAccessAsync` |
| B5 | Spisak studenata kursa u UI-ju | ACC-02 ima samo `POST /api/courses/{courseId}/members`; nema GET spiska. Nastavnik dodaje studenta po ID-ju naloga | vlasnik ACC-02 (Membership) | `GET` spisak aktivnih studenata kursa |
| B6 | Prava nad kursevima i članstvom u produkciji | Van Development-a: `DenyAllCourseAuthorization`, `NoCourseMembershipReader`, `DenyAllAccountStatusReader`. Niko ne vidi, ne kreira i ne arhivira kurs, niti upravlja grupama. ACC-02 `StoreMembershipReader` je u međuvremenu stigao u `main`, pa Team 21 adapter za `ICourseMembershipReader` više ne čeka spoljni tim; IDN status je integrisan na grani Člana 1 `acc-integration-m1-02` | Član 1 (Identity/Membership adapteri), vlasnik ACC-02 | Team 21 adapter `ICourseMembershipReader` nad `StoreMembershipReader` (vraća samo članstvo traženog kursa); pravi `ICourseAuthorization` |
| B7 | UI ne zna ko sme da kreira ili arhivira kurs | Nema API-ja za prava korisnika nad kursevima; dugmad se prikazuju svima, a server odbija (403/404) | Team 21 ACC-01 backend (dogovor Član 1 i Član 2) | npr. `GET /api/courses/permissions` ili polja prava u `CourseDto` |
| B8 | Centralni audit | `IAuditTrail` i `IVisibilityAuditWriter` pišu samo u log | Team 12 (AUD), Član 1 | adapter ka `IAuditWriter` po usaglašenom katalogu događaja |
| B9 | PostgreSQL u CI-u | CI ne postavlja `TEAM21_ACC_TEST_POSTGRES`, pa se 28 PostgreSQL testova preskače | Član 1 (M1-10) | `postgres:17` servis u CI-u; nalog sa `CREATEDB` |

## 2. Stavke Team 21 (unutar našeg vlasništva)

| # | Stavka | Stanje |
|---|---|---|
| T1 | Frontend: zastareli detalji kursa posle osvežavanja | **Rešeno** (`649d7671`): detalji i dijalog za arhiviranje prate listu sa servera; 401/403 brišu listu, detalje i dijalog; neuspelo ponovno čitanje posle 404/409 briše staru listu; posle gubitka pristupa poruka ne sadrži naziv kursa. Regresioni testovi u `CoursesPage.test.tsx` |
| T2 | **Konsolidacija PostgreSQL fixture-a** | `Groups/DisposableGroupsDatabases.cs` (ACC-06) i `Courses/CoursePostgreSqlTests.cs` (ACC-01, migrira u bazu iz connection string-a) koriste različite obrasce. Treba ih zameniti jednim deljenim M1-10 fixture-om, uz zadržavanje pravila: briše se samo ono što je test napravio |
| T3 | Model snapshot grupa | **Rešeno** (`95e5c83d`): `GroupsDbContextModelSnapshot.cs` sadrži `.IsConcurrencyToken()` za `GroupMember.IsDeleted`, bez nove migracije i bez promene šeme. Test `MigrationsSnapshotMatchesRuntimeModelForEveryProperty` poredi snapshot sa modelom za svako svojstvo |
| T4 | Demo publike tipa `Assignment` | **Potvrđeno, bez izmene koda** (provera na `95e5c83d`): `MaterialAudiences` upisuje samo `DemoGroupsSeeder` (Development + opt-in), a čita ih samo ACC-06 endpoint za reference materijala. ASN tok (`AssignmentGroupMembershipAdapter` → `GroupMembershipReader`) čita samo `GroupMembers` i `Groups`. Preostali rizik je higijena razvojne baze (vidi §4) |
| L4 | Asistent kao pozivalac grupnih izmena | **Rešeno** (`f3e17e4c`): HTTP testovi H02 i H10 (InMemory i PostgreSQL) potvrđuju odbijanje za asistenta i za asistenta sa `CanReview`, uz očuvano pravo pregleda |
| RP-03 | Result Pattern u frontendu | **Urađeno** (`51996c97`): `Team21Result<T>` (isti oblik kao deljeni `ApiResult<T>`); nijedan `throw` u Team 21 frontend modulima, uz statičku proveru |
| RP-BE | Result Pattern u backendu | **Otvoreno, čeka potvrdu pravila** (#323, #325): domenske zaštite u `Course.cs` (konstruktor, `Archive`) i guard okruženja u `CourseDevelopmentSeed.cs` bacaju izuzetke. Javni konstruktor `Course` koristi i `Platform.Coursework.Demo`, pa je potrebna koordinacija. Vlasnik: ACC-01 backend (Član 1) |

## 3. Završni handoff Članu 1 — kontrolna lista

Lanac grana: svaka M2 grana je napravljena od prethodne. **`feature/acc-m2-final-fixes` (`95e5c83d`) sadrži ceo lanac M2-01 do M2-10 i završne ispravke T1, RP-03, L4 i T3**, pa je ona kandidat za spajanje. M2-04 nema commit.

- [ ] Spojiti lanac u ACC integracionu granu po dogovoru, bez force-a. Od zajedničke osnove `f809a93c`, `feature/acc-m2-final-fixes` (`95e5c83d`) i grane Člana 1 `acc-integration-m1-10` (`5337b2e4`) i `acc-integration-m1-09` (`4598c583`) ne menjaju nijedan isti fajl (provereno 2026-11-30), pa tekstualni konflikti nisu očekivani. Grane `m1-09` i `m1-10` su međusobno razdvojene i treba ih prvo spojiti. Posle spajanja ipak proveriti ponašanje: IDN status adapter iz `m1-02` zajedno sa ACC-06 HTTP testovima (M2-08).
- [ ] **PR #329:** `main` je preimenovao imenski prostor `Platform.Access.AspNet` u `Platform.Access.Middleware`. Pri spajanju sa `main`-om ažurirati `using` u `Team21.Acc.Api/Groups/GroupEndpoints.cs`, `Groups/MaterialEndpoints.cs`, `Courses/CourseEndpoints.cs`, `Platform.Api/Modules/Team21/Integration/*` i u odgovarajućim testovima; inače build ne prolazi.
- [ ] **Duplikat ACC-01 frontenda:** PR #267 (`feature/acc01-frontend`) menja iste fajlove kao M2-07, T1 i RP-03. Pre spajanja dogovoriti koja verzija ostaje.
- [ ] Posle spajanja pokrenuti backend sa PostgreSQL-om i bez njega, kao i frontend test i build, i uporediti sa [README.md](README.md#poslednji-izvršeni-rezultati-2026-11-30).
- [ ] **T2 / B9:** M1-10 deljeni PostgreSQL fixture i CI servis; zatim prebaciti `DisposableGroupsDatabases` i `CoursePostgreSqlTests` na njega.
- [ ] **B6:** zameniti deny-all čitače pravim adapterima. `ICourseMembershipReader` mora vratiti samo članstvo **traženog** kursa; ACC-06 to dodatno proverava (M2-01, M2-03).
- [ ] **B1:** kada ASN bude hostovan, registrovati adapter u `GroupsModule.AddGroups`, bez paralelne registracije `InMemoryGroupMembership`:
  ```csharp
  services.AddScoped<Platform.Assignments.Contracts.IGroupMembership, AssignmentGroupMembershipAdapter>();
  ```
- [ ] Development profil samostalnog demo-a: dodati `Team21__DemoSeed__Enabled=true` (deljeni `launchSettings`/`appsettings`, odluka Člana 1). Isti opt-in sada pokriva i ACC-01 demo kurseve (`CourseDevelopmentSeed`).
- [ ] **B8:** centralni AUD adapter po usaglašenom katalogu.
- [ ] **RP-BE:** posle potvrde pravila o Result Pattern-u, prepraviti `Course.cs` i `CourseDevelopmentSeed.cs` uz koordinaciju sa vlasnikom `Platform.Coursework.Demo`.
- [ ] Do zatvaranja B1–B6 dokumentovati da ACC-06 štiti **reference** materijala i ASN odluke na servisnom nivou, ali **ne** stvarni ASN/LAB sadržaj kroz HTTP.

## 4. Izolacija demo baze
- Demo podaci nastaju samo u Development okruženju uz izričit `Team21:DemoSeed:Enabled=true` (M2-05). Normalno pokretanje ih ne pravi.
- Razvojne baze seed-ovane **pre M2-05** (kada je seed u Development-u bio automatski) i dalje imaju demo grupe i članstva sa fiksnim ID-jevima iz `DemoIds`. Te ID-jeve `GroupService` nikad ne pravi, pa ne mogu slučajno da postanu deo stvarnog zadatka, ali ih ACC-06 i ASN čitači i dalje vide.
- Bezbedan postupak: samostalni demo pokretati nad **posebnom lokalnom bazom**, napravljenom samo za demo (vidi [RUNBOOK.md](RUNBOOK.md#4-lokalno-pokretanje-development)). **Ne brisati** podatke u deljenim ili tuđim bazama radi čišćenja demo redova.

## 5. Šta se ne tvrdi

- Puna usklađenost sa SEC zahtevima, a posebno SEC-08 (odnosi se na pokušaje i revizije laboratorija).
- Usklađenost sa kriterijumima eliminacije (poseban dokument ne postoji u repozitorijumu).
- Puna ASN/LAB integracija i zaštita stvarnog sadržaja.
- Izvršavanje PostgreSQL testova u CI-u.
