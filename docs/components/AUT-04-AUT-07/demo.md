# AUT-04 i AUT-07 — uputstvo za demonstraciju

Demo pokazuje ceo tok nad PostgreSQL-om, kroz pravu prijavu: student vidi objavljenu laboratoriju bez odgovora i ne vidi nacrt, a nastavnik vidi pregled nacrta i unosi ključ koji se nikad ne vraća klijentu. Negativni scenariji se pokazuju automatskim testovima. Trajanje: oko 10 minuta.

## Priprema (jednom, pre demonstracije)

Potrebni su Docker Desktop, .NET 10 SDK, Node.js 22.12 ili noviji (README, „Requirements“) i authenticator aplikacija na telefonu.

1. **`.env`:** kopirati `.env.example` u `.env` i zameniti svaki `CHANGE_ME_FOR_LOCAL_DEVELOPMENT` svojom vrednošću (README, korak 4). Red koji uključuje PostgreSQL za ovaj modul već je u `.env.example`; ako je `.env` napravljen ranije, dodati ga ručno:

   ```
   ConnectionStrings__LabVisibility=Host=127.0.0.1;Port=5432;Database=${POSTGRES_DB};Username=${POSTGRES_USER};Password=${POSTGRES_PASSWORD}
   ```

2. **Baza:** `docker compose up -d db`, pa sačekati da `docker compose ps` pokaže `healthy`.
3. **Audit:** prvo pokretanje API-ja primenjuje migracije; zatim jednom napraviti audit ulogu (README, „LAB module – running and demo“, koraci 2–4):

   ```
   powershell -ExecutionPolicy Bypass -File scripts/audit/bootstrap-runtime.ps1
   ```

   Bez ovoga uspešna prijava vraća `503 login_unavailable`, što login stranica prikazuje kao pogrešnu lozinku.
4. **Demo podaci:** zaustaviti API i resetovati laboratorije:

   ```
   powershell -ExecutionPolicy Bypass -File scripts/labvisibility-reset.ps1
   ```

   Očekivano: `LabVisibility reset PASS: 2 labs (4444... published, 5555... draft), 3 tasks, 3 key rows`.
5. **Pokretanje:** API (`cd backend/Platform.Api`, `dotnet run --urls http://localhost:5080`) i frontend (`cd frontend`, `npm run dev`). Preporučeno je otvarati <http://localhost:5173>; ako prijava ne pamti sesiju na drugoj adresi (npr. `127.0.0.1`), preći na `localhost`.
6. **MFA za nastavnika:** pri prvoj prijavi kao `teacher@example.com` uključiti authenticator (README, korak 6; ako ekran za uključivanje nije ponuđen, postupak kroz konzolu je u [preview.md](preview.md#demo-sa-pravim-nalogom-teacherexamplecom)). Posle `docker compose down -v` MFA se uključuje ponovo.

Lozinka oba demo naloga je `Seed__DevelopmentPassword` iz `.env`.

| Nalog | Uloga na demo kursu `aaaa…` |
|---|---|
| `teacher@example.com` (`4444…`) | nastavnik, traži MFA |
| `student@example.com` (`2222…`) | student |

| Laboratorija | Stanje | Zadaci |
|---|---|---|
| `44444444-4444-4444-4444-444444444444` | objavljena | `t1`, `t2` |
| `55555555-5555-5555-5555-555555555555` | nacrt | `t1` |

## Normalan scenario (uživo)

Na početnoj stranici, sekcija **„Studentski prikaz i pregled laboratorije“**: izabrati prikaz, upisati ID laboratorije i kliknuti **Prikaži laboratoriju**. Uz svaki korak je navedeno ko ga objašnjava.

| # | Nalog i radnja | Šta se vidi | Ko objašnjava |
|---|---|---|---|
| 1 | `student@example.com` → **Studentski prikaz** → `4444…` | naslov, cilj i zadaci sa ponuđenim odgovorima; u DevTools → Network odgovor `student-view` nema `expectedAnswer` | Stojanović (API), Gajić (projekcija) |
| 2 | isti student → **Studentski prikaz** → `5555…` | „Laboratorija nije dostupna“ (`404`), isto kao za nepostojeći ID | Stojanović |
| 3 | isti student → **Pregled pre objave** → `5555…` | „Laboratorija nije dostupna“; pregled je samo za nastavnika | Cvetojević |
| 4 | `teacher@example.com` (lozinka + kod) → **Pregled pre objave** → `5555…` | stanje „nacrt“, isti prikaz kao kod studenta posle objave, bez odgovora; ispod je forma **Evaluator ključ** | Cvetojević, Ferjuc |
| 5 | u formi uneti odgovor za `t1` (npr. `SHA-256`) → **Sačuvaj ključ** | poruka o uspehu (`204` bez tela), polja se prazne; ključ se nigde ne prikazuje nazad | Gajić (upis), Ferjuc (forma) |
| 6 | dokaz u bazi (komande ispod) | ključ je u `lab_evaluator_key`, a u auditu je zapis `lab.visibility.accessed` sa radnjom `lab.key.write`, bez odgovora | Antonić (baza), Kovačević (audit) |
| 7 | `teacher@example.com` → **Pregled pre objave** → `4444…` | stanje „objavljena“, forme za ključ nema; upis ključa za objavljenu laboratoriju vraća `409` (test u negativnom scenariju) | Kovačević |

Dokaz u bazi (korak 6), u novom terminalu iz korena repozitorijuma:

```
docker compose exec db psql -U securitylab_bootstrap -d securitylab -c "select lab_id, task_id from lab_visibility.lab_evaluator_key where lab_id = '55555555-5555-5555-5555-555555555555';"
docker compose exec db psql -U securitylab_bootstrap -d securitylab -c "select occurred_at, actor_kind, outcome, resource_id, details from audit.audit_events where event_type = 'lab.visibility.accessed' order by occurred_at desc limit 5;"
```

Ako su `POSTGRES_USER` ili `POSTGRES_DB` u `.env` drugačiji, zameniti ih u komandama. Prvi upit namerno ne bira kolonu sa odgovorom: pokazuje da red postoji, a odgovor se na demonstraciji ne ispisuje. Kolona `details` u auditu sadrži samo radnju, ID laboratorije i kod ishoda.

**Objava (nacrt → objavljena) se ne radi kroz ekran.** Stanje objave dolazi od vlasnika objave (REV i LAB), čiji izvor još ne postoji, pa modul koristi stub (#418, [Granice integracije](../AUT-04-AUT-07.md#granice-integracije)). Objava se pokazuje testovima u negativnom scenariju.

## Negativni scenario (automatski testovi)

Iz korena repozitorijuma:

```
dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~Platform.Tests.LabVisibility"
powershell -ExecutionPolicy Bypass -File scripts/test-labvisibility-postgres.ps1
```

Očekivano: svi testovi prolaze (349 sa PostgreSQL-om). Za objašnjenje izdvojiti po jedan test po delu:

| Pretnja | Test | Ko objašnjava |
|---|---|---|
| Odgovor curi studentu | `StudentLabViewTests.EnrolledStudent_GetsOnlyPublicFields`, `LabVisibilityPostgresHttpTests.StudentView_OverPostgres_ReturnsLabWithoutAnswer` | Stojanović, Gajić |
| Student ili tuđi nastavnik vidi nacrt | `LabPreviewHttpTests.NotCourseTeacher_Gets404` | Cvetojević |
| Ključ se menja posle objave | `EvaluatorKeyWriteHttpTests` (`409`), `LabVisibilityPostgresConcurrencyTests.KeyWrite_WaitsForPublication_ThenRefusesAndKeepsKeyThatPublicationSaw` (T27) | Gajić, Antonić |
| Objava bez potpunog ključa | `ApplyLabPublicationTests`, `LabPublicationFlowHttpTests` | Cvetojević |
| Evaluator dobija više od ključa / lažni evaluator | `EvaluatorLeastPrivilegeTests`, `EvaluatorIdentitySpoofingTests` | Kovačević |
| Odgovor u auditu ili logu | `LabVisibilityDurableAuditTests.RecordAsync_WriterThrows_IsFailureWithoutExceptionText` | Kovačević |
| Forma vraća ili ponavlja ključ | `src/labs` Vitest testovi (`cd frontend`, `npx vitest run src/labs`) | Ferjuc |

## Ako nešto zapne

| Simptom | Uzrok i rešenje |
|---|---|
| Prijava kaže „pogrešna lozinka“, a lozinka je tačna | audit uloga nije napravljena (`503 login_unavailable`); korak 3 pripreme |
| Nastavnik ostaje na ekranu za kod | `MfaPending` sesija traje 5 minuta; ponoviti prijavu |
| Kolačić se ne pamti | adresa u browseru nije ista kao pri prijavi; otvoriti <http://localhost:5173> i prijaviti se ponovo |
| Uneti ključ se ne vidi u bazi | nedostaje red `ConnectionStrings__LabVisibility` u `.env`, pa modul radi u memoriji; korak 1, pa restart API-ja |
| Laboratorija `5555…` je već dobila ključ iz ranije probe | `scripts/labvisibility-reset.ps1` vraća početno stanje |
