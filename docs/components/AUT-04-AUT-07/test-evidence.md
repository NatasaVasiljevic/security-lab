# AUT-04 i AUT-07 — dokaz testiranja

Struktura prati spec, poglavlje 8.1: zahtev, preduslov i akcija, očekivano, dokaz (ime testa, datum, verzija koda, rezultat).

## Izvršenje

| Stavka | Vrednost |
|---|---|
| Datum | 2026-12-06 |
| Verzija koda | `main` `278fb330` sa granom `fix/AUT-04-storage-unavailable` (greška baze pri upisu ključa, ADR-004), posle #569, #580 i #610 |
| Okruženje | .NET 10; PostgreSQL 16 lokalno (docker compose, test skripta i CI koriste PostgreSQL 17, `postgres:17-alpine`); Node 22 |
| Backend, LabVisibility, sa `LABVISIBILITY_TEST_POSTGRES` | **349 / 349 prošlo, 0 preskočeno**, jedno pokretanje (uključujući testove nad PostgreSQL-om i T27) |
| Backend, LabVisibility, bez baze | 312 prošlo, 37 preskočeno (testovi nad bazom se preskaču bez `LABVISIBILITY_TEST_POSTGRES`) |
| Testovi nad bazom, filter skripte `scripts/test-labvisibility-postgres.ps1` | **37 / 37 prošlo** (isti filter, `LabVisibilityPostgres*`, pokrenut sa `dotnet test`; skripta ga pokreće nad privremenim kontejnerom) |
| Audit, LabVisibility nad PostgreSQL-om | **2 / 2 prošlo** (prvo pokretanje na hladnoj bazi imalo je jedan pad zbog roka od 1 s, a ponovljeno je prošlo; vidi [Poznata ograničenja](../AUT-04-AUT-07.md#poznata-ograničenja)) |
| Frontend, `src/labs` (Vitest) | **86 / 86 prošlo** (4 fajla) |

Komande:

```bash
dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~Platform.Tests.LabVisibility" --logger "trx;LogFileName=labvisibility.trx"
powershell -ExecutionPolicy Bypass -File scripts/test-labvisibility-postgres.ps1
dotnet test backend/Platform.Audit.Tests --filter "FullyQualifiedName~LabVisibility"   # uz AUDIT_TEST_RUNTIME_CONNECTION_STRING
cd frontend && npx vitest run src/labs
```

Testovi nad PostgreSQL-om se preskaču bez promenljive `LABVISIBILITY_TEST_POSTGRES` (odnosno `AUDIT_TEST_RUNTIME_CONNECTION_STRING`); u CI-ju ih pokreću skripte iznad. TRX izveštaj je dokaz izvršenja.

## Zahtev → test → rezultat

| Zahtev | Preduslov i akcija | Očekivano | Testovi (klasa: primeri) | Rezultat |
|---|---|---|---|---|
| AUT-04 | Upisan student traži objavljenu laboratoriju | `200`, samo javna polja, nema odgovora ni polja za odgovor | `StudentLabViewTests`: `EnrolledStudent_GetsOnlyPublicFields`; `LabVisibilityDomainTests`: `StudentView_Reflection_ContainsOnlyApprovedPublicProperties`, `StudentView_JsonContainsOnlyPublicData` | 16 + 20 prošlo |
| AUT-04 | Javni sadržaj se čita iz baze | Upit ne dira tabelu ključa; kolona odgovora postoji samo u `lab_evaluator_key` | `LabVisibilityPostgresTests`: `ReaderSql_NeverTouchesEvaluatorKeyTable`, `Database_AnswerColumnExistsOnlyInEvaluatorKeyTable`; `LabVisibilityPersistenceTests`: `PublicRows_HaveNoNavigationToEvaluatorKey` | 13 + 21 prošlo |
| AUT-04 | Kontroler pokuša da dobije skladište ključa | Nijedan kontroler ne zavisi od `IEvaluatorKeyStore` ni `EvaluatorKeyReader` | `EvaluatorKeyAccessTests`: `NoController_DependsOnKeyStoreOrReader` | prošlo |
| AUT-04, ACC-05 | Student, nastavnik drugog kursa, korisnik van kursa, blokiran nastavnik, anoniman korisnik čitaju ključ | `null`, bez razloga; pokušaj u auditu bez odgovora | `EvaluatorKeyAccessTests` (10), `EvaluatorIdentitySpoofingTests` (12) | 22 prošlo |
| AUT-04 | Evaluator traži bilo koju drugu radnju | Dozvoljen samo `lab.key.read` | `EvaluatorLeastPrivilegeTests` (#355) | 6 prošlo |
| AUT-04 | Nastavnik upisuje ključ za nacrt kroz HTTP | `204` bez tela, `no-store` | `EvaluatorKeyWriteIntegrationTests`: `CourseTeacher_CanSaveDraftKey_ThroughRealHttpPipeline` | prošlo |
| AUT-04 (negativno) | Student upisuje ključ; zahtev bez sesije ili CSRF tokena; neispravan JSON | `404` / `401` / `403` / `400`, use case se ne poziva, odgovor ne ponavlja odgovore | `EvaluatorKeyWriteIntegrationTests`: `Student_CannotReplaceDraftKey_ThroughRealHttpPipeline`; `EvaluatorKeyWriteHttpTests` (12 od 16; 3 su za B07 i 1 za `503`, ispod) | 13 prošlo |
| AUT-04 | Upis ključa posle objave; neispravan ključ | `409` i stari ključ ostaje; `400` sa kodom, stari ključ ostaje | `LabVisibilityKt2ContractTests`: `SaveEvaluatorKey_AfterPublication_PreservesOriginalKey`, `SaveEvaluatorKey_InvalidInput_PreservesPreviousKey`; `LabVisibilityDomainTests`: `CreateKey_*` | 26 + 20 prošlo |
| AUT-04 | Nastavniku se posle uspešnog upisa opozove sesija, odnosno ukloni članstvo na kursu | ponovljeni `PUT`: `401`, odnosno `404 lab_not_available`, oba sa `no-store`; sačuvan ključ se ne menja | `EvaluatorKeyWriteSessionMembershipTests` (2, #610) | prošlo |
| AUT-04 | Baza nije dostupna posle uspešne autorizacije (upis ključa) | `503` + `storage_unavailable`, `no-store`, telo bez ključa, audit Failure, ključ nepromenjen; čitanje daje `null` uz alarm (ADR-004) | `LabVisibilityStorageFailureTests` (4), `EvaluatorKeyWriteHttpTests.MapsOutcomeWithoutExposingAnswers(Unavailable…)` | prošlo |
| AUT-04 | Upis novog ključa padne na pola | Stari ključ ostaje (transakcija) | `LabVisibilityPostgresTests`: `Store_FailedSave_ReturnsStorageUnavailable_RollsBackAndKeepsOldKey`, `NewLab_KeyFails_NothingIsSaved` | prošlo |
| AUT-04 (T27) | Objava i upis ključa u istom trenutku, nad PostgreSQL-om | Ključ se nikad ne promeni posle objave; upis koji čeka objavu dobija `409`, objava koja čeka upis objavljuje sa novim ključem | `LabVisibilityPostgresConcurrencyTests`: `KeyWrite_WaitsForPublication_ThenRefusesAndKeepsKeyThatPublicationSaw`, `Publication_WaitsForKeyWrite_ThenPublishes`, `SimultaneousPublicationAndKeyWrite_AlwaysEndConsistent` (10 ponavljanja); `SaveEvaluatorKeyStateRaceTests` (2) | 14 prošlo |
| AUT-04 | Oštećen red javnog sadržaja ili ključa u bazi | Laboratorija nedostupna (`null`), ključ ne postoji; alarm bez sadržaja | `LabVisibilityPersistenceTests`: `EfReader_InvalidContentInDatabase_ReturnsNullAndRaisesAlarm`; `LabVisibilityPostgresTests`: `Store_IncompleteKeyInDatabase_IsRejected` | prošlo |
| AUT-07 | Nastavnik kursa otvara pregled nacrta | `200`, isto što će student videti, bez odgovora | `LabPreviewHttpTests`: `CourseTeacher_GetsDraftPreview`; `LabPreviewNegativeTests`: `PreviewView_EqualsStudentViewOfSameContentAfterPublish`, `PreviewJson_ContainsNoAnswer` | 10 + 3 prošlo |
| AUT-07 (negativno) | Student, nastavnik drugog kursa, neaktivan nastavnik sa važećom sesijom, bez identiteta | `404` (isto za zabranjeno i nepostojeće), `401` bez identiteta | `LabPreviewHttpTests`: `NotCourseTeacher_Gets404`, `InactiveCourseTeacher_WithStillValidSession_Gets404`, `Forbidden_And_Missing_LookTheSame`, `WithoutIdentity_Gets401` | prošlo |
| AUT-07 + AUT-04 | Objava nacrta bez potpunog ključa; nedozvoljen prelaz; tuđa promena stanja | Odbijeno (`key_incomplete`, `invalid_transition`, `state_changed`), stanje se ne menja, pokušaj u auditu | `ApplyLabPublicationTests` (21) | prošlo |
| AUT-07 | Pregled nacrta → objava → arhiviranje kroz HTTP | Pregled = studentski prikaz posle objave; posle arhiviranja student dobija `404` | `LabPublicationFlowHttpTests`: `PreviewOfDraft_EqualsStudentViewAfterPublish_AndArchiveHidesLabFromStudent` | prošlo |
| AUT-04, AUT-07 nad bazom | Ceo HTTP tok nad PostgreSQL-om i demo seed | Student vidi objavljenu bez odgovora, nacrt `404`; nastavnik vidi nacrt bez odgovora | `LabVisibilityPostgresHttpTests` (7) | prošlo |
| ACC-02, ACC-05 | Uloga se menja u ACC-02 (suspenzija, asistent, ispad izvora) | Pristup se gubi na sledećem zahtevu; ispad daje odbijanje i `membership.unavailable` | `AccCourseMembershipTests` (24), `AccCourseMembershipHttpTests`: `MembershipLossOrAccFailure_DeniesAccess` | 28 prošlo |
| AUD-01, AUD-03 | Čitanje, odbijanje, upis ključa, objava | Zapis sa akterom, radnjom, kursom i correlation ID-jem, bez odgovora; fiksni kodovi; nepoznata radnja se ne upisuje; AUD koji visi ili baca grešku ne menja odluku, a `RecordAsync` daje `audit.unavailable` | `LabVisibilityDurableAuditTests` (63) | prošlo |
| AUD-01 nad bazom | Stvarni tok `EvaluatorKeyReader` → adapter → `ITrustedAuditWriter` → PostgreSQL | Zapis pročitan iz baze ima tačnog aktera, radnju, kurs i correlation ID; nema ključa | `LabVisibilityAuditPostgresTests` (2) | prošlo |
| ACC-05 | Nepoznata laboratorija ili neregistrovana radnja; dvostruka registracija | Uvek odbijeno; dvostruka registracija ruši pokretanje | `LabVisibilitySkeletonTests` (7), `LabVisibilityEndpointMetadataTests` (4) | 11 prošlo |
| #323 | Očekivana greška u domenu, skladištu, auditu ili objavi | Rezultat sa kodom iz `LabVisibilityErrorCodes`, bez izuzetka; neuspeh prekida sledeće korake; HTTP odgovor isti kao pre refaktora, nepoznat kod se ne šalje klijentu | `LabVisibilityResultTests` (14), `LabVisibilityHttpMapperTests` (17), `LabVisibilityDomainTests`: `CreateLab_*`, `CreateKey_*` | 31 + 20 prošlo |
| AUT-04, AUT-07 (frontend) | Prikaz, pregled i forma za ključ u browseru | Ekran ne prikazuje `expectedAnswer`; isto prikazuje zabranjeno i nepostojeće; forma ključ samo šalje (`PUT`), nikad ga ne čita i prazni polja; greške ne ponavljaju odgovore; bez razvojnog identiteta u produkciji | `src/labs/*.test.ts(x)` (4 fajla) | 86 prošlo |
| SOLID (DIP), B10 | Kontroleri i demo seed; seed nad memorijom i PostgreSQL-om | Kontroleri zavise samo od interfejsa use case-ova; seeder prati registrovano skladište; seed nad bazom upiše svaku demo laboratoriju tačno jednom, sa ključem | `LabVisibilityDependencyTests` (7), `LabVisibilityPostgresSeedTests` (1) | 8 prošlo |
| B03 | Red ključa u bazi ima prazan ili predug odgovor | Zadatak nije pokriven; objava odbijena, laboratorija ostaje nacrt | `LabVisibilityPostgresCoverageTests` (4) | 4 prošlo |
| B05 | Student čita objavljenu ili nepostojeću laboratoriju | `Cache-Control: no-store` i za `200` i za `404` | `StudentLabViewTests`: `EnrolledStudent_GetsOnlyPublicFields`, `EnrolledStudent_RequestingMissingLab_GetsNotFound` | prošlo |
| B07 | Telo upisa ključa veće od 4 MiB; najveći očekivani ključ (128 zadataka × 4.096 znakova ćirilice, preko 1 MiB) | Veće telo: `413`, `no-store`, use case se ne poziva, odgovor ne ponavlja ključ. Najveći očekivani ključ stiže do use case-a | `EvaluatorKeyWriteHttpTests`: `EvaluatorKeyPut_HasFourMiBRequestSizeLimit`, `OversizedRequest_RealKestrel_Returns413WithoutCallingUseCase`, `LargeValidCyrillicKey_RealKestrel_ReachesUseCase` (pravi Kestrel) | 3 prošlo |
| B08 | Stanje u bazi `1`, `01`, `published`, lista ili prazno | Laboratorija nedostupna (`null`, alarm); student nad PostgreSQL-om dobija `404` | `LabVisibilityPersistenceTests`: `EfReader_NonCanonicalState_ReturnsNullAndRaisesAlarm` (6), `EfReader_CanonicalState_IsRead` (3); `LabVisibilityPostgresHttpTests`: `StudentView_OverPostgres_NumericStateIsNotFound` | 10 prošlo |
| B09 | Interni ključ i red baze se serijalizuju u JSON | JSON nema odgovore | `LabVisibilityDomainTests`: `EvaluatorKeyJson_OmitsAnswersFromDomainObjectsAndDatabaseRow` | prošlo |
| F02, F03 (frontend) | Odgovor API-ja sa dodatnim poljima; `taskId` kao `constructor`, `toString`, `__proto__` | Klijent kopira samo javna polja; forma radi i prazni se posle upisa | Vitest „prihvata javni zadatak i izostavlja dodatna polja nepoznata klijentu“, „kopira samo javna polja, bez evaluator podataka i deljenih referenci“, „bezbedno obrađuje taskId %s, odbija nepotpun unos i prazni polja posle upisa“ | prošlo |

## Ručne provere

| Provera | Rezultat |
|---|---|
| Ključ unet kroz ekran (`teacher@example.com`, sa MFA) za nacrt `5555…` čuva se nad PostgreSQL-om, a audit zapis postoji bez odgovora | potvrđeno (Antonić): red ključa je u `lab_visibility.lab_evaluator_key`, a `expected_answer` postoji samo u toj tabeli; audit zapis je `lab.visibility.accessed` sa `details.action = lab.key.write`, ishod `Success`, akter `4444…`, kurs `aaaa…`, a `details` sadrži samo `action`, `laboratoryId` i `reasonCode`, bez odgovora |

Veza sa pretnjama (T1–T31) je u koloni „Automatski test“ [modela pretnji](threat-model.md), a nalazi bezbednosnog pregleda u odeljku [Nalazi bezbednosnog pregleda](threat-model.md#nalazi-bezbednosnog-pregleda-5122026).
