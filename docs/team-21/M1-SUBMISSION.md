# Team 21 · M1 predaja i operativna provera

Referentni programski kandidat je `ed8a6c5cd9e649f061f3c11c31a0fa7627cfbb99` na `feature/team21-final-candidate-acc02`. Sadrži ACC-02 popravku `f90204c0343f022f6417397f28b2e797ae1794aa`, Identity #426 i Audit korelaciju #427. Rezultati sa `66d36b6a` i sa naslednika vode se odvojeno.

## Pokretanje iz čistog repozitorijuma

Koristi PostgreSQL 17, stabilni .NET 10 SDK i EF alat iz repozitorijumskog manifesta. Za frontend koristi Node 22 i postojeći lockfile. Iz korena repozitorijuma izvrši `dotnet tool restore`, `dotnet build backend/SecurityLab.slnx -c Release`, pa `npm ci` i `npm run build` u `frontend`. Posluži `frontend/dist` preko HTTPS sa SPA fallback-om i prosledi `/api` istog porekla ka API-ju. Za repo infrastrukturu i razvojne naloge vidi [DEVELOPMENT](../DEVELOPMENT.md).

### Baza i migracije

Kreiraj novu namensku bazu. Zajednička transakcija zahteva istu fizičku PostgreSQL bazu za Courses, Groups, Membership i Audit. Identity upisuje sopstveni Audit u svojoj transakciji, pa na ovom rasporedu i Identity cilja istu bazu. Koristi posebne šeme i migracione istorije za module. Deployment login poseduje migrirane objekte. Runtime login-i Identity, Membership, Team21 i Audit ne poseduju bazu ili šemu i nemaju pravo da kreiraju uloge, baze ili objekte.

Tokom postavljanja zadaj `ConnectionStrings__Identity`, `ConnectionStrings__Membership`, `ConnectionStrings__Team21` i `ConnectionStrings__Audit` za istu bazu sa deployment kredencijalima. Za Audit EF koristi i `AUDIT_MIGRATION_CONNECTION_STRING`. U Development-u za vreme pripreme isključi Identity i Membership startup migracije i seed, kao i obe Team21 seed zastavice.

```powershell
$api = 'backend/Platform.Api/Platform.Api.csproj'
$identity = 'backend/Platform.Identity/Platform.Identity.csproj'
$team21 = 'backend/Team21.Acc.Infrastructure/Team21.Acc.Infrastructure.csproj'
$membership = 'backend/Platform.Membership/Platform.Membership.csproj'
$audit = 'backend/Platform.Audit/Platform.Audit.csproj'
dotnet tool run dotnet-ef database update --configuration Release --no-build --project $identity --startup-project $identity --context PlatformIdentityDbContext
dotnet tool run dotnet-ef database update --configuration Release --no-build --project $identity --startup-project $api --context AccountDbContext
dotnet tool run dotnet-ef database update --configuration Release --no-build --project $team21 --startup-project $team21 --context CoursesDbContext
dotnet tool run dotnet-ef database update --configuration Release --no-build --project $team21 --startup-project $team21 --context GroupsDbContext
dotnet tool run dotnet-ef database update --configuration Release --no-build --project $membership --startup-project $api --context MembershipDbContext
dotnet tool run dotnet-ef database update --configuration Release --no-build --project $audit --startup-project $audit --context AuditDbContext
```

Nastavi posle izlaznog koda 0 iz svakog koraka. U istom deployment okruženju proveri `dotnet tool run dotnet-ef migrations list --configuration Release --no-build --json` sa odgovarajućim parametrima iz svakog reda. Svaki registrovani migration mora biti označen sa `applied: true`. Administrator zatim pokreće [M1-08 bootstrap](../../scripts/team21/bootstrap-course-enrollment-lock.sql) uz `psql -X -v ON_ERROR_STOP=1 -f scripts/team21/bootstrap-course-enrollment-lock.sql`, `TEAM21_COURSE_LOCK_OWNER` za dedicated NOLOGIN vlasnika i `MEMBERSHIP_RUNTIME_ROLE` za konkretni runtime login. Ova uloga dobija EXECUTE nad zaključavanjem, bez direktnog UPDATE nad Courses. Ukloni migracionu Audit konekciju pre starta hosta.

Runtime dobija `CONNECT` i samo potreban schema `USAGE`, uz sledeći opseg za verifikovani scenario. Identitet ima `SELECT/INSERT/UPDATE` nad `identity.accounts`, `identity.sessions`, `identity.mfa_credentials`; Membership `SELECT/INSERT` nad `membership."CourseMembers"`. Za Development readiness dodeli Identity i Membership ulogama čitanje sopstvene i relevantne Audit migracione istorije. Team21 dobija `SELECT/INSERT` nad `courses."Courses"`, `groups."Groups"`, `groups."GroupMembers"`, `groups."MaterialAudiences"` i `groups."GroupMaterialAccess"`. Arhiviranje koristi UPDATE samo kolona `Status`, `ArchivedAt`, `ArchivedBy`, `UpdatedAt` i `UpdatedBy` nad Courses. Brisanje članstva grupe koristi [precizan GroupMembers grant](README.md#acc-06-transactional-audit-prerequisites). Audit čitaoci i upisivači koriste istu bazu, a upisivači dobijaju `SELECT/INSERT` nad `audit.audit_events`. Bez Audit `UPDATE/DELETE/TRUNCATE`.

### Host i demo

Zameni sva četiri connection string-a njihovim runtime login-ima. Za Production postavi `ASPNETCORE_ENVIRONMENT=Production` i `DOTNET_ENVIRONMENT=Production`. `Identity__DataProtection__KeysPath` mora biti trajan i upisiv samo za identitet aplikacije. Ključeve enkriptuj RSA sertifikatom preko `Identity__DataProtection__CertificatePath` i `Identity__DataProtection__CertificatePassword`. Kestrel koristi `ASPNETCORE_URLS=https://localhost:<port>`, `Kestrel__Certificates__Default__Path` i `Kestrel__Certificates__Default__Password`. Klijenti moraju verovati izdavaocu sertifikata. Za MFA postavi `Identity__Mfa__RequiredForRoles__0=Administrator` i `Identity__Mfa__RequiredForRoles__1=Teacher`. Tajne podesi lokalno ili kroz platformu za tajne.

Pokreni `dotnet bin/Release/net10.0/Platform.Api.dll` iz `backend/Platform.Api`. Proveri `GET /api/health` preko HTTPS. Za restart koristi istu bazu, sertifikate i key ring. Development se demonstrira u posebnoj praznoj bazi sa migracijama primenjenim unapred. Postavi `Identity__Development__MigrateOnStartup=false` i `Membership__Development__MigrateOnStartup=false`, obe `SeedOnStartup=true`, kao i `Team21__DemoSeed__Enabled=true`, `Team21__SeedTeacherDemo=true` i lokalni `Seed__DevelopmentPassword`. Postavi `Identity__AdminAccountIds__0` na stvarni aktivni demo admin ID. Na praznoj bazi je `11111111-1111-1111-1111-111111111111`. Prati [ACC-01 demo](README.md#acc-01-teacher-demonstration-m1-07) za pravu prijavu, MFA, CSRF, stvarne naloge i upis. Za jednokratni Windows demo postoji prenosivi runbook; ne sme sadržati ključeve ili kredencijale.

## Ugovori i granice

- ACC-01 kreira administrator, čita aktivni član, a arhivira aktivni Teacher tog kursa. `CreatedBy` nema autorizaciono dejstvo. Nepostojeći i nedostupan kurs imaju isti 404 na servisnoj granici.
- ACC-02 koristi istu server-validiranu sesiju za centralni Access i handler. PostgreSQL `FOR SHARE` u Membership transakciji sprečava upis nakon arhiviranja. Aktivni kurs 201, arhivirani 409; prethodno članstvo ostaje. Uspešna izmena i njen obavezni Audit ostaju u istoj transakciji.
- ACC-06 koristi tačan kurs, grupu i članstvo. Brisanje članstva je logičko, uz Audit iste transakcije. Zahtevi iz stvarnih sesija zadržavaju CSRF i Access autorizaciju.
- BL-M1-04 Lookup ostaje odvojen. Legacy nullable čitanje može izjednačiti nedostupan izvor i odsustvo; pristup ostaje odbijen. Centralni Audit odbijanja vidljivosti materijala ostaje odložen, bez slanja tehničkih ishoda kao potvrđenih odbijanja. Tačan D7 obim i formalno prihvatanje odlaganja kod vlasnika su UNVERIFIED. ACC-03 ostaje eksterni preduslov za regularnu dodelu nastavnika; Development seed nije produkcioni proces. M2 prati frontend focus test, obradu izuzetaka i odvojenu browser proveru.

## Dokazi i atribucija

- Dodatna izolovana Production provera istog SHA sa preciznim grantom završila je kodom 0. Provereni su statusi `applied: true` i nula migracija na čekanju za PlatformIdentity 7, Account 1, Courses 2, Groups 1, Membership 1 i Audit 3. Efektivni GroupMembers UPDATE je ograničen na pet dokumentovanih kolona, bez table-wide UPDATE, DELETE ili TRUNCATE. Runtime uloge nemaju DDL, Audit mutacije ni direktan Membership UPDATE nad Courses. Startup bez fixture podataka ne aktivira Development seed.
- HTTPS demonstracija potvrđuje MFA, CSRF i izolaciju kurseva, upis 201, dodavanje člana grupe 201, uklanjanje 204, arhivu 204 i upis posle arhive 409. Sveža konekcija potvrđuje logički uklonjeno grupno članstvo sa akterom i vremenom, očuvano članstvo kursa i po jedan odgovarajući Audit upis, bez duplikata. Restart koristi isti enkriptovani Data Protection key ring, potvrđen hešom, stvarnom MFA prijavom i čitanjem arhiviranog kursa. Probe i uklanjanje kontejnera završili su kodom 0. To je izolovana Production-mode provera, dok stvarne deployment uloge ostaju za operativnu potvrdu.
- Na referentnom SHA, pre korekcije dokumentovanog granta: Release rešenja 0 grešaka i 19 upozorenja, frontend build, pogođeni LAB frontend 17/17, Membership HTTP 12/12, Identity 56/56, Audit korelacija 18/18 i Team21 host 41/41. Ovo je fokusirana verifikacija naslednika.
- Istorijski na `66d36b6a`: PostgreSQL All 104/104 i frontend 658/658. Prvobitna cela backend kampanja 4612 prošlo, 23 palo, 230 preskočeno; istih 23 Identity slučaja je prošlo uz uklonjene oba globalna `Testing` override-a. Puni prvobitni rezultat nije zelen. Prijavljeni nezavisni M2 rezultat na toj osnovi uključuje 1119/1119 Identity.
- Git atribucija M1 (`Donvlepa`): `35acf53a` konkurentnost, `8432b847` transakcioni ACC-01 Audit, `6acd4f5c` CourseService Result, `bae9cbde` autoritativni Development Membership, `74532cfd` CI, `350c9826` razdvojene startup migracije/seed i `f90204c0` ACC-02 sesija.
- Git atribucija M2 (Predrag Radanovic): `1357fef7` atomske mutacije grupa, `24cd47cd` potvrđena servisna odbijanja i `a0fbecd2` M2 dokumentacija. Istorija #367 i #369 čuva originalne frontend doprinose. Merge autorstvo ne zamenjuje autorstvo pojedinačnih izmena. Evidencija potvrđuje commitove u ovoj istoriji. Lični Tapiz dokazi i AI izjava, uključujući lično razumevanje i stvarni obim upotrebe po §10.1, dopunjavaju se lično.

## Predaja i Ubuntu CI

Na referentnom SHA GitHub nema Actions izvršavanja ili check zapise. Finalni PR na `main` pokreće postojeći `pull_request` workflow za backend i frontend na Ubuntu. Sam push na feature granu nema taj okidač. Potvrdi Release, obavezne PostgreSQL i live provere, TRX, tačan inventar Team21 All i Node 22 frontend na obrađenom PR merge-ref-u. Pregledaj diff prema aktuelnom main-u, naročito naknadne #361 i #428. GitHub pravila zaštite statusa zahtevaju pristup vlasnika.

Za finalni PR obezbedi stvarni link Tapiz Boards zadatka, najmanje jednog recenzenta iz drugog tima i potvrdu CI pre spajanja. Priloži startup i seed postupak i završi predaju pre zaključavanja repozitorijuma 12 h pre odbrane. [Pravila OIB, §2.4, §5.1, §5.2 i §10.1](https://github.com/owlCoder/ftn-nastavni-materijali/blob/main/Osnove%20informacione%20bezbednosti%20%28OIB%29/Op%C5%A1ti%20Materijali/OIB_Pravila_Polaganja.pdf).
