# Komponenta projekta: LAB-07, lokalizacija laboratorija

**Tim:** 14

**Student:** Lana Gojković / PR46/2023

**Zahtevi iz specifikacije:** LAB-07 (lokalizacija i pristupačne varijante), backend deo za jezičke verzije.

**Kriterijum prihvatanja:** obe jezičke varijante pokazuju istu reviziju i isti evaluator.

**Zajednički dokument tima:** [LAB-01-LAB-07.md](LAB-01-LAB-07.md), odeljak „LAB-07 backend: lokalizacija (Lana)”. Ovde je detaljan opis backend dela.

## Odgovornosti i granice

- **Procesi i scenariji:**
  - Čitanje trenutno objavljene revizije laboratorije na izabranom jeziku (`sr` ili `en`). Srpski tekst je tekst same revizije iz njenog nepromenljivog snapshot-a, pa postoji čim je revizija objavljena, bez ručnog unosa. Ako engleski prevod ne postoji, vraća se srpski.
  - Dodavanje engleskog prevoda reviziji dok je ona nacrt, samo za nastavnika kursa koji je autor laboratorije. Objavljen tekst se menja samo novom revizijom koja prolazi REV pregled.
  - Svaki uspešno sačuvan prevod se upisuje u centralni audit (`laboratory.translation.added`), a odbijen pokušaj kao `access.denied`.
- **HTTP endpointi** (`Platform.Api/Modules/LabLocalization`):

| Ruta | Svrha | Uspeh |
| --- | --- | --- |
| `GET /api/laboratories/{labId}/content?lang=sr\|en` | tekst trenutno objavljene revizije na jeziku | 200, `{ revisionId, evaluatorVersion, language, title, description, instructions }` |
| `POST /api/laboratories/{labId}/revisions/{revisionId}/translations` | dodaje engleski prevod nacrtu, telo `{ language: "en", title, description, instructions }` | 201, bez `Location` zaglavlja; audit zapis |

`language` u odgovoru je jezik koji je stvarno vraćen (`"sr"` ili `"en"`, kao tekst). Ako prevod na traženom jeziku ne postoji, vraća se `"sr"`.

Srpski tekst se mapira iz definicije revizije (`PublicationDefinition`): `Title` → `title`, `Goal` → `description`, `Question` → `instructions`.

- **Ugovori sa drugim modulima:**

| Ugovor | Implementacija u `Platform.Api` | Izvor podataka |
| --- | --- | --- |
| `ILabRevisionReader` | `StoredLabRevisionReader` | REV modul (`LaboratoriesDbContext`): objavljena revizija sa najvećim brojem, njen evaluator i srpski tekst iz nepromenljivog snapshot-a; za dodavanje prevoda i stanje revizije (nacrt ili ne) |
| `ILocalizationAccess` | `AccessDecisionLocalizationAccess` | centralni `IAccessDecision` sa politikama `LabContentReadPolicy` i `LabTranslationPolicy` |
| `ILabLocalizationRepository` | `PostgresLabLocalizationRepository` | PostgreSQL, šema `lab_localization`, tabela `translations`, u istoj bazi kao REV revizije (`ConnectionStrings:Laboratories`). Bez te konfiguracije: memorija samo u Development/Testing okruženju, inače `UnavailableLabLocalizationRepository` (upis daje 503, prevod se nikad ne čuva tiho u memoriji) |
| `ILocalizationAudit` | `AuditLocalizationAudit` | centralni `IAuditWriter` (Audit modul, Tim 12): događaj `laboratory.translation.added`; kurs se čita iz REV revizije |
| Identitet pozivaoca | `LabCaller` | prava sesija iz Identity modula, i u Development okruženju |
| Uloga na kursu | `ICourseMembership` | zajednička implementacija iz `Platform.LabVisibility`; trenutno `InMemoryCourseMembership` |

- **Radnje u Access katalogu:**

| Radnja | Opseg | Resurs | Ko sme |
| --- | --- | --- | --- |
| `lab.localization.entry` | Authenticated | nema | svaki aktivan nalog sa sesijom (ulaz u grupu ruta) |
| `lab.localization.read` | Course | `laboratory` | onaj ko sme da otvori laboratoriju (LAB-03): student kursa ili nastavnik kursa koji je autor |
| `lab.localization.translate` | Course, privilegovana | `revision` | nastavnik kursa koji je autor laboratorije kojoj revizija pripada (isto pravilo kao PRG-04) |

- **Stanje implementacije:**
  - Implementirano i testirano: domen i slučajevi upotrebe (`LabLanguage`, `LabLocalization`, `GetLabContent`, `AddLabLocalization`), HTTP endpointi, adapter ka REV revizijama, adapter ka `IAccessDecision`, politike pristupa, registracija modula u `Program.cs`, Result obrazac umesto izuzetaka (#323).
  - KT2 dopuna (5.12.2026): trajno PostgreSQL skladište prevoda sa sopstvenom EF migracijom (`CreateLabTranslations`), audit zapis uspešno dodatog prevoda (`laboratory.translation.added`, novi tip u AUD katalogu) i demo podaci za pravi server (`scripts/lab07/seed.ps1`).
  - Frontend (Marija Krsmanović, PR #334) koristi obe rute: prikaz po jeziku ide na `/content` sa kolačićem sesije, bez `X-Test-User`, a prevod kroz `csrfFetch`. Lažni sadržaj se uključuje samo izričito (`VITE_LAB07_FAKE_CONTENT=true`). Opis je u `LAB-01-LAB-07.md`, odeljak „Frontend i pristupačnost”.
  - Nije deo LAB-07: pravo članstvo na kursu u Development-u (ACC-02, vidi „Otvorena pitanja”).

## Arhitektura komponente

Sve strelice su postojeće veze u kodu.

```mermaid
flowchart LR
  API["LabLocalizationEndpoints<br/>/api/laboratories/{labId}/..."] --> CALLER["LabCaller<br/>prava sesija"]
  API --> GET["GetLabContent"]
  API --> ADD["AddLabLocalization"]
  API --> ACC[["ILocalizationAccess"]]
  ADD --> ACC
  GET --> REV[["ILabRevisionReader"]]
  GET --> REPO[["ILabLocalizationRepository"]]
  ADD --> REV
  ADD --> REPO
  ADD --> DOM["LabLocalization"]
  ADD --> AUDP[["ILocalizationAudit"]]
  AUDP --> AUDA["AuditLocalizationAudit"]
  AUDA --> WRITER["IAuditWriter<br/>Platform.Audit"]
  WRITER --> AUDDB[("Audit baza")]
  ACC --> AD["AccessDecisionLocalizationAccess"]
  AD --> CENTRAL["IAccessDecision<br/>Platform.Access"]
  CENTRAL --> PR["LabContentReadPolicy"]
  CENTRAL --> PT["LabTranslationPolicy"]
  PR --> LABS[("Laboratorije i<br/>ICourseMembership")]
  PT --> LABS
  REV --> SR["StoredLabRevisionReader"]
  SR --> REVDB[("REV revizije<br/>PostgreSQL")]
  REPO --> PGR["PostgresLabLocalizationRepository"]
  PGR --> PG[("PostgreSQL<br/>lab_localization.translations")]
```

Odnos podataka: `LabRevision 1 — 0..1 LabLocalization (en)`. Evaluator i srpski tekst su na reviziji, a prevod sadrži samo engleski tekst.

Slojevi u `backend/Platform.LabLocalization`: `Domain` (pravila), `Application` (slučajevi upotrebe i interfejsi, uključujući port za audit), `Infrastructure` (skladište u memoriji za testove i `Infrastructure/Persistence`: `LabLocalizationDbContext`, migracija i `PostgresLabLocalizationRepository`). Domen i slučajevi upotrebe ne zavise od EF-a: red tabele (`LabTranslationRow`) postaje `LabLocalization` samo kroz validirajuću fabriku `Create`. Adapteri ka drugim modulima i HTTP sloj su u `backend/Platform.Api/Modules/LabLocalization`, da modul ne zavisi od REV, Access i Identity projekata.

**Obrada grešaka (Result obrazac, issue #323):** očekivane greške se vraćaju kao vrednost, ne bacaju se. `LabLocalization.Create`, `ILabLocalizationRepository.AddAsync`, `AddLabLocalization` i `GetLabContent` vraćaju `LocalizationResult<T>`: uspeh nosi vrednost, a neuspeh stabilan kod iz `LocalizationErrorCodes`. Endpoint proverava `IsSuccess` i kod mapira u HTTP status, pa su odgovori isti kao ranije. Izuzeci su zadržani samo za tehničke greške biblioteka: neispravan JSON tela ili snapshot-a (`JsonException`), chunked telo koje Kestrel prekine (`BadHttpRequestException`) i neočekivanu grešku koju `SafeErrors` loguje i pretvara u 500. Otkazivanje zahteva se ne hvata.

## Dijagram toka podataka

```mermaid
flowchart LR
  C["Klijent - nepouzdana zona"] -->|"sesijski kolačić, labId, jezik"| P0
  subgraph S["Server - granica poverenja"]
    P0(("0 Sesija")) -->|"aktivan nalog"| P1(("1 Pravo nad laboratorijom"))
    I[("Sesije i nalozi")] --> P0
    L[("Laboratorije i članstvo")] --> P1
    P1 -->|"dozvoljeno"| P2(("2 Provera jezika"))
    P2 -->|"podržan jezik"| P3(("3 Izbor objavljene revizije"))
    R[("REV revizije")] -->|"RevisionId, evaluator i srpski tekst"| P3
    P3 -->|"RevisionId i srpski tekst"| P4(("4 Izbor teksta"))
    D[("Engleski prevodi")] -->|"en prevod, ako postoji"| P4
  end
  P0 -->|"401"| C
  P1 -->|"404, isto kao nepostojeća"| C
  P2 -->|"400 INVALID_LANGUAGE"| C
  P3 -->|"404 nema objavljene revizije"| C
  P4 -->|"200, isti RevisionId i evaluator, tekst na jeziku"| C
```

Pravo se proverava pre jezika, pa ni neispravan jezik ne otkriva da laboratorija postoji. Revizija se bira pre prevoda, pa jezik ne može da utiče na reviziju ni na ocenjivanje. Menja se samo tekst.

**Dodavanje prevoda** (upis, sa auditom):

```mermaid
flowchart LR
  T["Nastavnik - nepouzdana zona"] -->|"kolačić sesije, CSRF, labId, revisionId, en tekst"| Q0
  subgraph S["Server - granica poverenja"]
    Q0(("0 Sesija i CSRF")) -->|"aktivan nalog"| Q1(("1 Pravo nad revizijom"))
    I[("Sesije i nalozi")] --> Q0
    L[("Laboratorije i članstvo")] --> Q1
    R[("REV revizije")] -->|"laboratorija revizije"| Q1
    Q1 -->|"autor, nastavnik kursa"| Q2(("2 Jezik, nacrt i validacija"))
    R -->|"stanje revizije"| Q2
    Q2 -->|"ispravan en prevod nacrta"| Q3(("3 Upis prevoda"))
    Q3 -->|"INSERT, PK revizija+jezik"| D[("lab_localization.translations")]
    Q3 -->|"sačuvano"| Q4(("4 Audit"))
    R -->|"kurs revizije"| Q4
    Q4 -->|"laboratory.translation.added: ID-jevi i jezik, bez teksta"| A[("Audit baza")]
    Q1 -->|"odbijeno: access.denied"| A
  end
  Q0 -->|"401 / 403 CSRF"| T
  Q1 -->|"403, isto i za nepostojeću reviziju"| T
  Q2 -->|"400 / 404 / 409 REVISION_NOT_DRAFT"| T
  Q3 -->|"409 CONFLICT, prvi prevod ostaje"| T
  Q4 -->|"201"| T
```

Akter u audit zapisu dolazi iz serverske sesije, a kurs iz REV revizije, ne iz zahteva. Tekst prevoda ne prelazi u audit bazu.

## Bezbednosni zahtevi

- **Provera prava na serveru:**
  - Identitet dolazi isključivo iz prave sesije (`LabCaller`). `SessionCheckMiddleware` ne pušta razvojno zaglavlje za LAB-07 rute ni u Development okruženju.
  - Čitanje: bez prava pozivalac dobija isti 404 kao za nepostojeću laboratoriju, sa istim telom odgovora.
  - Dodavanje prevoda: `AddLabLocalization` prvo proverava pravo, pre čitanja bilo kakvih podataka. Za nepostojeću reviziju odgovor je isti 403 kao za tuđu, pa ID-jevi ne mogu da se pogađaju.
  - Prevod se prihvata samo za nacrt. Revizija u pregledu, objavljena ili arhivirana daje 409 `REVISION_NOT_DRAFT`, pa tekst koji studenti vide ne može da se promeni bez nove revizije i REV pregleda.
  - Adapter traži da `actorId` bude isti kao subjekat iz sesije; stanje naloga se uzima iz sesije, ne od pozivaoca.
  - Politike su singleton, pa scoped servise (repozitorijum laboratorija, članstvo) uzimaju kroz novi scope za svaki poziv.
  - Odbijeni pokušaji se upisuju u audit dnevnik kroz Access (`access.denied`, sa radnjom i razlogom).
  - Uspešno sačuvan prevod se upisuje kao `laboratory.translation.added` (privilegovana radnja, spec 2.1): `Success`, akter iz sesije, kurs revizije, resurs `Revision` i detalji `laboratoryId` i `language` (`en`). Validaciona greška i konflikt ništa ne menjaju, pa nemaju zapis uspeha. Zapis nije u transakciji sa prevodom (best effort, isto kao LAB-01): neuspeh writer-a se loguje kao upozorenje i ne poništava sačuvan prevod.
  - Prevod i REV objava iste revizije istovremeno: upis prevoda u svojoj transakciji zaključava red revizije (`FOR SHARE`, `RevisionDraftLock`) i tek tada proverava da je nacrt. REV objava drži `FOR UPDATE` na istom redu, pa jedno čeka drugo: ili prevod uđe pre objave, ili posle nje dobija 409 `REVISION_NOT_DRAFT`.
  - Dva istovremena prevoda iste revizije na istom jeziku: primarni ključ `(revision_id, language)` u bazi propušta tačno jedan, drugi dobija 409 `CONFLICT`.
- **Validacija ulaza i osetljivi podaci:**
  - Podržani su samo `sr` i `en`. Odbijaju se `xx`, `1`, `sr,en` i ponovljen parametar `lang`.
  - Pri dodavanju prevoda jezik je obavezan i mora biti `en`. Srpski se odbija sa 400 `INVALID_LANGUAGE`, jer je srpski tekst deo revizije i ne sme da se zameni mimo REV pregleda.
  - Naslov je obavezan, do 200 znakova, isto kao naslov u definiciji revizije (`PublicationDefinition`). Opis ima do 2000, a uputstva do 20000 znakova. Kontrolni znakovi se odbijaju, osim novog reda i taba u opisu i uputstvima.
  - Telo zahteva je ograničeno na 128 KB i mora biti JSON. Neispravan ili prevelik JSON daje 400 `INVALID_BODY`, bez stack trace-a, i kad telo nema `Content-Length` (chunked), pa Kestrel prekida čitanje.
  - Neočekivana greška daje 500 sa `traceId`, a detalji ostaju u serverskom logu.
  - Odgovor za sadržaj ima `Cache-Control: no-store`.
  - `LabLocalization` nema evaluator i ne može da se menja posle pravljenja.
  - Tekst se čuva kakav jeste, a klijent mora da ga prikaže kao tekst, ne kao HTML.
  - Baza ponavlja pravila domena (check ograničenja za ID revizije, jezik i neprazan naslov), pa ni red upisan mimo aplikacije ne prolazi. Red koji ne zadovoljava domen se ne prikazuje, vraća se srpski tekst.
- **HTTP mapiranje:** `INVALID_*` u 400, bez sesije 401, `FORBIDDEN` u 403, `NOT_FOUND` u 404, `CONFLICT` i `REVISION_NOT_DRAFT` u 409, `STORAGE_UNAVAILABLE` (skladište nije podešeno van Development-a) u 503.
- **Negativni scenariji (pokriveni HTTP testovima):**
  - Zahtev bez sesije, i za čitanje i za upis: 401.
  - Korisnik van kursa i nastavnik kursa koji nije autor čitaju: 404, isto telo kao za nepostojeću laboratoriju, i sa neispravnim jezikom.
  - Student dodaje prevod: 403, ništa se ne upisuje, odbijanje je u audit dnevniku.
  - Nastavnik koji nije autor i korisnik van kursa dodaju prevod: 403.
  - Nepostojeća revizija: 403. Revizija druge laboratorije: 404.
  - Nepodržan ili ponovljen jezik: 400 `INVALID_LANGUAGE`. Prevod na srpski: 400 `INVALID_LANGUAGE`. Prazan naslov: 400 `INVALID_TITLE`.
  - Prevod objavljene revizije: 409 `REVISION_NOT_DRAFT`, ništa se ne upisuje.
  - Drugi prevod na istom jeziku: 409 `CONFLICT`, prvi prevod ostaje.
  - Prevod nacrta se ne vidi dok revizija nije objavljena, a novi nacrt ne zamenjuje objavljenu reviziju.
  - Objavljena revizija ima srpski tekst bez ikakvog ručnog unosa.
  - Prevod je i posle restarta API-ja (novi host nad istom bazom) i nalazi se u tabeli `lab_localization.translations`.
  - Uspešan prevod ima tačno jedan audit zapis sa pravim akterom i bez teksta; konflikt, odbijanje i neispravan naslov nemaju zapis uspeha.

## Pretnje, kontrole, testovi i dokaz

Specifikacija 7.1. Dokaz D4 je opisan u odeljku „Dokazi rada”. Unit testovi su u `Platform.LabLocalization.Tests`, HTTP i seed testovi u `Platform.Laboratories.IntegrationTests` (`LabLocalizationHttpTests`, `LabLocalizationSeedTests`), a audit ugovor u `Platform.Audit.Tests` (`LaboratoryAuditContractTests`).

| Pretnja | Kontrola | Test | Dokaz |
| --- | --- | --- | --- |
| Izbor jezika menja reviziju ili ocenjivanje (lažno prikazan rezultat) | revizija i evaluator se biraju pre jezika; `LabLocalization` nema evaluator | `Sr_and_en_show_the_same_revision_and_evaluator_with_different_text`, `SerbianAndEnglish_ShowTheSameRevisionAndEvaluator`, `Seed_SerbianAndEnglishShowTheSameRevisionAndEvaluator` | D4 |
| Student ili nastavnik koji nije autor menja tekst laboratorije | `LabTranslationPolicy` kroz `IAccessDecision`; pravo se proverava pre čitanja podataka | `Student_cannot_add_a_translation`, `StudentAddsTranslation_Returns403_StoresNothingAndIsAudited`, `TeacherWhoIsNotAuthorOrMember_CannotAddTranslation` | D4 |
| Pogađanje ID-jeva revizija i laboratorija | ista 403 za nepostojeću i tuđu reviziju; isti 404 i isto telo za tuđu i nepostojeću laboratoriju | `NonexistentRevision_CannotBeTranslated`, `ReadWithoutRightToTheLaboratory_IsIndistinguishableFromNonexistentLaboratory` | D4 |
| Objavljen tekst se menja mimo REV pregleda | prevod samo za nacrt (409 `REVISION_NOT_DRAFT`); srpski se ne prima kao prevod | `PublishedRevision_CannotBeTranslated_Returns409`, `Serbian_is_the_revision_text_and_cannot_be_added_as_a_translation` | D4 |
| Prevod upisan u reviziju objavljenu između provere i upisa | provera nacrta i upis u istoj transakciji, pod `FOR SHARE` zaključavanjem reda revizije koje čeka REV `FOR UPDATE` | `TranslationRacingPublication_NeverLandsOnAPublishedRevision` (objava potvrđena: 409 i bez reda; objava povučena: 201) | D4 |
| Prepisivanje tuđeg prevoda ili trka dva upisa | primarni ključ `(revision_id, language)`; drugi upis daje 409 | `ExistingTranslation_IsNotOverwritten`, `Second_translation_in_the_same_language_does_not_overwrite_the_first` | D4 |
| Gubitak prevoda (restart, više instanci) prikaže drugi tekst | PostgreSQL skladište umesto memorije; van Development-a nema tihog pada u memoriju | `Translation_SurvivesApiRestart`, `Translation_IsStoredInPostgreSql` | D4 |
| Privilegovana izmena bez traga ili sa podmetnutim akterom | `laboratory.translation.added` posle upisa; akter iz sesije, kurs iz revizije; samo ID-jevi i jezik | `AddedTranslation_IsAuditedWithTrustedActorAndWithoutText`, `TranslationAdded_RejectsTextAndForgedActor`, `Stored_translation_is_recorded_in_the_audit_log_once` | D4 |
| Lažan zapis uspeha za neuspelu ili odbijenu radnju | audit se poziva samo za sačuvan prevod; tip nema Denied ishod | `RefusedOrConflictingTranslation_IsNotAuditedAsSuccess`, `TranslationAdded_RejectsDenialsAnonymousActorsAndOtherLanguages` | D4 |
| Lažni identitet iz zaglavlja (`X-Test-User`) | LAB-07 čita samo pravu sesiju (`LabCaller`), i u Development-u | `RequestWithoutSession_Returns401` | D4 |
| Prevelik ili neispravan unos (DoS, kontrolni znakovi) | telo do 128 KB, JSON, limiti dužine i zabrana kontrolnih znakova; check ograničenja u bazi | `InvalidTranslation_Returns400`, testovi domena `LabLocalizationTests` | D4 |
| Curenje internih detalja u grešci | fiksne poruke i kodovi; 500 samo sa `traceId` | HTTP testovi kodova grešaka (`ErrorCode`) | D4 |

## Otvorena pitanja

- Prevod se dodaje nacrtu, ali nije deo snapshot-a koji REV pregled odobrava. Treba dogovoriti sa REV-om da li odobravalac treba da vidi i engleski tekst.
- Mapiranje `Title`/`Goal`/`Question` na `title`/`description`/`instructions` treba potvrditi sa REV-om i AUT-04.
- Sa AUT-04 treba dogovoriti da li se prevode i zadaci iz `LabPublicContent` i koji tekst student na kraju vidi.
- `LabContentReadPolicy` pušta studenta samo kada laboratorija nije arhivirana i kada je javni sadržaj u LabVisibility potvrđeno `Published`, isto kao LAB-03. Nepostojeći ili neispravan zapis vidljivosti (reader vraća `null`) znači odbijanje, i kada REV ima objavljenu reviziju. REV objava taj zapis još ne upisuje; za demo ga upisuje `scripts/lab07/seed.ps1`.
- Uloga na kursu dolazi iz `InMemoryCourseMembership` u Development/Testing okruženju (demo kurs `aaaaaaaa-…` u `Program.cs`), a van njih iz ACC-02 (`AccCourseMembership`, #299).
- Audit zapis prevoda nije u istoj transakciji sa prevodom (best effort, kao LAB-01). Za strogu atomarnost potreban je zajednički transactional/outbox tok sa Timom 12.
- Novi tip `laboratory.translation.added` u AUD katalogu traži pregled Tima 12 (opis u [audit/CONTRACTS.md](audit/CONTRACTS.md)).

## Demo podaci na pravom serveru (seed)

`scripts/lab07/seed.ps1` priprema prikaz sr/en bez FAKE režima, po uzoru na skriptu Tima 10:

1. proverava `.env` i Docker i čeka bazu (`docker compose up -d db`);
2. primenjuje migracije koje LAB-07 koristi: REV revizije (`LaboratoriesDbContext`), REV dozvole (`RevisionSecurityDbContext`) i prevode (`LabLocalizationDbContext`);
3. izvršava `scripts/lab07/seed.sql` preko `psql`-a u kontejneru baze;
4. proverava i ispisuje podatke.

Za demo laboratoriju `77777777-7777-7777-7777-777777777777` (LAB-01 Development demo, nastavnik teacher@example.com, demo kurs `aaaaaaaa-…`) seed upisuje:

| Podatak | Vrednost |
| --- | --- |
| Politika objave demo kursa | nezavisno odobrenje (ista vrednost kao `CoursePublishPolicyDemoSeed`) |
| REV dozvole | teacher@example.com: `revision.create`, `read`, `mine`, `submit`; admin@example.com (1111…, nastavnik demo kursa): `read`, `pending.reviews`, `approve`, `return` |
| Objavljena revizija `07070707-0000-4000-8000-000000000001` | „Analiza neuspešnih prijava”, evaluator `event-set-v1`, isti oblik kao posle REV toka (submit pa approve, odluka recenzenta koji nije autor, snapshot čiji SHA-256 je `ContentHash`) |
| Engleski prevod te revizije | „Failed login analysis” u `lab_localization.translations` |
| Nacrt `07070707-0000-4000-8000-000000000002` | bez prevoda, za uživo dodavanje prevoda kroz ekran |

Ponovno pokretanje ništa ne menja i ništa ne briše. Seed je samo za lokalnu bazu.

```powershell
powershell -ExecutionPolicy Bypass -File scripts/lab07/seed.ps1
```

Očekivano na kraju: `LAB-07 seed PASS: objavljena revizija, engleski prevod i nacrt su u bazi.` Zatim u `.env` treba da postoji `ConnectionStrings__Laboratories` (skripta ispisuje tačan red ako ga nema), pa se pokreću API i frontend. U Development-u API sam primenjuje LAB-07 migraciju pri pokretanju; REV migracije primenjuje seed skripta.

**Demonstracija** (sekcija „Laboratorije i jezičke verzije” na `http://localhost:5173`, bez `VITE_LAB07_FAKE_CONTENT`):

1. Prijava kao student@example.com, „Prikaz laboratorije” sa ID-em `77777777-…`: srpski tekst, revizija `07070707-…-000000000001`, evaluator `event-set-v1`.
2. Prebacivanje na English: „Failed login analysis”, ista revizija i isti evaluator.
3. Prijava kao teacher@example.com (MFA), „Engleski prevod” za nacrt `07070707-…-000000000002`: 201; ponovni pokušaj: 409 jer prevod već postoji.
4. Restart API-ja: prevod iz koraka 2 i 3 je i dalje tu.
5. U audit bazi: `SELECT event_type, outcome, actor_id, resource_id, details FROM audit.audit_events WHERE event_type = 'laboratory.translation.added';` pokazuje zapis iz koraka 3, bez teksta prevoda.

Isti `seed.sql` automatski proverava `LabLocalizationSeedTests` (dva pokretanja nad bazom sa svim migracijama, pa čitanje kroz pravi reader i PostgreSQL skladište).

## Dokazi rada

- **Kod:** `backend/Platform.LabLocalization` (domen, slučajevi upotrebe, `Infrastructure/Persistence` sa migracijom), `backend/Platform.Api/Modules/LabLocalization` (HTTP, politike, adapteri ka REV-u, Access-u i Audit-u), `backend/Platform.Audit/Contracts` (tip `laboratory.translation.added`), `scripts/lab07` (seed).
- **Testovi:**
  - `backend/Platform.LabLocalization.Tests`: domen i slučajevi upotrebe, sa fake revizijom, fake pravima i fake audit-om.
  - `backend/Platform.Laboratories.IntegrationTests/LabLocalizationHttpTests.cs`: 30 HTTP slučajeva nad pravim API hostom (Production okruženje), pravim PostgreSQL-om (Testcontainers), pravim sesijama i revizijama objavljenim kroz REV rute, uključujući restart, PostgreSQL tabelu i audit zapis.
  - `backend/Platform.Laboratories.IntegrationTests/LabLocalizationSeedTests.cs`: 4 provere seed-a nad bazom sa svim migracijama.
  - `backend/Platform.Audit.Tests/LaboratoryAuditContractTests.cs`: ugovor tipa `laboratory.translation.added`.
- **Glavni testovi:** `Sr_and_en_show_the_same_revision_and_evaluator_with_different_text` (unit), `SerbianAndEnglish_ShowTheSameRevisionAndEvaluator` (HTTP), `Translation_SurvivesApiRestart` (HTTP), `AddedTranslation_IsAuditedWithTrustedActorAndWithoutText` (HTTP).
- **Pokretanje** (integracioni testovi traže pokrenut Docker):

```powershell
dotnet build backend/SecurityLab.slnx -c Release
dotnet test backend/Platform.LabLocalization.Tests/Platform.LabLocalization.Tests.csproj -c Release --no-build
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj -c Release --no-build --filter "TestCategory=LAB-07"
dotnet test backend/Platform.Audit.Tests/Platform.Audit.Tests.csproj -c Release --no-build --filter "TestCategory!=AuditRuntime&TestCategory!=AuditPostgres"
```

- **D4** (5. decembar 2026, osnova `origin/main` `8998b9fe` sa ovom dopunom, .NET SDK 10.0.115, Linux, Docker 29.9.3, `postgres:17-alpine`): build `SecurityLab.slnx` bez grešaka; LAB-07 unit 60/60; LAB-07 integracioni 34/34 (30 HTTP i 4 seed); AUD bez zasebnih runtime okruženja 769/769. Ovo je lokalni rezultat, ne GitHub CI provera.
- **Ceo backend** (isti dan i osnova, `dotnet test backend/SecurityLab.slnx`): svi test projekti prolaze, 0 neuspelih (preskočeni su samo testovi koji traže posebno okruženje, kao i na `main`-u).
- **D5, ručna provera na pravom serveru** (5. decembar 2026): `docker compose` baza, REV, LAB-07 i REV-dozvole migracije i `seed.sql` (dva puta, drugi put bez promena), API u Development režimu sa `ConnectionStrings__Laboratories`. Student posle prave prijave: `GET /content?lang=sr` i `?lang=en` daju 200 sa istim `revisionId` `07070707-…-000000000001` i evaluatorom `event-set-v1`, a različitim tekstom. Nastavnik posle prijave i MFA: prevod nacrta 201, ponovljen 409 `CONFLICT`; student 403. U `audit.audit_events` je jedan `laboratory.translation.added` (Success, akter 4444…, kurs `aaaaaaaa-…`, resurs `Revision` nacrta, detalji samo `laboratoryId` i `language`) i `access.denied` za studenta (`lab.localization.translate`, `policy_denied`).
- **Raniji rezultat** (30. novembar 2026, posle prelaska na Result obrazac): unit 58/58, HTTP 26/26.
- **Frontend testovi** (`frontend/src/components/labs/`, vitest): `labsApi.test.ts`, `labTranslationsApi.test.ts`, `LabView.test.tsx`, `TranslationForm.test.tsx`; pokreću se sa `npm test` u folderu `frontend`.
- **Sledeći koraci:** pregled novog AUD tipa sa Timom 12, dogovor sa REV-om o prikazu prevoda odobravaocu.

## Upotreba AI alata

AI asistent (Claude) mi je pomagao pri analizi postojećeg koda i ugovora drugih modula (REV revizije, Access, Audit katalog, LAB-01 seed i skripta Tima 10), pri izradi PostgreSQL skladišta, migracije, audit adaptera, seed skripte i testova, i pri uređivanju ove dokumentacije. Predloge sam pregledala kroz razlike u kodu, uskladila sa postojećim ugovorima, pokrenula build i testove (rezultat D4) i proverila da dokument opisuje stvarno stanje koda. Ovo opisuje način korišćenja alata prema pravilima polaganja 10.1.
