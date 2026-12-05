# ACC-02 i ACC-07: uputstvo za pokretanje (Tim 10)

ACC-02 je upis studenta na kurs, a ACC-07 privremena delegirana dozvola. Ovo uputstvo vodi od praznog
računara do demonstracije. Radi korake redom; posle svakog piše šta treba da vidiš.

**Treba ti:** Windows (za macOS i Linux vidi poslednji red tabele na kraju), .NET 10 SDK, Docker Desktop i Git. Sve komande se kucaju u PowerShell-u, u korenu
repozitorijuma (folder u kome je `README.md`), u **istom** prozoru od početka do kraja.

## Korak 1: upali Docker Desktop

Pokreni Docker Desktop i sačekaj da piše da radi („Engine running").

## Korak 2: napravi `.env`

```
copy .env.example .env
notepad .env
```

U Notepad-u promeni dve vrednosti, pa sačuvaj (Ctrl+S) i zatvori:

- `POSTGRES_PASSWORD=` — umesto `CHANGE_ME_FOR_LOCAL_DEVELOPMENT` upiši lozinku za lokalnu bazu (smisli je sam);
- `Seed__DevelopmentPassword=` — umesto `CHANGE_ME_FOR_LOCAL_DEVELOPMENT` upiši lozinku probnih naloga (zapamti je, treba za prijavu).

Ostalo ne diraj. `.env` je samo na tvom računaru; Git ga ne šalje.

**Ako `.env` već postoji od ranije**, ne pravi novi (baza pamti staru lozinku), nego proveri da li mu nešto
fali. Ova komanda ispisuje samo imena stavki iz `.env.example` kojih nema u `.env`:

```
$have = Get-Content .env | Where-Object { $_ -match '^\s*([A-Za-z_0-9]+)=' } | ForEach-Object { $matches[1] }
Get-Content .env.example | Where-Object { $_ -match '^\s*([A-Za-z_0-9]+)=' } | ForEach-Object { $matches[1] } | Where-Object { $have -notcontains $_ }
```

Svaki ispisani red prepiši iz `.env.example` u `.env` (u Notepad-u). `KEYCLOAK_ADMIN_PASSWORD` i
`OIDC_TEST_USER_PASSWORD` ovde ne trebaju.

## Korak 3: pokreni bazu

```
docker compose up -d db
docker compose ps
```

**Treba da vidiš:** kod `db` piše `healthy`. Ako piše `starting`, sačekaj desetak sekundi i ponovi `docker compose ps`.

## Korak 4: napravi tabele za kurseve (Tim 21)

Prve dve komande same pročitaju bazu, korisnika i lozinku iz `.env`, pa ništa ne prepisuješ:

```
$e = @{}; Get-Content .env | Where-Object { $_ -match '^\s*([^#=]+)=(.*)$' } | ForEach-Object { $e[$matches[1].Trim()] = $matches[2].Trim() }
$env:ConnectionStrings__Team21 = "Host=127.0.0.1;Port=5432;Database=$($e['POSTGRES_DB']);Username=$($e['POSTGRES_USER']);Password=$($e['POSTGRES_PASSWORD'])"
dotnet tool restore
dotnet ef database update --context CoursesDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
dotnet ef database update --context GroupsDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
```

Prvi put traje nekoliko minuta. **Treba da vidiš:** na kraju obe `dotnet ef` komande piše `Done.` Crveni
tekst `Failed executing DbCommand ... __EFMigrationsHistory` na početku nije greška: tako izgleda prvo pokretanje.

## Korak 5: pokreni API jednom

```
cd backend\Platform.Api
dotnet run --urls http://localhost:5080
```

**Treba da vidiš:** `Now listening on: http://localhost:5080` (crveni `fail` za `__EFMigrationsHistory` pre
toga je, kao u koraku 4, normalan). Tada pritisni **Ctrl+C** da ga ugasiš i vrati se u koren:

```
cd ..\..
```

Ovo pokretanje napravi probne naloge i ostale tabele u bazi.

## Korak 6: podesi ulogu za prijavu

```
powershell -ExecutionPolicy Bypass -File scripts/audit/bootstrap-runtime.ps1
```

**Treba da vidiš:** `Audit runtime role configured...`

## Korak 7: seed

```
powershell -ExecutionPolicy Bypass -File scripts/team10/seed.ps1
```

**Treba da vidiš na kraju:** `Team 10 seed PASS`.

Seed ne pokreće backend. Izvršava `scripts/team10/seed.sql` direktno u bazi i upisuje:

- kurseve OIB-2026, WEB-2026 i arhivirani OIB-2025 (samo ako već ne postoje);
- `teacher@example.com` kao nastavnika na OIB-2026 i WEB-2026;
- `student@example.com` kao saradnika na WEB-2026.

Može da se pokrene više puta; upisuje samo ono što nedostaje. Ako neki prethodni korak nije urađen, seed
napiše koji i ne menja ništa. Nastavnik i saradnik se upisuju direktno u bazu jer ACC-03 (dodela nastavnika i
saradnika) nema vlasnika.

## Korak 8: demonstracija

```
powershell -ExecutionPolicy Bypass -File scripts/team10/demo.ps1
```

Traje dva do tri minuta; ne prekidaj je. Skripta pokrene API, prijavi se kao nastavnik (sa MFA kodom) i prođe
ceo tok. **Treba da vidiš na kraju:** `Team 10 demo PASS: 29/29`.

| Provere | Šta se proverava |
| --- | --- |
| A1–A8 (ACC-02) | upis studenta (201), dupli upis (409), blokiran nalog (422), zahtev bez podataka (400), tuđi kurs i student (403), bez CSRF tokena (403), bez prijave (401) |
| D1–D15 (ACC-07) | dodela (201), dupla dodela (409), pogrešna radnja ili rok i delegiranje sebi (400), primalac koji nije saradnik (422), saradnik ne može da delegira (403), pregled, opoziv (204), opoziv preko tuđeg kursa (404), ponovni opoziv (409) |
| E1–E4 (ACC-07) | kratka delegacija: pre roka `Active`, posle roka `Expired` |
| L1–L2 | upis, dodela i opoziv su zapisani u auditu |

## Prijava kroz aplikaciju (nije obavezno)

Probni nalozi su `teacher@example.com` i `student@example.com`, a lozinka je `Seed__DevelopmentPassword` iz
`.env`. Nastavnik mora da ima MFA: demo upisuje njegov MFA ključ u `TestResults/team10/teacher-mfa-secret.txt`,
pa taj ključ može ručno da se unese u aplikaciju za kodove (Google ili Microsoft Authenticator).

## Automatski testovi

```
dotnet test backend/Platform.Membership.Tests
```

Testovi sa bazom traže da Docker radi. `DelegatedAuditReadHttpTests` pokazuje da saradnik čita audit kursa
samo dok delegacija važi.

## Poznata ograničenja

- Delegirati se može samo `audit.events.read` (čitanje audita kursa), jer druge rute još ne prihvataju delegaciju.
- U Development-u Access ne čita naše delegacije, pa demo pokazuje stanje delegacije (`Active`, `Expired`), a
  sam pristup saradnika proverava test iznad.
- Pristup prestaje tačno u roku. Zapis o isteku u auditu stiže najkasnije 5 minuta kasnije.
- Seed ne menja postojeća članstva. Ako probni nalog u kursu već ima drugu aktivnu ulogu (na primer iz demo-a
  drugog tima), seed to javi; tada koristi svežu bazu (`docker compose down -v`, pa ponovo koraci 3–7).

## Kad nešto ne radi

| Problem | Rešenje |
| --- | --- |
| `docker` nije pronađen ili baza neće da se pokrene | Docker Desktop nije upaljen (korak 1). |
| `docker compose up` javlja da je port 5432 zauzet | Na računaru već radi drugi PostgreSQL. Zaustavi ga (Windows: Services, servis `postgresql`, Stop), pa ponovi korak 3. |
| `dotnet` nije pronađen ili build javlja grešku o verziji | Instaliraj .NET 10 SDK; `dotnet --version` treba da počinje sa `10`. |
| Komanda ne nalazi fajl ili projekat | Nisi u korenu repozitorijuma: idi u folder u kome je `README.md`. |
| `password authentication failed` (korak 4 ili 5) | Baza je napravljena sa drugom lozinkom. Vrati u `.env` lozinku iz prvog pokretanja, ili obriši bazu sa `docker compose down -v` (briše lokalne podatke) i kreni ponovo od koraka 3. |
| Seed kaže da fali nalog, šema ili tabela | Uradi korak koji navede (4 ili 5), pa pokreni seed ponovo. Ako i dalje fale nalozi, `.env` je verovatno star: uradi proveru iz koraka 2, pa ponovo korak 5. |
| Prijava vraća `503 login_unavailable` | Uradi korak 6. |
| Port 5080 ili 5092 je zauzet | Ugasi API koji već radi, ili demo pokreni sa `-Port 5093`. |
| Demo traži MFA kod | MFA nastavnika je ranije upisan van demo-a: unesi kod iz aplikacije za kodove. |
| Demo javlja da MFA kod nije prihvaćen | Sat na računaru nije tačan: uključi automatsko podešavanje vremena i pokreni demo ponovo. |
| Upis vraća `409 course_archived` | Neki drugi demo (npr. Tima 21) je arhivirao OIB-2026. Pokreni naš demo na svežoj bazi (`docker compose down -v` briše lokalne podatke; zatim ponovo koraci 3–8) ili pre njihovog. |
| PowerShell ne dozvoljava skripte | Pokreći ih tačno kao gore, sa `powershell -ExecutionPolicy Bypass -File ...`. |
| Radim na macOS-u ili Linux-u | Instaliraj PowerShell 7 i umesto `powershell -ExecutionPolicy Bypass -File` kucaj `pwsh -File`. Umesto `copy` koristi `cp`, a umesto `notepad` bilo koji editor; ostalo je isto. |
