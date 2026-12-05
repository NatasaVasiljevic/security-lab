# AUT-04 i AUT-07 — dokaz testiranja

Struktura prati spec, poglavlje 8.1: zahtev, preduslov i akcija, očekivano, dokaz (ime testa, datum, verzija koda, rezultat).

## Izvršenje

| Stavka | Vrednost |
|---|---|
| Datum | 2026-12-05 |
| Verzija koda | `main` `56772165` sa spojenim #487 (`c49b009b`); #487 je u međuvremenu spojen na `main` (`2a154e36`) |
| Okruženje | .NET 10, PostgreSQL 17 (`postgres:17-alpine`, docker compose i test skripta), Docker, Node 20 |
| Backend, LabVisibility | **314 / 314 prošlo, 0 preskočeno** (uključujući testove nad PostgreSQL-om i T27) |
| Audit, LabVisibility nad PostgreSQL-om | **2 / 2 prošlo** (tri ponovljena pokretanja; prvo pokretanje na hladnoj bazi imalo je jedan pad zbog roka od 1 s, vidi [Poznata ograničenja](../AUT-04-AUT-07.md#poznata-ograničenja)) |
| Frontend, `src/labs` (Vitest) | **81 / 81 prošlo** (4 fajla) |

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
| AUT-04 | Upisan student traži objavljenu laboratoriju | `200`, samo javna polja, nema odgovora ni polja za odgovor | `StudentLabViewTests`: `EnrolledStudent_GetsOnlyPublicFields`; `LabVisibilityDomainTests`: `StudentView_Reflection_ContainsOnlyApprovedPublicProperties`, `StudentView_JsonContainsOnlyPublicData` | 16 + 19 prošlo |
| AUT-04 | Javni sadržaj se čita iz baze | Upit ne dira tabelu ključa; kolona odgovora postoji samo u `lab_evaluator_key` | `LabVisibilityPostgresTests`: `ReaderSql_NeverTouchesEvaluatorKeyTable`, `Database_AnswerColumnExistsOnlyInEvaluatorKeyTable`; `LabVisibilityPersistenceTests`: `PublicRows_HaveNoNavigationToEvaluatorKey` | 13 + 12 prošlo |
| AUT-04 | Kontroler pokuša da dobije skladište ključa | Nijedan kontroler ne zavisi od `IEvaluatorKeyStore` ni `EvaluatorKeyReader` | `EvaluatorKeyAccessTests`: `NoController_DependsOnKeyStoreOrReader` | prošlo |
| AUT-04, ACC-05 | Student, nastavnik drugog kursa, korisnik van kursa, blokiran nastavnik, anoniman korisnik čitaju ključ | `null`, bez razloga; pokušaj u auditu bez odgovora | `EvaluatorKeyAccessTests` (10), `EvaluatorIdentitySpoofingTests` (12) | 22 prošlo |
| AUT-04 | Evaluator traži bilo koju drugu radnju | Dozvoljen samo `lab.key.read` | `EvaluatorLeastPrivilegeTests` (#355) | 6 prošlo |
| AUT-04 | Nastavnik upisuje ključ za nacrt kroz HTTP | `204` bez tela, `no-store` | `EvaluatorKeyWriteIntegrationTests`: `CourseTeacher_CanSaveDraftKey_ThroughRealHttpPipeline` | prošlo |
| AUT-04 (negativno) | Student upisuje ključ; zahtev bez sesije ili CSRF tokena; neispravan JSON | `404` / `401` / `403` / `400`, use case se ne poziva, odgovor ne ponavlja odgovore | `EvaluatorKeyWriteIntegrationTests`: `Student_CannotReplaceDraftKey_ThroughRealHttpPipeline`; `EvaluatorKeyWriteHttpTests` (12) | 13 prošlo |
| AUT-04 | Upis ključa posle objave; neispravan ključ | `409` i stari ključ ostaje; `400` sa kodom, stari ključ ostaje | `LabVisibilityKt2ContractTests`: `SaveEvaluatorKey_AfterPublication_PreservesOriginalKey`, `SaveEvaluatorKey_InvalidInput_PreservesPreviousKey`; `LabVisibilityDomainTests`: `CreateKey_*` | 26 + 19 prošlo |
| AUT-04 | Upis novog ključa padne na pola | Stari ključ ostaje (transakcija) | `LabVisibilityPostgresTests`: `Store_FailedSave_RollsBackAndKeepsOldKey`, `NewLab_KeyFails_NothingIsSaved` | prošlo |
| AUT-04 (T27) | Objava i upis ključa u istom trenutku, nad PostgreSQL-om | Ključ se nikad ne promeni posle objave; upis koji čeka objavu dobija `409`, objava koja čeka upis objavljuje sa novim ključem | `LabVisibilityPostgresConcurrencyTests`: `KeyWrite_WaitsForPublication_ThenRefusesAndKeepsKeyThatPublicationSaw`, `Publication_WaitsForKeyWrite_ThenPublishes`, `SimultaneousPublicationAndKeyWrite_AlwaysEndConsistent` (10 ponavljanja); `SaveEvaluatorKeyStateRaceTests` (2) | 14 prošlo |
| AUT-04 | Oštećen red javnog sadržaja ili ključa u bazi | Laboratorija nedostupna (`null`), ključ ne postoji; alarm bez sadržaja | `LabVisibilityPersistenceTests`: `EfReader_InvalidContentInDatabase_ReturnsNullAndRaisesAlarm`; `LabVisibilityPostgresTests`: `Store_IncompleteKeyInDatabase_IsRejected` | prošlo |
| AUT-07 | Nastavnik kursa otvara pregled nacrta | `200`, isto što će student videti, bez odgovora | `LabPreviewHttpTests`: `CourseTeacher_GetsDraftPreview`; `LabPreviewNegativeTests`: `PreviewView_EqualsStudentViewOfSameContentAfterPublish`, `PreviewJson_ContainsNoAnswer` | 10 + 3 prošlo |
| AUT-07 (negativno) | Student, nastavnik drugog kursa, neaktivan nastavnik sa važećom sesijom, bez identiteta | `404` (isto za zabranjeno i nepostojeće), `401` bez identiteta | `LabPreviewHttpTests`: `NotCourseTeacher_Gets404`, `InactiveCourseTeacher_WithStillValidSession_Gets404`, `Forbidden_And_Missing_LookTheSame`, `WithoutIdentity_Gets401` | prošlo |
| AUT-07 + AUT-04 | Objava nacrta bez potpunog ključa; nedozvoljen prelaz; tuđa promena stanja | Odbijeno (`key_incomplete`, `invalid_transition`, `state_changed`), stanje se ne menja, pokušaj u auditu | `ApplyLabPublicationTests` (21) | prošlo |
| AUT-07 | Pregled nacrta → objava → arhiviranje kroz HTTP | Pregled = studentski prikaz posle objave; posle arhiviranja student dobija `404` | `LabPublicationFlowHttpTests`: `PreviewOfDraft_EqualsStudentViewAfterPublish_AndArchiveHidesLabFromStudent` | prošlo |
| AUT-04, AUT-07 nad bazom | Ceo HTTP tok nad PostgreSQL-om i demo seed | Student vidi objavljenu bez odgovora, nacrt `404`; nastavnik vidi nacrt bez odgovora | `LabVisibilityPostgresHttpTests` (6) | prošlo |
| ACC-02, ACC-05 | Uloga se menja u ACC-02 (suspenzija, asistent, ispad izvora) | Pristup se gubi na sledećem zahtevu; ispad daje odbijanje i `membership.unavailable` | `AccCourseMembershipTests` (24), `AccCourseMembershipHttpTests`: `MembershipLossOrAccFailure_DeniesAccess` | 28 prošlo |
| AUD-01, AUD-03 | Čitanje, odbijanje, upis ključa, objava | Zapis sa akterom, radnjom, kursom i correlation ID-jem, bez odgovora; fiksni kodovi; nepoznata radnja se ne upisuje; AUD koji visi ili baca grešku ne menja odluku, a `RecordAsync` daje `audit.unavailable` | `LabVisibilityDurableAuditTests` (61) | prošlo |
| AUD-01 nad bazom | Stvarni tok `EvaluatorKeyReader` → adapter → `ITrustedAuditWriter` → PostgreSQL | Zapis pročitan iz baze ima tačnog aktera, radnju, kurs i correlation ID; nema ključa | `LabVisibilityAuditPostgresTests` (2) | prošlo |
| ACC-05 | Nepoznata laboratorija ili neregistrovana radnja; dvostruka registracija | Uvek odbijeno; dvostruka registracija ruši pokretanje | `LabVisibilitySkeletonTests` (7), `LabVisibilityEndpointMetadataTests` (4) | 11 prošlo |
| #323 | Očekivana greška u domenu, skladištu, auditu ili objavi | Rezultat sa kodom iz `LabVisibilityErrorCodes`, bez izuzetka; neuspeh prekida sledeće korake; HTTP odgovor isti kao pre refaktora, nepoznat kod se ne šalje klijentu | `LabVisibilityResultTests` (14), `LabVisibilityHttpMapperTests` (17), `LabVisibilityDomainTests`: `CreateLab_*`, `CreateKey_*` | 31 + 19 prošlo |
| AUT-04, AUT-07 (frontend) | Prikaz, pregled i forma za ključ u browseru | Ekran ne prikazuje `expectedAnswer`; isto prikazuje zabranjeno i nepostojeće; forma ključ samo šalje (`PUT`), nikad ga ne čita i prazni polja; greške ne ponavljaju odgovore; bez razvojnog identiteta u produkciji | `src/labs/*.test.ts(x)` (4 fajla) | 81 prošlo |

## Ručne provere

| Provera | Rezultat |
|---|---|
| Ključ unet kroz ekran (`teacher@example.com`, sa MFA) za nacrt `5555…` čuva se nad PostgreSQL-om, a audit zapis postoji bez odgovora | potvrđeno (Antonić): red ključa je u `lab_visibility.lab_evaluator_key`, a `expected_answer` postoji samo u toj tabeli; audit zapis je `lab.visibility.accessed` sa `details.action = lab.key.write`, ishod `Success`, akter `4444…`, kurs `aaaa…`, a `details` sadrži samo `action`, `laboratoryId` i `reasonCode`, bez odgovora |

Veza sa pretnjama (T1–T31) je u koloni „Automatski test“ [modela pretnji](threat-model.md).
