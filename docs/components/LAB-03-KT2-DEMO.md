# KT2 — demonstracija LAB-03 (vezivanje laboratorije za kurs)

Uputstvo uskladjeno 04.12.2026. sa main-om `502f96b2`.
Obim: LAB-03 provere pri kreiranju, otvaranju i preimenovanju laboratorije i audit odbijanja.
Opis komponente, dijagrami i ogranicenja: [LAB-03.md](LAB-03.md).

Ceo tok automatski prolazi skript:

```powershell
./scripts/lab03-demo.ps1                 # testovi + zivi tok (API mora da radi, vidi Priprema)
./scripts/lab03-demo.ps1 -SkipLive       # samo testovi
./scripts/lab03-demo.ps1 -SkipTests      # samo zivi tok
./scripts/lab03-demo.ps1 -BaseUrl http://localhost:5180
```

Za svaki korak ispisuje ocekivani i dobijeni status i `[OK]` ili `[FAIL]`, a na kraju zbir. Izlazni kod je 1 ako bilo sta padne.

## Priprema

- .NET SDK 10 i PowerShell (Windows PowerShell 5.1 ili PowerShell 7). Komande se pokrecu iz korena repozitorijuma.
- Za ovaj demo **nije potreban** PostgreSQL ni Docker: API u Development rezimu radi sa skladistima u memoriji.
- Build pre pokretanja API-ja (skript posle radi `dotnet test --no-build`). Pokrenut API zakljucava DLL-ove u `backend/Platform.Api/bin`, pa build dok API radi (npr. posle `git pull`) ne uspeva:

  ```powershell
  dotnet build backend/Laboratories.Tests
  ```

- Pokretanje API-ja (terminal 1):

  ```powershell
  $env:Laboratories__UseTestIdentity = "true"
  dotnet run --project backend/Platform.Api --launch-profile Platform.Api
  ```

  Od PR #468 razvojni identitet (`X-Test-User`) je podrazumevano iskljucen: LAB rute koriste pravu IDN sesiju, kao i prava aplikacija. Promenljiva `Laboratories__UseTestIdentity = "true"` ga ukljucuje, i to **samo u Development rezimu**. Bez nje svaki demo zahtev dobija `401`.

  API slusa na `http://localhost:5080`, u `Development` rezimu. Provera: `curl.exe -i http://localhost:5080/api/health` daje `200`.

- Identitet: razvojno zaglavlje `X-Test-User: <id>:<uloga>`. Radi **samo u Development rezimu i uz `Laboratories__UseTestIdentity = "true"`**; inace niko nije prepoznat (401). Nema lozinki ni tokena.
- Demo podaci (Development, `Program.cs`): kurs `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa`.

  | Korisnik | Uloga na kursu `aaaa…` |
  | --- | --- |
  | `11111111-1111-1111-1111-111111111111` | nastavnik (autor laboratorije u demo-u) |
  | `44444444-4444-4444-4444-444444444444` | nastavnik (nije autor) |
  | `22222222-2222-2222-2222-222222222222` | student |
  | `33333333-3333-3333-3333-333333333333` | nije clan kursa |

## Tok kroz API

U primerima je `$B = "http://localhost:5080/api/laboratories"`, a `<ID>` je ID iz koraka 1.

| # | Korak | Ko (`X-Test-User`) | Ocekivano |
| --- | --- | --- | --- |
| 1 | kreira laboratoriju na kursu `aaaa…` | `1111…:Teacher` | `201`, telo sa `id` i `courseId` |
| 2 | otvara svoju laboratoriju (nacrt) | `1111…:Teacher` | `200` |
| 3 | preimenuje svoju laboratoriju | `1111…:Teacher` | `200`, isti `id` |
| 4 | student kursa otvara nacrt | `2222…:Student` | `404`, isto telo kao za nepostojecu |
| 5 | korisnik van kursa otvara laboratoriju; pa nepostojeci ID | `3333…:Student` | `404` u oba slucaja, **isto telo** |
| 6 | otvaranje bez identiteta | (bez zaglavlja) | `401` |
| 7 | nastavnik kursa koji nije autor preimenuje | `4444…:Teacher` | `404` |
| 8 | nastavnik pravi laboratoriju na kursu na kome nije nastavnik | `1111…:Teacher`, kurs `bbbb…` | `403` |
| 9 | student kursa otvara **objavljenu** laboratoriju | HTTP test (vidi ispod) | `200` |

```powershell
$B = "http://localhost:5080/api/laboratories"

# 1) nastavnik kreira -> 201 (zapamtiti "id" iz tela)
Set-Content -Encoding ascii -Path lab03-create.json -Value '{"title":"LAB-03 demo","courseId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"}'
curl.exe -i -X POST "$B/" -H "Content-Type: application/json" `
  -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher" `
  --data-binary "@lab03-create.json"

# 2) nastavnik otvara -> 200
curl.exe -i "$B/<ID>" -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher"

# 3) nastavnik preimenuje -> 200
Set-Content -Encoding ascii -Path lab03-rename.json -Value '{"title":"LAB-03 demo (izmenjeno)"}'
curl.exe -i -X PATCH "$B/<ID>/title" -H "Content-Type: application/json" `
  -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher" `
  --data-binary "@lab03-rename.json"

# 4) student kursa i nacrt -> 404
curl.exe -i "$B/<ID>" -H "X-Test-User: 22222222-2222-2222-2222-222222222222:Student"

# 5) korisnik van kursa -> 404; nepostojeci ID -> 404 sa istim telom
curl.exe -i "$B/<ID>" -H "X-Test-User: 33333333-3333-3333-3333-333333333333:Student"
curl.exe -i "$B/00000000-0000-0000-0000-000000000001" -H "X-Test-User: 33333333-3333-3333-3333-333333333333:Student"

# 6) bez identiteta -> 401
curl.exe -i "$B/<ID>"

# 7) nastavnik kursa koji nije autor preimenuje -> 404
Set-Content -Encoding ascii -Path lab03-rename-other.json -Value '{"title":"Tudja izmena"}'
curl.exe -i -X PATCH "$B/<ID>/title" -H "Content-Type: application/json" `
  -H "X-Test-User: 44444444-4444-4444-4444-444444444444:Teacher" `
  --data-binary "@lab03-rename-other.json"

# 8) nastavnik na tudjem kursu -> 403
Set-Content -Encoding ascii -Path lab03-create-other.json -Value '{"title":"Tudji kurs","courseId":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"}'
curl.exe -i -X POST "$B/" -H "Content-Type: application/json" `
  -H "X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher" `
  --data-binary "@lab03-create-other.json"

# na kraju demoa: obrisati privremene JSON fajlove
Remove-Item lab03-*.json
```

JSON telo se salje iz fajla (`--data-binary "@fajl"`), a ne kao argument komande, jer Windows PowerShell 5.1 i PowerShell 7.3+ razlicito prosledjuju navodnike nativnim programima (`$PSNativeCommandArgumentPassing`): isti `'{\"title\":...}'` u jednom radi, a u drugom curl dobije neispravan JSON. Iz fajla curl salje tacno ono sto je u fajlu, u obe verzije. `-Encoding ascii` je tu da fajl nema BOM (Windows PowerShell 5.1 sa `utf8` dodaje BOM).

Odbijanje u koracima 4, 5 i 7 namerno ima isti `404` i isto telo (`{"code":"NOT_FOUND","message":"Laboratory was not found."}`) kao nepostojeca laboratorija, da odgovor ne otkrije da ID postoji. Razlog odbijanja (`StudentDraft`, `NotCourseMember`, `NotOwner`, `NotCourseTeacher`) vidi samo server.

### Zasto se korak 9 (objavljena laboratorija, 200) pokazuje testom

Student kursa otvara laboratoriju samo ako je **objavljena**: javni sadrzaj LabVisibility modula (`ILabPublicContentReader`) ima `State = Published`, isti ID i isti kurs kao laboratorija. Na `main`-u **ne postoji API kojim se laboratorija objavljuje za studenta**: objava preko REV ne azurira LabVisibility (poznato ogranicenje, vidi `LAB-03.md`). AUT-07 ima `ApplyLabPublication`, koji primenjuje stanje objave na LabVisibility, ali iako je registrovan, van testova ga niko ne poziva (izvor objave je za sada stub), pa ni on ne objavljuje laboratoriju u ovom demo-u. U Development rezimu javni sadrzaj ima objavljenu demo laboratoriju `4444…`, ali ona nije u skladistu laboratorija, pa student za nju dobija `404`; nova laboratorija iz koraka 1 je nacrt. Zato se slucaj "objavljena, 200" dokazuje HTTP testom nad pravim `Program` pipeline-om (isti filteri, isti servis), koji pre zahteva upise objavljen sadrzaj:

```powershell
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~GetLabById_WhenCourseStudentOpensPublishedLab_Returns200"
```

Skript ovaj test pokrece i ispisuje kao korak 9.

## Gde se vidi audit i serverski log

- **Serverski log (konzola API-ja):** za svako LAB-03 odbijanje jedna linija sa radnjom, ID-em laboratorije, kursom, korisnikom i razlogom, npr.

  ```text
  Laboratory open denied: action=laboratory.read laboratoryId=<ID> courseId=aaaaaaaa-... by=22222222-... reason=StudentDraft
  Laboratory rename denied: action=laboratory.rename laboratoryId=<ID> courseId=aaaaaaaa-... by=44444444-... reason=NotOwner
  Laboratory create denied: action=laboratory.create courseId=bbbbbbbb-... by=11111111-... reason=NotCourseTeacher
  ```

- **Centralni audit (AUD-01):** isto odbijanje se upisuje kao `access.denied` sa `action`, `denialReason = policy_denied`, `policyId = lab03.<kod>` (npr. `lab03.student_draft`, `lab03.not_course_member`, `lab03.not_owner`, `lab03.not_course_teacher`) i kursom. Bez Audit baze upis ne uspeva i u logu se vidi tehnicki alarm, a odgovor korisniku ostaje isti:

  ```text
  Laboratory access audit not recorded: action=laboratory.read status=Unavailable rejection=None
  ```

  Sa podignutom Audit bazom (README, korak 4, i `docs/DEVELOPMENT.md`, "Local Audit database") zapis je u `audit` semi. Akter je `Anonymous` kada se koristi `X-Test-User` (nema IDN sesije), a vreme upisuje Audit.
- **Povezivanje:** svaki odgovor ima zaglavlje `X-Correlation-ID`. Isti ID je u audit zapisu i u log scope-u tog zahteva, pa se audit zapis (bez ID-a laboratorije) povezuje sa linijom u logu (sa ID-em laboratorije).
- Bez baze, upis u audit se dokazuje testovima `Audit_*` (beleze dogadjaj kroz zamenjen `IAuditWriter`) i `AuditLabAccessAuditTests` (draft prolazi pravi Audit katalog).

## Testovi po delovima

```powershell
# Politike: svaki kod razloga ima svoj test
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~LabCoursePolicyTests"
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~LabOpenPolicyTests"
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~LabRenamePolicyTests"

# Audit odbijanja (draft, alarm, pravi Audit katalog) i audit kroz servis i HTTP
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~AuditLabAccessAuditTests|FullyQualifiedName~LaboratoryServiceTests.Audit_|FullyQualifiedName~LaboratoriesHttpTests.Audit_"

# Servis: otvaranje i preimenovanje
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~LaboratoryServiceTests.Open_|FullyQualifiedName~LaboratoryServiceTests.Rename_"

# HTTP: kreiranje, otvaranje, preimenovanje kroz pravi pipeline
dotnet test backend/Laboratories.Tests --filter "FullyQualifiedName~LaboratoriesHttpTests.PostLabs_|FullyQualifiedName~LaboratoriesHttpTests.GetLabById_|FullyQualifiedName~LaboratoriesHttpTests.PatchLabTitle_"

# Sve iz modula
dotnet test backend/Laboratories.Tests
```

## Evidencija ove provere

04.12.2026, main `502f96b2`, iz korena repozitorijuma:

- `dotnet build backend/SecurityLab.slnx` bez gresaka; `dotnet test backend/Laboratories.Tests`: **531 proslo, 0 palo, 3 preskocena** (preskoceni su PostgreSQL testovi LAB-02 kataloga, baza nije podignuta).
- API pokrenut kao u Pripremi (`Laboratories__UseTestIdentity = "true"`, Development, bez PostgreSQL-a, port 5080).
- `./scripts/lab03-demo.ps1`: **17/17 OK** i u Windows PowerShell 5.1 i u PowerShell 7.7. Koraci 1–8 dali su `201, 200, 200, 404, 404/404 (isto telo), 401, 404, 403`.
- Serverski log je imao razloge `StudentDraft`, `NotCourseMember`, `NotOwner`, `NotCourseTeacher` i za svako odbijanje alarm `audit not recorded ... status=Unavailable` (Audit baza nije podignuta).
