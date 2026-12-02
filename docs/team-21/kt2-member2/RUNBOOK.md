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

Očekivano: **399 prošlo, 0 palo, 50 preskočeno**. Preskočeni su opt-in PostgreSQL testovi (`Category=PostgreSql`).

## 2. Backend testovi sa privremenim PostgreSQL-om

PostgreSQL testovi rade samo kada je postavljen `TEAM21_ACC_TEST_POSTGRES`.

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

Očekivano: **449 prošlo, 0 palo, 0 preskočeno**, i 0 zaostalih test baza. Ako je port 55432 zauzet, izaberi drugi slobodan port i promeni ga na oba mesta. Ne zaustavljaj i ne briši kontejnere drugih projekata.

**Mutaciona provera:** posle privremene izmene koda **ponovo izgradi projekat** pre `dotnet test --no-build`. U suprotnom se izvršavaju stari DLL-ovi (M2-08).

## 3. Frontend

```bash
cd frontend
npm ci          # tačne verzije iz package-lock.json
npm test        # očekivano: 36 fajlova, 428 prošlo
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

**Ograničenje live demo-a:** frontend više ne šalje `X-Test-User`. Odgovor 200 zahteva pravu prijavu i sesiju za nalog koji čitači prepoznaju. Demo ID-jevi iz `DemoIds.cs` nisu provizionisani IDN nalozi, a čitači članstva i statusa van Development-a odbijaju sve. **Pouzdana demonstracija bezbednosnih pravila su zato imenovani automatizovani testovi ispod**, koji idu kroz pravi HTTP pipeline.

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
| N13 | Otkaz zavisnosti: tehnička greška čitača daje 500 sa fiksnom porukom, greška audita zadržava 404, defekt i otkazivanje pozivaoca se propagiraju | `FullyQualifiedName~MaterialVisibilityDependencyFailureTests` |

Frontend scenariji (sesija, CSRF, brisanje podataka posle 401 i odjave, kasni odgovori, dvostruko slanje) nalaze se u `frontend/src/components/acc06/Acc06.test.tsx` i `frontend/src/pages/CoursesPage.test.tsx`; pokreću se sa `npm test`.
