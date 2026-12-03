# KT2 handoff: blokeri i završna integracija

## 1. Spoljni blokeri

| # | Blokira | Šta tačno nedostaje | Odgovoran | Potreban ugovor / radnja |
|---|---|---|---|---|
| B1 | ASN-05 tokovi kroz HTTP | `Platform.Api` ne referencira `Platform.Assignments` (ni na `origin/main`); `IAssignmentRepository`, `IAttemptStore` i `IStartAttemptAuthorization` nemaju implementaciju. Ponovo provereno 2026-12-02 na `origin/main` `0b595772`: ASN i dalje nije hostovan. Adapter je verifikovan sa stvarnim ASN servisima samo na **servisnom** nivou (M2-09; IN09 u `4e5f0b79`); Team 13/15 nisu odgovorili u #319 | Team 13 (ASN-05), Team 15 (skladišta i pokušaji), Član 1 (host) | implementacije skladišta; hostovanje ASN servisa; registracija adaptera (§3) |
| B2 | Pouzdano poklapanje ASN i ACC-06 identifikatora | ASN čuva `CourseId`, `GroupId` i `studentId` kao stringove; ASN testovi koriste `"course-oib"` i `"group-a"`. Adapter prihvata samo GUID u obliku "D" (36 znakova) i sve ostalo odbija | Team 13 | potvrda da su ID-jevi ACC-06 GUID-ovi u obliku "D", ili dogovoreno mapiranje |
| B3 | Ograničenje sadržaja laboratorije po grupi | `GET /api/laboratories/{labId}/content` (`LabContentReadPolicy`) i `GET /api/catalog/{id}` (`CatalogVisibilityPolicy`) odlučuju po kursu. Nema ugovora koji LAB-u kaže da je laboratorija ograničena na grupu kroz zadatak. **Nije potvrđena ranjivost**, jer nije svaka objavljena laboratorija ograničena na grupu. **LAB-03 (PR #304, `329c2465` na `main`-u)** sada dozvoljava studentu kursa da otvori objavljenu laboratoriju (`GET /api/laboratories/{id}`, `LabOpenPolicy.DecideOpen` po ulozi u kursu i objavljenosti), bez provere grupe. Da li to krši ACC-06 zavisi od tumačenja koje specifikacija ne daje (vidi §3), pa ovo **nije potvrđen defekt**. LAB vlasnik (lana76710) je u #319 (komentar 7273215978) odgovorio da se za LAB-07 sadržaj ne ograničava po grupi, jer je kontekst laboratorije kurs, a grupa je osobina dodele; ako se ograničenje ipak traži, predlaže `CanStudentSeeLabAsync` preko ASN-a. Team 13/15 nisu odgovorili. **To je mišljenje vlasnika LAB-a, a ne formalno odobrenje tumačenja ACC-06; pitanje ostaje otvoreno** | LAB vlasnici (LAB-03, LAB-07), Team 13 | ugovor o vidljivosti sadržaja zadatka: da li i kako LAB pita ASN, odnosno ACC-06, pre isporuke |
| B4 | Sadržaj i publika priloga (M2-04) | ACC-06 odluka za **reference** priloga je verifikovana (M2-04-FINAL: `AttachmentVisibilityHttpTests`, `AttachmentContentBoundaryTests`); modul priloga je TEST DOUBLE po pojašnjenju asistenta. AUT-05 i AUT-10 nemaju dodeljen tim, pa ne postoji ni isporuka sadržaja ni ugovor koji povezuje prilog sa kursom. Za materijale postoji samo Access akcija `material.read`. U #320 (komentar 7289483895) je potvrđeno da tim za AUT-05/AUT-10 ne postoji. Zamena u testovima je dozvoljena pravilima (§2.5) jer zamenjuje tuđu, nepostojeću komponentu i ne skriva ACC-06 funkcionalnost | vlasnik priloga (tim nije identifikovan u repozitorijumu), Access tim i Član 1 | `FindAsync(attachmentId) → (AttachmentId, CourseId)`; nova akcija, npr. `material.audience.manage`; isporuka sadržaja mora pozvati `IMaterialVisibilityService.CanAccessAsync` |
| B5 | Spisak studenata kursa u UI-ju | ACC-02 ima samo `POST /api/courses/{courseId}/members`; nema GET spiska. Nastavnik dodaje studenta po ID-ju naloga | vlasnik ACC-02 (Membership) | `GET` spisak aktivnih studenata kursa |
| B6 | Prava nad kursevima i članstvom | Host (Član 1) u **svim** okruženjima koristi `Team21CourseAuthorization`, `SessionAccountStatusReader` i `Team21CourseMembershipReader` nad ACC-02 skladištem; deny-all čitači su samo podrazumevane registracije modula. **Otvoreno (BL-M1-04):** čitač članstva ne razlikuje „nije član“ od „izvor nije dostupan“, pa se otkaz izvora vidi kao 404 i lokalni audit `NotCourseMember`. **Ugovor je dogovoren:** Team 10 je prihvatio `ICourseMembershipLookup` (`Platform.Membership.Contracts`, ishodi Found / NotFound / Unavailable / Failed; registracija u svim okruženjima; `IMembershipReader` ostaje nepromenjen), vidi §6 | Član 1 (BL-M1-04) sa Team 10 | integracija novog ugovora uz očuvano zaključavanje upisa; na zajedničkoj osnovi još ne postoji |
| B7 | UI ne zna ko sme da kreira ili arhivira kurs | Nema API-ja za prava korisnika nad kursevima; dugmad se prikazuju svima, a server odbija (403/404) | Team 21 ACC-01 backend (dogovor Član 1 i Član 2) | npr. `GET /api/courses/permissions` ili polja prava u `CourseDto` |
| B8 | Centralni audit odbijanja i vidljivosti | Uspešne grupne izmene su centralne i transakcione (`1357fef7`, M1 `TransactionalGroupAudit`). `IAuditTrail` (Denied) i `IVisibilityAuditWriter` i dalje pišu samo u log. Mapiranje je odobrio Team 12 (#321, komentar 7357193135): `access.denied` za `group.create`, `group.member.add`, `group.member.remove` (samo kada je centralni Access dozvolio, a servis potvrdio odbijanje) i za `material.read` (`policy_denied` za NotCourseMember/NotInGroup/CourseArchived, `account_not_active` za AccountNotActive; `NoRule` bez `CourseId`, Resource i `denialReason`; Unknown* se ne mapiraju) | Član 1 (centralni adapter i DI), Član 2 (povezivanje u `GroupService` i `MaterialVisibilityService`) | **Grupna potvrđena odbijanja: urađeno** (D9, `24cd47cd`, u kandidatu `ed8a6c5c`; runtime 4/4 tačno jedan `access.denied`). Centralni audit odbijanja čitanja materijala i Visibility audit: **odloženo** (zamrznut opseg, zavisi od BL-M1-04) |
| B9 | PostgreSQL u CI-u i deljeni runner | `.github/workflows/ci.yml` ne pokreće Team 21 testove. Zvanični lokalni put je M1 runner `scripts/test-team21-postgres.ps1`. Na `ed8a6c5c` Član 2 je izvršio runner `All` **104/104 na Windows-u** (2026-12-03). Ranije, na `71e54728`, Član 1 je prijavio runner `All` **104/104 na Windows-u** (Acc06 63/63, LeastPrivilegeAudit 4/4; vidi [README.md](README.md#rezultati-na-zajedničkoj-osnovi-71e54728-prijavio-član-1)). Linux izvršavanje i CI nisu urađeni | Član 1 (BL-M1-09), uz vlasnika workflow-a | konačan inventar posle preostalih integracija; Linux provera; Team 21 testovi u CI-u; CI dokaz na konačnom kandidatu |

## 2. Stavke Team 21 (unutar našeg vlasništva)

| # | Stavka | Stanje |
|---|---|---|
| T1 | Frontend: zastareli detalji kursa posle osvežavanja | **Rešeno** (`649d7671`): detalji i dijalog za arhiviranje prate listu sa servera; 401/403 brišu listu, detalje i dijalog; neuspelo ponovno čitanje posle 404/409 briše staru listu; posle gubitka pristupa poruka ne sadrži naziv kursa. Regresioni testovi u `CoursesPage.test.tsx` |
| T2 | **Konsolidacija PostgreSQL fixture-a** | `Groups/DisposableGroupsDatabases.cs` (ACC-06) i `Courses/CoursePostgreSqlTests.cs` (ACC-01, migrira u bazu iz connection string-a) koriste različite obrasce. Treba ih zameniti jednim deljenim M1-10 fixture-om, uz zadržavanje pravila: briše se samo ono što je test napravio |
| T3 | Model snapshot grupa | **Rešeno** (`95e5c83d`): `GroupsDbContextModelSnapshot.cs` sadrži `.IsConcurrencyToken()` za `GroupMember.IsDeleted`, bez nove migracije i bez promene šeme. Test `MigrationsSnapshotMatchesRuntimeModelForEveryProperty` poredi snapshot sa modelom za svako svojstvo |
| T4 | Demo publike tipa `Assignment` | **Potvrđeno, bez izmene koda** (provera na `95e5c83d`): `MaterialAudiences` upisuje samo `DemoGroupsSeeder` (Development + opt-in), a čita ih samo ACC-06 endpoint za reference materijala. ASN tok (`AssignmentGroupMembershipAdapter` → `GroupMembershipReader`) čita samo `GroupMembers` i `Groups`. Preostali rizik je higijena razvojne baze (vidi §4) |
| L4 | Asistent kao pozivalac grupnih izmena | **Rešeno** (`f3e17e4c`): HTTP testovi H02 i H10 (InMemory i PostgreSQL) potvrđuju odbijanje za asistenta i za asistenta sa `CanReview`, uz očuvano pravo pregleda |
| RP-03 | Result Pattern u frontendu | **Urađeno** (`51996c97`): `Team21Result<T>` (isti oblik kao deljeni `ApiResult<T>`); nijedan `throw` u Team 21 frontend modulima, uz statičku proveru |
| RP-BE | Result Pattern u backendu | **Otvoreno, čeka potvrdu pravila** (#323, #325; BL-M1-06): domenske zaštite u `Course.cs` (konstruktor, `Archive`) i guard okruženja u `CourseDevelopmentSeed.cs` bacaju izuzetke. Javni konstruktor `Course` koristi i `Platform.Coursework.Demo`, pa je potrebna koordinacija. Vlasnik: ACC-01 backend (Član 1) |
| BL-INT-01-M2 | HTTP fixture-i i politika neaktivnosti sesije | **Rešeno** (`a12a38b9`) |
| BL-M2-01 | Tehnički otkazi u `GroupService` | **Rešeno** (`ed49b356`): 503 sa fiksnom porukom; otkazivanje i defekt se propagiraju |
| BL-M2-04 | Frontend validacija odgovora, 503 i granica grešaka | **Rešeno** (`5ad4e5b3`) |
| BL-EXT-01 | ASN direktan pristup po ID-ju | **Rešeno na servisnom nivou** (`4e5f0b79`, IN09); hostovanje ASN-a ostaje B1 |
| BL-SH-01-M2 | Atomske grupne izmene sa centralnim auditom | **Rešeno** (`1357fef7`); sadržano u zajedničkoj osnovi `feature/team21-bl-sh-01-verified` (`71e54728`), na kojoj je Član 1 prijavio uspešnu proveru integracije |
| BL-DEP-01-M2 | Demo seed sa pravim nalozima (Student A i B u dve grupe, outsider) | **Urađeno na `ed8a6c5c`** (2026-12-03) po runbook-u Člana 1; runtime i ručna provera u [RUNBOOK.md](RUNBOOK.md#6-runtime-i-ručna-demonstracija-na-ed8a6c5c-2026-12-03) §6. Nalaz R-1 (GRANT za uklanjanje člana) ispravlja Član 1 |
| FLAKY-01 | Nestabilan test fokusa u `CoursesPage.test.tsx` | **Rešeno** (`38326717`, samo test, `vi.waitFor`); na `38326717` 659/659, i pod opterećenjem; ulazi kroz završni PR |

## 3. Završni handoff Članu 1 — kontrolna lista

Lanac grana: svaka M2 grana je napravljena od prethodne. `feature/acc-m2-final-fixes` (`a899ba9a`) sadrži ceo lanac M2-01 do M2-10, završne ispravke i dokumentaciju. M2-04-FINAL je na `feature/acc06-m2-04-attachment-visibility`, napravljenoj od `a899ba9a`; posle commit-a je **ta grana kandidat za spajanje**. Prvobitni M2-04 nema commit.

**Stanje 2026-12-02:**
- Član 1 je spojio M2 lanac (`5c807917`) u `feature/team21-final-integration` (`6d97bdcd`).
- Završni M2 BL zadaci su na `fix/team21-m2-final` (`4e5f0b79`) i `fix/team21-m2-sh-01` (`1357fef7`).
- Odobrena zajednička osnova je `feature/team21-bl-sh-01-verified` (`71e54728`). Član 1 ju je formalno potvrdio, prijavio rezultate izvršavanja (README) i odobrio dokumentacionu granu `fix/team21-m2-doc-01` od nje.
- Ništa od toga nije u `main`-u.

Stavke ispod koje su označene sa [x] odnose se na to stanje.

- [x] Spojiti lanac u ACC integracionu granu po dogovoru, bez force-a (urađeno u `6d97bdcd`; tekst ispod je istorijski). Od zajedničke osnove `f809a93c`, `feature/acc-m2-final-fixes` (`95e5c83d`) i grane Člana 1 `acc-integration-m1-10` (`5337b2e4`) i `acc-integration-m1-09` (`4598c583`) ne menjaju nijedan isti fajl (provereno 2026-11-30), pa tekstualni konflikti nisu očekivani. Od `m1-02` se odvaja šest međusobno razdvojenih M1 grana (`m1-04`, `m1-06`, `m1-09`, `m1-10-result-pattern`, `m1-11`, `acc-integration-result-pattern`). Simulacija `git merge-tree` (2026-11-30) pokazala je da se spajaju bez konflikta, međusobno i sa M2; treba ih spojiti prve. Posle spajanja ipak proveriti ponašanje: IDN status adapter iz `m1-02` zajedno sa ACC-06 HTTP testovima (M2-08).
- [x] **PR #329** (na zajedničkoj osnovi Team 21 endpointi koriste `Platform.Access.Middleware`; nijedna pojava `Platform.Access.AspNet` u backend-u): `main` je preimenovao imenski prostor `Platform.Access.AspNet` u `Platform.Access.Middleware`. Pri spajanju sa `main`-om ažurirati `using` u `Team21.Acc.Api/Groups/GroupEndpoints.cs`, `Groups/MaterialEndpoints.cs`, `Courses/CourseEndpoints.cs`, `Platform.Api/Modules/Team21/Integration/*` i u odgovarajućim testovima; inače build ne prolazi.
- [x] **ACC-01 frontend i PR #267:** autor (aleksandarskopljak) je svoj rad uskladio sa M2 u PR #367 (`925c2261`), koji je uključen u konsolidovanu M2 isporuku. PR #267 je i dalje otvoren; zatvaranje je odluka autora (vidi `../TEAM21-INTEGRATION-HANDOFF.md` §4.4).
- [x] Na zajedničkom commit-u `71e54728` pokrenuti runner `All` i backend bez PostgreSQL-a (Član 1, prijavljeno: 104/104 i 542 prošlo / 81 preskočeno; TRX još nije dostavljen Članu 2).
- [x] Frontend test i build: na `38326717` (`ed8a6c5c` + ispravka testa) 659/659, build uspeo (Član 2, 2026-12-03).
- [x] M1 test `SessionCurrentActorHostIntegrationTests.ValidatedTeacherReachesRealServiceAndSuppliesCreatedBy` je, prema Članu 1, rešen na `71e54728`.
- [ ] **T2 / B9:** M1-10 deljeni PostgreSQL fixture i CI servis; zatim prebaciti `DisposableGroupsDatabases` i `CoursePostgreSqlTests` na njega.
- [x] **B6:** host registruje prave čitače u svim okruženjima. `ICourseMembershipReader` mora vratiti samo članstvo **traženog** kursa; ACC-06 to dodatno proverava (M2-01, M2-03).
- [ ] **BL-M1-04:** čitač članstva treba da razlikuje „nije član“ od „izvor nije dostupan“ (Član 1 sa Team 10). Ugovor `ICourseMembershipLookup` je prihvaćen, a implementacija je prijavljena samo lokalno (§6). Tek posle integracije Član 2 povezuje odbijanja koja zavise od članstva i Visibility audit (B8).
- [ ] **B1:** kada ASN bude hostovan, registrovati adapter u `GroupsModule.AddGroups`, bez paralelne registracije `InMemoryGroupMembership`:
  ```csharp
  services.AddScoped<Platform.Assignments.Contracts.IGroupMembership, AssignmentGroupMembershipAdapter>();
  ```
- [ ] Development profil samostalnog demo-a: dodati `Team21__DemoSeed__Enabled=true` (deljeni `launchSettings`/`appsettings`, odluka Člana 1). Isti opt-in sada pokriva i ACC-01 demo kurseve (`CourseDevelopmentSeed`).
- [x] **Demo sa pravim nalozima (BL-DEP-01):** izvršen na `ed8a6c5c` (RUNBOOK §6), uključujući ručnu proveru u pregledaču.
- [ ] **R-1 (Član 1):** u runbook-u `demo-m2.md` dopuniti `GRANT UPDATE ("IsDeleted","DeletedAt","DeletedBy","UpdatedAt","UpdatedBy") ON groups."GroupMembers" TO <runtime uloga>;`. Kod i PG testovi su ispravni. Otvoreno dok Član 1 ne potvrdi ispravku.
- [ ] **B6b — FAIL (Team 1, preko Člana 1):** `frontend/src/auth/AuthContext.tsx` ne sinhronizuje sesiju između tabova; posle odjave ili promene naloga u drugom tabu prvi tab prikazuje ranije učitane zaštićene podatke do akcije ili osvežavanja. Server odbija ispravno; Team 21 komponente brišu prikaz na 401/403/404 i resetuju se po `userId`. Predlog: ponovo pročitati `/api/auth/me` na `visibilitychange`/`focus`. Team 21 kod se ne menja.
- [ ] **FLAKY-01:** uključiti `fix/team21-m2-coursespage-focus-flake` (`38326717`) u završni PR.
- [x] **B8, uspešne izmene:** centralni transakcioni audit za grupe (`1357fef7` + M1 `TransactionalGroupAudit`) i kurseve (M1 `TransactionalCourseAudit`; atomičnost kursa je PRIJAVLJENA u #321, komentar 7321552124, i M2 je nije ponovo proveravao).
- [x] **B8, potvrđena grupna odbijanja:** D9 (`24cd47cd`) po #321/7357193135, u kandidatu `ed8a6c5c`; runtime 4/4.
- [ ] **B8, odbijanja čitanja materijala i Visibility audit:** odloženo (zamrznut opseg); zavise od BL-M1-04.
- [ ] **LAB-03 (PR #304):** nema preklapanja fajlova sa Team 21 i ne menja build Team 21. Otvorena pitanja za integraciju (vlasnik LAB, Team 13; Team 21 kod se ne menja):
  - **pitanje tumačenja, ne potvrđen defekt:** LAB-03 traži da se laboratorija ne otvara „van dozvoljenog konteksta", a ACC-06 da „članovi jedne grupe ne vide zatvorene materijale druge". Specifikacija ne kaže da li je sama laboratorija takav materijal ili samo zadatak (ASN) koji je na nju vezan. Ako jeste, student grupe B bi mogao da otvori objavljenu laboratoriju zadatka grupe A kroz `GET /api/laboratories/{id}`. Odluku treba doneti sa LAB/ASN vlasnicima i asistentom pre bilo kakve izmene (B3);
  - LAB uzima ulogu u kursu iz `Platform.LabVisibility.Contracts.ICourseMembership` (DEV stub), a ACC-06 iz `ICourseMembershipReader`. Oba treba vezati za isti ACC-02 izvor, inače odluke mogu da se razlikuju;
  - `LaboratoryService` sada zavisi od `ILabPublicContentReader`, a host ima `ValidateOnBuild = true`. Posle spajanja sa `main`-om zato pokrenuti Team 21 HTTP testove, koji podižu ceo host.
- [ ] **Prilozi (B4):** kada vlasnik AUT-05/AUT-10 isporuči modul, isporuka sadržaja mora prvo da pozove `IMaterialVisibilityService.CanAccessAsync(new MaterialRef(MaterialType.Attachment, id), MaterialAction.Read)` i posle neuspeha ne sme da čita sadržaj (ugovor iz `AttachmentContentBoundaryTests`). Tada Team 21 povezuje pravi modul i dodaje upravljanje publikom.
- [ ] **Otkaz zavisnosti (M2-04-FINAL pregled):** u `MaterialVisibilityService` tehnička greška pojedinačnog čitača (`DbException`, `TimeoutException`, `HttpRequestException`, otkazivanje koje pozivalac nije tražio, ili izuzetak koji neku od njih obavija) daje `Error.Internal` „Material visibility is temporarily unavailable." (ProblemDetails 500), nikad dozvolu ni praznu listu; loguje se samo tip izuzetka i korelacija. Tehnička greška audita odbijanja ne menja odluku: ostaje 404, a izgubljen audit zapis se loguje kao greška. Programerski defekt i otkazivanje pozivaoca se propagiraju. Za ACC-06 zato nije potrebna izmena host-a. Za budući Team 21 adapter `ICourseMembershipReader` nad ACC-02 (Član 1, B6): greška izvora treba da ostane tehnički izuzetak jednog od ovih tipova (ili da ga obavija), adapter mora da prosledi `CancellationToken` i ne sme da pretvara grešku u `null`, jer `null` znači „nije član" (tihi 404 umesto prijave otkaza). Izgubljeni audit zapisi su trenutno samo u logu; centralni AUD za odbijanja (B8) još nije implementiran. `GroupService` za isti tip otkaza vraća 503 (`Error.Unavailable`, BL-M2-01), a `MaterialVisibilityService` 500; to je poznata razlika, a ne greška u dokumentaciji.
- [ ] **BL-M1-07:** sanitizovana granica izuzetaka u host-u (`AddProblemDetails`, `UseExceptionHandler`) **ne postoji** u `Program.cs`. Odluka Člana 1: ne uvoditi je preventivno, nego prvo utvrditi konkretan obavezni zahtev projekta i uskladiti izmenu deljenog host-a sa vlasnicima. Stavka ostaje **otvorena**; nije ni završena ni proglašena opcionom.
- [ ] **RP-BE:** posle potvrde pravila o Result Pattern-u, prepraviti `Course.cs` i `CourseDevelopmentSeed.cs` uz koordinaciju sa vlasnikom `Platform.Coursework.Demo`. Član 1 je prijavio lokalnu implementaciju (BL-M1-06, §6); čeka pregled kompatibilnosti i vlasništva, pa integraciju.
- [ ] Do zatvaranja B1–B6 dokumentovati da ACC-06 štiti **reference** materijala i ASN odluke na servisnom nivou, ali **ne** stvarni ASN/LAB sadržaj kroz HTTP.
- [ ] **Predaja:** pokretanje iz čistog okruženja (BL-OPS-01), ručna demonstracija u pregledaču, Team 21 izvršavanje u CI-u i jedan PR ka `main`-u sa odobrenjem člana drugog tima (BL-PROC-01). Ništa od toga još nije urađeno.

## 4. Izolacija demo baze
- Demo podaci nastaju samo u Development okruženju uz izričit `Team21:DemoSeed:Enabled=true` (M2-05). Normalno pokretanje ih ne pravi.
- Razvojne baze seed-ovane **pre M2-05** (kada je seed u Development-u bio automatski) i dalje imaju demo grupe i članstva sa fiksnim ID-jevima iz `DemoIds`. Te ID-jeve `GroupService` nikad ne pravi, pa ne mogu slučajno da postanu deo stvarnog zadatka, ali ih ACC-06 i ASN čitači i dalje vide.
- Bezbedan postupak: samostalni demo pokretati nad **posebnom lokalnom bazom**, napravljenom samo za demo (vidi [RUNBOOK.md](RUNBOOK.md#4-lokalno-pokretanje-development)). **Ne brisati** podatke u deljenim ili tuđim bazama radi čišćenja demo redova.

## 5. Šta se ne tvrdi

- Puna usklađenost sa SEC zahtevima, a posebno SEC-08 (odnosi se na pokušaje i revizije laboratorija).
- Usklađenost sa kriterijumima eliminacije (poseban dokument ne postoji u repozitorijumu).
- Puna ASN/LAB integracija i zaštita stvarnog sadržaja.
- Integracija sa AUT-05/AUT-10: modul priloga ne postoji; u testovima je TEST DOUBLE.
- Izvršavanje Team 21 testova u CI-u ni na Linux-u (runner je prijavljen samo na Windows-u).
- Centralni audit odbijanja čitanja materijala i vidljivosti (mapiranje odobreno, odloženo); potvrđena grupna odbijanja jesu centralna (D9).
- Razlikovanje otkaza izvora članstva od „nije član“ (BL-M1-04).
- Granica izuzetaka u host-u (BL-M1-07) i odluka o Result Pattern-u u `Course.cs` (BL-M1-06).
- Production pokretanje i pokretanje iz čistog okruženja van Development demo-a (demo i ručna provera su urađeni na `ed8a6c5c`).
- Brisanje zaštićenog prikaza posle promene sesije u drugom tabu (B6b, Team 1).
- Stvarni gubitak potvrde COMMIT-a na mrežnom nivou: testiran je samo simulacijom (interceptor posle COMMIT-a).
- HTTP end-to-end za ASN tokove: dokaz je na servisnom nivou.
- Da je Član 2 sam izvršio ili ponovio rezultate na `71e54728`: rezultate je prijavio Član 1, a TRX izveštaji još nisu dostavljeni.
- Da su prošli svi testovi cele aplikacije.
- Implementaciju iz prijavljenog lokalnog rada Člana 1 (§6): ništa od toga nije na `71e54728`.

## 6. Koordinacija sa Članom 1 (2026-12-02): prijavljeni lokalni rad i dogovori

Sve u ovoj sekciji je **PRIJAVLJENO** od Člana 1. Navedeni commit-ovi su lokalni, Član 2 nema pristup tim objektima i nije ih proveravao, i oni **nisu** deo zajedničke osnove `71e54728`.

| Stavka | Lokalna grana i commit (prijavljeno) | Prijavljena provera | Ugovor ili odobrenje | Šta ostaje |
|---|---|---|---|---|
| **BL-M1-04**: čitanje članstva sa ishodom „nedostupno“ | `feature/team21-bl-m1-04`, pripremni commit `1790f36e` | 93/93 testova | Team 10 je prihvatio `ICourseMembershipLookup` u `Platform.Membership.Contracts`: ishodi Found / NotFound / Unavailable / Failed, registracija u svim okruženjima, `IMembershipReader` ostaje nepromenjen ([PR #408, komentar 7358144956](https://github.com/owlCoder/security-lab/pull/408#issuecomment-7358144956)). Član 1 je odobrio PR #408, ali u trenutku izveštaja nije bio spojen; PR sa implementacijom lookup-a još nije identifikovan | Član 1 integriše novi ugovor uz očuvano zaključavanje upisa |
| **Centralni audit odbijanja** | `feature/team21-bl-sh-01-denial-audit`, od `71e54728`; SHA adaptera i objava još nisu dostavljeni | 24/24 testova adaptera i DI-ja | ugovori i implementacija `IGroupDenialAudit`, `IMaterialReadDenialAudit`, `Acc06DenialAudit`; mapiranja Team 12 iz [#321, komentar 7357193135](https://github.com/owlCoder/security-lab/issues/321#issuecomment-7357193135) | objava i predaja adaptera; zatim Član 2 povezuje **potvrđena** grupna odbijanja |
| **BL-M1-06**: Result Pattern za `Course` | `feature/team21-bl-m1-06`: `351b47d6` (Result Pattern za kurs), `4bc42984` (kompatibilnost sa Team 8 i Team 10), `c8d8f15c` (ispravka `DemoSeedHostedService` i regresioni test) | 342 uspešna izvršavanja testova kroz prijavljena pokretanja (ne nužno 342 različita testa); ceo backend build uspeo | — | pregled kompatibilnosti i vlasništva, pa integracija. Prijavljeno je da `DemoSeedHostedService` više ne seed-uje grupe kada seed kursa ne uspe |

**Audit odbijanja: dogovorena pravila** (bez implementacije u ovoj grani):
- Grupe (`group.create`, `group.member.add`, `group.member.remove`): `access.denied` samo kada je centralni Access dozvolio zahtev, a ACC-06 servis potvrdio stvarno odbijanje. Ne duplirati centralne Access događaje i ne izmišljati neproverene ID-jeve resursa.
- `material.read`: NotCourseMember, NotInGroup i CourseArchived → `policy_denied`; AccountNotActive → `account_not_active`; NoRule (potvrđeno odsustvo pravila posle uspešnog upita) bez `CourseId`, Resource i `denialReason`. Ostali razlozi se ne mapiraju automatski.
- Ishodi **Unavailable** i **Failed** nikad ne daju potvrđen `access.denied`. Neuspeh upisa odbijanja ne menja HTTP ishod.
- Član 2 povezuje nezavisno potvrđena grupna odbijanja kada dobije objavljen adapter. Odbijanja koja zavise od članstva i Visibility audit dolaze posle BL-M1-04. Ne praviti duplikat adaptera.

**Demo ugovor (BL-DEP-01), Development:**

| Uloga | ID |
|---|---|
| Kurs OIB-2026 | `21000000-0000-0000-0000-000000000001` |
| Admin | `11111111-1111-1111-1111-111111111111` |
| Nastavnik | `44444444-4444-4444-4444-444444444444` |
| Student A | `22222222-2222-2222-2222-222222222222` |
| Blokiran nalog (samo negativni scenariji, nije drugi nastavnik) | `55555555-5555-5555-5555-555555555555` |
| Student B, outsider | nemaju unapred zadat ID: prave se kao aktivni Student nalozi kroz `POST /api/admin/accounts`, a koristi se ID iz odgovora 201 |

- Nastavnik upisuje Student A i Student B u OIB-2026 kroz pravi Membership tok; outsider ostaje neupisan.
- Bez izmišljenih GUID-ova, direktnih upisa u bazu i zaobilaženja sesije, autorizacije ili Membership-a.
- Konfiguracija: `Team21__DemoSeed__Enabled=true`, `Team21__SeedTeacherDemo=true` i lokalno podešen `Seed__DevelopmentPassword` (lozinka se nikad ne upisuje u dokumentaciju).
- Implementacija demo-a i ručna provera u pregledaču još **nisu urađene**.

**Dogovoren redosled do predaje (Član 1 i Član 2):**
1. Sačuvati BL-DOC-01 i centralni adapter za audit odbijanja.
2. Pregledati postojeće izmene `DemoSeedHostedService` (`c8d8f15c`).
3. Pripremiti preostali M2 demo rad i nezavisno potvrđena grupna odbijanja.
4. Integrisati nove Membership ugovore kada budu dostupni, uz očuvano zaključavanje upisa.
5. Završiti BL-M1-04 i odbijanja i Visibility audit koji zavise od članstva.
6. Integrisati BL-M1-06 posle pregleda kompatibilnosti i vlasništva.
7. Uneti nalaze BL-EXT-02 i ažurirati dokumentaciju.
8. Na istom konačnom SHA-u: pokretanje iz čistog okruženja, prava demonstracija, puna regresija i CI.
9. Tapiz, međutimski review, potrebna odobrenja i završni PR ka `main`-u.
10. Lična priprema i lične izjave o upotrebi AI-a (BL-IND-01 može paralelno).

**Napomena o procesu (Pravila §2.4).** Sledeći PR-ovi Team 21 spojeni su bez odobrenja člana drugog tima, a veza sa zadatkom na Tapiz Boards u njima nije pronađena. Ciljali su integracione grane Team 21, ne `main`. Navedeni su radi transparentnosti; istorija se ne menja.

| PR | Cilj | Odobrio | Napomena |
|---|---|---|---|
| #367 (ACC-01 frontend) | `feature/acc-m2-final-fixes` | Član 2 (Team 21) | spojio Član 2, 2026-12-01 |
| #369 (ACC-06 frontend) | `feature/acc-m2-final-fixes` | Član 2 (Team 21) | spojio Član 2, 2026-12-01 |
| #384 (M2 konsolidacija) | `feature/acc-m2-final-fixes` | Član 1 (Team 21) | spojio autor, 2026-12-01 |
| #394 (M1-08) | `feature/acc-integration-member1` | nema review-a | spojio autor, 2026-12-02 |

CI provere su za sva četiri PR-a bile uspešne. M2 korektivne grane posle 2026-12-01 (`fix/team21-m2-*`) objavljene su bez PR-a i ulaze kroz završni PR ka `main`-u, koji mora imati odobrenje člana drugog tima, uspešan CI i Tapiz link.

Opcioni refaktori čekaju dok obavezni kriterijumi predaje ne budu ispunjeni. Zajednička osnova, `main` i objavljene integracione grane se ne menjaju bez dogovora.
