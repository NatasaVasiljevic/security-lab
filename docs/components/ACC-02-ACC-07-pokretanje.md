# ACC-02 i ACC-07: uputstvo za pokretanje (Tim 10)

ACC-02 je upis studenta na kurs, a ACC-07 privremena delegirana dozvola. Ovo uputstvo vodi od praznog
računara do demonstracije. Radi korake redom; posle svakog piše šta treba da vidiš.

**Treba ti:** Windows, .NET 10 SDK, Docker Desktop i Git. Sve komande se kucaju u PowerShell-u, u korenu
repozitorijuma (folder u kome je `README.md`), u **istom** prozoru od početka do kraja.

## Korak 1: upali Docker Desktop

Pokreni Docker Desktop i sačekaj da piše da radi („Engine running").

## Korak 2: napravi `.env`

```
copy .env.example .env
notepad .env
```

U Notepad-u promeni dve vrednosti, pa sačuvaj (Ctrl+S) i zatvori:

- `POSTGRES_PASSWORD=` — umesto `CHANGE_ME_FOR_LOCAL_DEVELOPMENT` upiši lozinku za bazu, na primer `Baza123!`;
- `Seed__DevelopmentPassword=` — umesto `CHANGE_ME_FOR_LOCAL_DEVELOPMENT` upiši lozinku probnih naloga, na primer `Nalog123!`.

Ostalo ne diraj. Ako `.env` već postoji, samo proveri te dve vrednosti i da postoji red
`ConnectionStrings__Membership=...` (ako ga nema, prepiši ga iz `.env.example`).

## Korak 3: pokreni bazu

```
docker compose up -d db
docker compose ps
```

**Treba da vidiš:** kod `db` piše `healthy`. Ako piše `starting`, sačekaj desetak sekundi i ponovi `docker compose ps`.

## Korak 4: napravi tabele za kurseve (Tim 21)

U prvoj komandi umesto `LOZINKA` upiši `POSTGRES_PASSWORD` iz `.env`:

```
$env:ConnectionStrings__Team21 = "Host=127.0.0.1;Port=5432;Database=securitylab;Username=securitylab_bootstrap;Password=LOZINKA"
dotnet tool restore
dotnet ef database update --context CoursesDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
dotnet ef database update --context GroupsDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
```

Prvi put traje nekoliko minuta. **Treba da vidiš:** na kraju obe `dotnet ef` komande piše `Done.`

## Korak 5: pokreni API jednom

```
cd backend\Platform.Api
dotnet run --urls http://localhost:5080
```

**Treba da vidiš:** `Now listening on: http://localhost:5080`. Tada pritisni **Ctrl+C** da ga ugasiš i vrati se u koren:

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

## Ograničenja

- Delegirati se može samo `audit.events.read` (čitanje audita kursa), jer druge rute još ne prihvataju delegaciju.
- U Development-u Access ne čita naše delegacije, pa demo pokazuje stanje delegacije (`Active`, `Expired`), a
  sam pristup saradnika proverava test iznad.
- Pristup prestaje tačno u roku. Zapis o isteku u auditu stiže najkasnije 5 minuta kasnije.

## Kad nešto ne radi

| Problem | Rešenje |
| --- | --- |
| `docker` nije pronađen ili baza neće da se pokrene | Docker Desktop nije upaljen (korak 1). |
| Seed kaže da fali nalog, šema ili tabela | Uradi korak koji navede (4 ili 5), pa pokreni seed ponovo. |
| Prijava vraća `503 login_unavailable` | Uradi korak 6. |
| Port 5080 ili 5092 je zauzet | Ugasi API koji već radi, ili demo pokreni sa `-Port 5093`. |
| Demo traži MFA kod | MFA nastavnika je ranije upisan van demo-a: unesi kod iz aplikacije za kodove. |
| PowerShell ne dozvoljava skripte | Pokreći ih tačno kao gore, sa `powershell -ExecutionPolicy Bypass -File ...`. |
