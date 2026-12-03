# KT2 runbook: postavka, testovi, demonstracija

Komande se pokreću iz korena repozitorijuma u Git Bash-u, osim ako nije drugačije navedeno.

Potrebno:
- .NET SDK 10;
- Node 22.12+ ili 24+ (radi i sa 24.14 uz upozorenje EBADENGINE);
- Docker Desktop, samo za PostgreSQL testove.

## 1. Backend testovi bez baze

```bash
dotnet build backend/Team21.Acc.slnx
dotnet test backend/Team21.Acc.Tests/Team21.Acc.Tests.csproj
```

Na završnom kandidatu `ed8a6c5c` Član 2 je izvršio: **594 prošlo, 0 palo, 81 preskočeno** (2026-12-03). Ranije, na zajedničkoj osnovi `71e54728`, Član 1 je prijavio **542 prošlo, 0 palo, 81 preskočeno** (očekivano preskočeni opt-in PostgreSQL testovi; vidi [README.md](README.md#rezultati-na-zajedničkoj-osnovi-71e54728-prijavio-član-1)). Istorijski na `1357fef7` (izvršio Član 2): 541 prošlo, 1 palo (M1 test, kasnije ispravljen), 81 preskočeno.

## 2. Backend testovi sa privremenim PostgreSQL-om

Na `ed8a6c5c` runner `-Profile All` (izvršio Član 2, Windows): **104/104** (Course 12, Identity 2, LeastPrivilegeAudit 4, DevelopmentMembership 1, GroupAudit 1, EnrollmentLock 21, Acc06 63); kontejner runner-a je posle uklonjen.

**Zvaničan put je M1 runner** (vidi [`../README.md`](../README.md)): `./scripts/test-team21-postgres.ps1 -Profile Acc06` i `-Profile LeastPrivilegeAudit` (ili `-Profile All`). Runner sam pravi označen privremeni kontejner, baze i uloge, i proverava inventar slučajeva. Na `71e54728` Član 1 je prijavio `All` **104/104 na Windows-u** (Acc06 63/63, LeastPrivilegeAudit 4/4). Linux izvršavanje i CI još nisu urađeni. Ručni postupak ispod ostaje samo za ciljane lokalne provere.

Testovi najmanjih prava (`Category=LeastPrivilegeAuditPostgreSql`) rade samo kada su, pored `TEAM21_ACC_TEST_POSTGRES` (vlasnik `team21_m109_*` baze), postavljeni i `TEAM21_ACC_TEST_AUDIT_RUNTIME`, `TEAM21_ACC_TEST_AUDIT_NO_INSERT` i `TEAM21_ACC_TEST_AUDIT_READER` (uloge bez vlasništva nad šemom); u suprotnom se preskaču.

Ostali PostgreSQL testovi rade samo kada je postavljen `TEAM21_ACC_TEST_POSTGRES`.

**Ta promenljiva sme da pokazuje samo na disposable test server čiji nalog ima `CREATEDB`, nikad na aplikacioni, deljeni ni produkcioni server.**
- Testovi prave baze `t21_acc06_<guid>` i brišu samo njih (`Groups/DisposableGroupsDatabases.cs`).
- Baza navedena u connection string-u se nikad ne briše.
- Izuzetak: postojeći ACC-01 test `CoursePostgreSqlTests` primenjuje migracije u bazu iz connection string-a, a svoje redove vraća rollback-om. I zato server mora biti disposable.

```bash
# 1) privremeni server, samo na loopback-u, bez imenovanih volumena, nasumična lozinka
NAME="t21-test-pg-$(date +%s)"
PGPW=$(python -c "import secrets;print(secrets.token_hex(24))")   # ili: PGPW=$(openssl rand -hex 24)
docker run -d --rm --name "$NAME" --label team21.task=kt2 \
  -e POSTGRES_USER=t21_test -e POSTGRES_PASSWORD="$PGPW" -e POSTGRES_DB=t21_test_admin \
  -p 127.0.0.1:55432:5432 postgres:17-alpine
until docker exec "$NAME" pg_isready -U t21_test -d t21_test_admin >/dev/null 2>&1; do sleep 1; done

# 2) promenljiva samo za ovaj proces testova
TEAM21_ACC_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Database=t21_test_admin;Username=t21_test;Password=$PGPW" \
  dotnet test backend/Team21.Acc.Tests/Team21.Acc.Tests.csproj

# samo PostgreSQL scenariji
TEAM21_ACC_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Database=t21_test_admin;Username=t21_test;Password=$PGPW" \
  dotnet test backend/Team21.Acc.Tests/Team21.Acc.Tests.csproj --filter "Category=PostgreSql"

# 3) provera da nisu ostale test baze, pa čišćenje (--rm briše i anonimni volume)
docker exec "$NAME" psql -U t21_test -d t21_test_admin -Atc "SELECT count(*) FROM pg_database WHERE datname LIKE 't21_acc06_%'"
docker stop "$NAME"; unset PGPW
```

Istorijski na `1357fef7` (izvršio Član 2, ručni postupak): **623 otkrivena, 618 prošlo, 1 palo (M1 test, kasnije ispravljen na `71e54728`), 4 preskočena (najmanja prava)**; najmanja prava posebno 4/4. Za zajedničku osnovu važe rezultati runner-a iznad. Posle svakog pokretanja proveri da nije ostala nijedna test baza (korak 3). Ako je port 55432 zauzet, izaberi drugi slobodan port i promeni ga na oba mesta. Ne zaustavljaj i ne briši kontejnere drugih projekata.

**Mutaciona provera:** posle privremene izmene koda **ponovo izgradi projekat** pre `dotnet test --no-build`. U suprotnom se izvršavaju stari DLL-ovi (M2-08).

## 3. Frontend

```bash
cd frontend
npm ci          # tačne verzije iz package-lock.json
npm test        # ed8a6c5c + 38326717: 51 fajl, 659 prošlo (istorijski na 1357fef7: 638)
npm run build   # tsc --noEmit && vite build
```

## 4. Lokalno pokretanje (Development)

Postavka baze i migracija je ista kao u [`../README.md`](../README.md): `docker compose up -d db`, `ConnectionStrings:Team21` u user-secrets, pa `dotnet ef database update` za `CoursesDbContext` i `GroupsDbContext`.

Novo u KT2: demo podaci se **ne** upisuju sami pri pokretanju (M2-05). Upisuju se samo u Development okruženju, uz izričit opt-in.

**Izolacija demo baze:** samostalni demo pokreći nad **posebnom lokalnom bazom**, napravljenom samo za demo. Tako demo redovi (fiksni ID-jevi iz `DemoIds.cs`) ne ulaze u bazu koju koristiš za drugi rad. Postojeće baze ne briši; posebno ne briši deljene ili tuđe baze radi čišćenja demo podataka.

```bash
# 1) posebna demo baza u tvom lokalnom db kontejneru (iz docker-compose.yml); ništa postojeće se ne briše
docker compose up -d db
docker compose exec db sh -c 'createdb -U "$POSTGRES_USER" team21_demo'

# 2) migracije i pokretanje samo nad tom bazom (lozinku uzmi iz svog lokalnog .env, ne commit-uj je)
export ConnectionStrings__Team21="Host=localhost;Port=5432;Database=team21_demo;Username=<user>;Password=<password>"
dotnet ef database update --context CoursesDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
dotnet ef database update --context GroupsDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
Team21__DemoSeed__Enabled=true dotnet run --project backend/Platform.Api --urls http://localhost:5080 -- --environment Development
```

Razvojne baze koje su seed-ovane pre M2-05 već sadrže demo grupe i članstva. Za njih važi isto: za demo koristi novu, posebnu bazu umesto da brišeš postojeće redove.

Bez opt-in-a log prikazuje `ACC-06 demo seed is off (Development and Team21:DemoSeed:Enabled=true required)`.

**Ograničenje live demo-a:** frontend više ne šalje `X-Test-User`. Odgovor 200 zahteva pravu prijavu i sesiju za nalog koji čitači prepoznaju. Host u svim okruženjima koristi autoritativne čitače (IDN status iz sesije, ACC-02 članstvo), ali demo ID-jevi iz `DemoIds.cs` nisu provizionisani IDN nalozi.

Dogovoren demo ugovor (BL-DEP-01) je u [HANDOFF.md](HANDOFF.md) §6:
- kurs OIB-2026 i nalozi admin, nastavnik, Student A i blokiran nalog `5555…` imaju fiksne ID-jeve; `5555…` se koristi samo u negativnim scenarijima;
- Student B i outsider se prave kao pravi aktivni Student nalozi kroz `POST /api/admin/accounts` (koristi se ID iz odgovora 201);
- nastavnik upisuje Student A i B kroz pravi Membership tok, a outsider ostaje neupisan;
- konfiguracija: `Team21__DemoSeed__Enabled=true`, `Team21__SeedTeacherDemo=true` i lokalni `Seed__DevelopmentPassword`, koji se ne upisuje u dokumentaciju.

**Demo sa pravim nalozima je izvršen na `ed8a6c5c` (2026-12-03)** po runbook-u Člana 1 (`demo-m2.md`, paket `M2-handoff-ed8a6c5c`, van repozitorijuma); rezultati su u §6. Runbook zahteva jednu ispravku (R-1, Član 1, otvoreno dok je Član 1 ne potvrdi): runtime uloga mora imati `UPDATE ("IsDeleted","DeletedAt","DeletedBy","UpdatedAt","UpdatedBy") ON groups."GroupMembers"`, inače uklanjanje člana vraća 500. Lozinke, TOTP tajne i ključevi se ne upisuju u dokumentaciju. Ranije, pre tog demo-a, **ručna demonstracija u pregledaču nije bila izvršena**, a pouzdana demonstracija bezbednosnih pravila su imenovani automatizovani testovi ispod. HTTP testovi idu kroz pravi `Platform.Api` pipeline, ali nisu zamena za ručnu proveru.

## 5. Scenariji za demonstraciju

Svaki scenario se pokreće sa `dotnet test backend/Team21.Acc.Tests/Team21.Acc.Tests.csproj --filter "<filter>"`. Za PostgreSQL varijantu dodaj promenljivu iz §2.

### Pozitivni

| # | Scenario | Filter |
|---|---|---|
| P1 | Nastavnik kreira grupu, dodaje i uklanja člana (sesija i CSRF) | `Name~Teacher_ManagesGroupAndMembers_WithSessionAndCsrf` |
| P2 | Student grupe A vidi svoj materijal | `Name~GroupBStudent_CannotListOrOpenGroupARestrictedMaterial` (deo sa StudentA) |
| P3 | Student grupe A vidi i pokreće zadatak grupe A (ASN-05, servisni nivo) | `Name~GroupAStudent_SeesAndStartsGroupAAssignment` |
| P4 | Ovlašćen korisnik kreira i arhivira kurs; istorija ostaje | `Name~Create_ValidRequest_CreatesCourse\|Name~ArchiveDisallowsNewEnrollmentAndPreservesCourseData` |
| P5 | Ponovni ulazak u grupu posle uklanjanja (PostgreSQL) | `Name~ReAddAfterRemoval_KeepsDeletedRowAndIndexAllowsOnlyOneActiveRow` |

### Negativni

| # | Scenario | Filter |
|---|---|---|
| N1 | Student, nastavnik drugog kursa i autsajder ne mogu da menjaju grupe | `Name~NonTeacher_CannotCreateGroupOrChangeMembers` |
| N2 | IDOR između kurseva i grupa | `Name~Teacher_CannotChangeGroupOfAnotherCourse\|Name~Teacher_CannotRemoveMemberOfAnotherGroupThroughWrongGroupPath` |
| N3 | CSRF koji nedostaje, lažan je ili je iz druge sesije | `Name~Mutation_WithoutValidCsrfToken_ChangesNothing` |
| N4 | Lažno zaglavlje identiteta bez sesije | `Name~IdentityHeaderWithoutCookieCannotAuthenticate` |
| N5 | Grupa B ne vidi materijal grupe A | `Name~GroupBStudent_CannotListOrOpenGroupARestrictedMaterial` |
| N6 | Uklanjanje člana odmah ukida pristup | `Name~RemovingMembership_RevokesAccessOnNextRequest` |
| N7 | Arhiviran kurs i grupa odbijaju izmene | `Name~ArchivedCourseAndGroup_RejectChanges` |
| N8 | Istovremeno uklanjanje uz stvarno zaključavanje reda (PostgreSQL) | `Name~RemoveMember_LoserWaitsOnWinnersRowLock` |
| N9 | Greška pri proveri članstva odbija zadatak grupe | `Name~MembershipLookupFailure_DeniesGroupAssignment` |
| N10 | Neovlašćeno kreiranje i arhiviranje kursa | `Name~Create_UserWithoutPermission_ReturnsForbidden\|Name~Archive_UserWithoutPermission_ReturnsNotFound` |
| N11 | Prilozi: druga grupa, bez grupe, drugi kurs, lista, uklanjanje, blokiran nalog, arhiviran kurs, nepoznat prilog (M2-04-FINAL) | `FullyQualifiedName~AttachmentVisibilityHttpTests` |
| N12 | Prilozi: sadržaj se ne čita bez ACC-06 odobrenja (provajder samo u testovima) | `FullyQualifiedName~AttachmentContentBoundaryTests` |
| N13 | Otkaz zavisnosti vidljivosti: tehnička greška čitača daje 500 sa fiksnom porukom, greška audita zadržava 404, defekt i otkazivanje pozivaoca se propagiraju | `FullyQualifiedName~MaterialVisibilityDependencyFailureTests` |
| N14 | Otkaz zavisnosti grupa: 503 sa fiksnom porukom, bez izmene (BL-M2-01) | `Name~GroupServiceDependencyFailure_Returns503WithoutChange\|FullyQualifiedName~GroupServiceDependencyFailureTests` |
| N15 | Audit ne potvrdi upis: 503, ništa nije sačuvano (BL-SH-01-M2) | `Name~AuditNotConfirmed_Returns503AndCommitsNothing\|Name~MutationAuditFailure_PreventsCommit` |
| N16 | Nepotvrđen ishod COMMIT-a: 503 „could not be confirmed“, bez ponavljanja (simulirano interceptorom) | `Name~CommitOutcomeUnknown_Returns503UnconfirmedWithoutRetry` |
| N17 | Otkazivanje pozivaoca tokom COMMIT-a se propagira | `Name~CallerCancellationDuringCommit_Propagates` |
| N18 | Najmanja prava: bez `INSERT` na auditu mutacija daje 503 i rollback (posebne uloge, §2) | `Name~GroupMutationsEnforceLeastPrivilege` |
| N19 | ASN: direktan pristup zadatku po ID-ju prati članstvo u grupi (servisni nivo) | `Name~DirectAccessById_FollowsGroupMembership` |

Frontend scenariji (sesija, CSRF, brisanje podataka posle 401 i odjave, kasni odgovori, dvostruko slanje) nalaze se u `frontend/src/components/acc06/Acc06.test.tsx` i `frontend/src/pages/CoursesPage.test.tsx`; pokreću se sa `npm test`.

## 6. Runtime i ručna demonstracija na `ed8a6c5c` (2026-12-03)

Nalozi: admin, nastavnik i Student A iz seed-a; Student B i outsider napravljeni kroz `POST /api/admin/accounts` (201). Admin i nastavnik prolaze MFA, a svaka izmena nosi `X-CSRF-TOKEN`.

| # | Korak | Očekivano i dobijeno |
|---|---|---|
| R1 | Nastavnik upisuje Student A i B u OIB-2026 (ACC-02) | 201 / 201; ponovni upis 409; outsider ostaje neupisan |
| R2 | Nastavnik dodaje Student A u grupu A i Student B u grupu B | 201; duplikat 409; neupisan nalog 422 |
| R3 | Nastavnik uklanja člana | 204 (posle ispravke R-1); ponovo 404 |
| R4 | Upisan Student A pokušava izmene grupa (D9) | 404; tačno jedan `access.denied` po pokušaju, pravi `course_id` |
| R5 | Materijali | Student A: d00a i d0cc; Student B: samo d0cc, d00a 404; outsider 404; nastavnik oba |
| R6 | Audit (upiti samo za čitanje nad `audit.audit_events`) | tačno jedan zapis po uspešnoj izmeni; odbijene izmene ne ostavljaju lažan zapis o uspehu; primenljiva D9 odbijanja imaju tačno jedan centralni `access.denied` |
| R7 | Pregledač (student) na `ed8a6c5c`: ACC-06 A/B vidljivost, dodavanje i uklanjanje člana, outsider, promena naloga u istom tabu | PASS. ACC-01 kreiranje i arhiviranje i tastatura u dijalogu za arhiviranje provereni su ranije, na `66d36b6a` (isti Team 21 kod) |
| R8 | Pregledač: promena naloga u **drugom** tabu | **FAIL** — prvi tab prikazuje stare podatke do akcije ili osvežavanja; server odbija ispravno. Spoljni nalaz B6b (Team 1, `AuthContext`), vidi [HANDOFF.md](HANDOFF.md) |
