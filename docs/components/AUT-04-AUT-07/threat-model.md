# Model pretnji: AUT-04 i AUT-07 (Tim 6)

**Vlasnik dokumenta:** Dušan Kovačević (kartica AUT-04-3). Svaki član tima dodaje i održava redove za svoj deo.
**Osnova procene:** `main` na commitu `868ce1f` (26.11.2026) i PR #226 (trajni audit). Redovi za ostale KT2 kartice su označeni kao „Plan KT2“ i ažuriraju se u PR-u te kartice.
**Ažuriranje AUT-07-2 (28.11.2026):** redovi T20–T23, T27 i nov T31, grana `feature/AUT-07-publication-state` (osnova `main` `8cf04d5`).
**Ažuriranje AUT-07-3 (4.12.2026):** Frontend kontrole i testovi u redovima T14, T15, T24 i T25 spojeni su u [main](https://github.com/owlCoder/security-lab/tree/main/frontend/src/labs) kroz [PR #358](https://github.com/owlCoder/security-lab/pull/358), merge commitom `39c9a207` (Ferjuc). Provere i ograničenja opisani su u [frontend dokumentaciji](frontend.md). Stvarna nastavnička prijava sa MFA, preview, PUT 204 i pražnjenje forme potvrđeni su 4.12.2026. uz LabVisibility skladište u memoriji. PostgreSQL i odgovarajući audit zapis ostaju zajedničke provere.
**Završno ažuriranje (5.12.2026):** stanja redova su usklađena sa `main`-om (svi navedeni PR-ovi su spojeni). Nalazi nezavisnog bezbednosnog pregleda i odluka za svaki su u odeljku [Nalazi bezbednosnog pregleda](#nalazi-bezbednosnog-pregleda-5122026).
**Stanja:** `Urađeno` (kod i testovi su na `main`), `U PR-u` (kod i testovi postoje u otvorenom PR-u, ali još nisu spojeni), `U izradi` (kod i testovi postoje lokalno, ali PR još nije otvoren), `Delimično` (implementiran je samo deo kontrole ili nisu potvrđeni svi potrebni scenariji), `Plan KT2` (kontrola je planirana, ali implementacija ili testovi još nisu završeni).
**Postupak:** kao na vežbi 4: imovina → tok i granica → scenario → bezbednosni zahtev → kontrola → test → dokaz, kroz četiri pitanja: Na čemu radimo? Šta može poći po zlu? Šta ćemo preduzeti? Da li je dovoljno?

## Cilj

AUT-04: klijent nikad ne dobija tačne odgovore laboratorije, ni kroz API, ni kroz grešku, log, audit ili keš.
AUT-07: nastavnik pre objave vidi tačno ono što će student videti, a niko drugi ne vidi nacrt.

## 1. Na čemu radimo?

### Imovina

Uticaj je ocena imovine na skali 1–5 i ne zavisi od pojedinačne pretnje.

| ID | Imovina | Vlasnik | Svojstvo koje štitimo | Uticaj | Životni ciklus |
|---|---|---|---|---|---|
| A1 | Evaluator ključ (tačni odgovori, tabela `lab_evaluator_key`) | nastavnik kursa (sadržaj), tim 6 (čuvanje i pristup) | poverljivost: čitaju ga samo evaluator i nastavnik kursa, samo na serveru; integritet: menja ga samo nastavnik kursa dok je nacrt | 5 | unos u nacrtu → čuvanje u odvojenoj tabeli → čitanje evaluatora → zamrznut posle objave → arhiva |
| A2 | Javni sadržaj laboratorije (naslov, cilj, zadaci, ponuđeni odgovori) | nastavnik kursa, AUT-01/AUT-06 (nacrt) | vidi ga samo upisan student kad je laboratorija objavljena | 2 | nacrt → pregled → objava → arhiva |
| A3 | Nacrt laboratorije | nastavnik kursa | vidi ga samo nastavnik kursa, kroz pregled; ranije otkrivanje daje studentu prednost | 3 | pravljenje kod AUT-01 → pregled → objava |
| A4 | Stanje objave (nacrt, objavljena, arhivirana) | AUT-01/AUT-06 i REV (vlasnik), tim 6 (primena) | integritet: menja se samo po stanju koje javlja vlasnik objave | 4 | `Draft` → `Published` → `Archived` |
| A5 | Audit zapisi (`lab.visibility.accessed`) | tim 12 (skladište), tim 6 (sadržaj zapisa) | poreklo i integritet: akter i vreme sa servera; poverljivost: bez odgovora i sadržaja | 3 | nastaje pri radnji → samo dodavanje → pregled za nastavnika (AUD-06) |
| A6 | Identitet i članstvo na kursu | IDN (sesija), ACC (članstvo) | dolaze iz serverske sesije i ACC modula, nikad iz zahteva | 4 | prijava → sesija → odjava ili opoziv; upis na kurs → uklanjanje |

### Tokovi podataka

| ID | Tok | Imovina | Prelazi granicu |
|---|---|---|---|
| F1 | Student → `GET /api/labs/{id}/student-view` → javna polja | A2, A6 | G1 |
| F2 | Nastavnik → `GET /api/labs/{id}/preview` → javna polja nacrta | A3, A6 | G1 |
| F3 | Nastavnik → `PUT /api/labs/{id}/evaluator-key` → `lab_evaluator_key` (KT2) | A1, A6 | G1, G3 |
| F4 | `lab_evaluator_key` → `EvaluatorKeyReader` → evaluator | A1 | G3, G4 |
| F5 | Use case → odluka o pristupu, sesija i članstvo (tim 3, IDN, ACC) | A6 | G2 |
| F6 | AUT-01/AUT-06 i REV → stanje objave | A4 | G2 |
| F7 | Use case → trajni audit (tim 12) | A5 | G2 |
| F8 | Use case → `lab_public_content` / `lab_public_task` | A2, A3 | G3 |

### Granice poverenja

Za svaku granicu: koja pretpostavka na njoj prestaje da važi i koja kontrola je zamenjuje.

| ID | Granica | Pretpostavka koja tu ne važi | Kontrola koja je zamenjuje |
|---|---|---|---|
| G1 | Browser → API | Da je zahtev poslao onaj za koga se predstavlja, da mu ID iz rute pripada i da telo sadrži samo ono što šalje naš ekran | Identitet samo iz serverske sesije; svaka radnja ide kroz odluku o pristupu nad konkretnom laboratorijom; odgovor sadrži samo javna polja; odbijeno i nepostojeće daju isti `404` |
| G2 | Naš modul → moduli drugih timova | Da je drugi modul uvek dostupan i da šalje samo ono što ugovor kaže | Ispad nikad ne znači dozvolu (odbijanje); ugovor objave nosi samo stanje; nepoznata laboratorija → `null`, ništa se ne menja; neuspeh audita ne menja odluku i diže alarm |
| G3 | Aplikacija → baza | Da svaki upit ide samo kroz ispravan kod i nikad ne spoji javne podatke sa ključem | Odvojene tabele bez veze između javnih redova i ključa; javni reader po tipu ne može da vrati ključ; KT2: test nad pravim SQL-om |
| G4 | Server → evaluator | Da ključ traži samo evaluator | Ključ izlazi samo kroz `EvaluatorKeyReader`, posle odluke o pristupu; ID evaluatora nije GUID, a korisnički ID iz sesije uvek jeste; ključ nema HTTP endpoint za čitanje |

```mermaid
flowchart LR
    subgraph B["G1: browser (nepouzdano)"]
        S["Student"]
        N["Nastavnik"]
    end

    subgraph SRV["Server (Platform.Api + Platform.LabVisibility)"]
        SV["GET /student-view"]
        PV["GET /preview"]
        KW["PUT /evaluator-key (KT2)"]
        UC["Use case-ovi + odluka o pristupu"]
        RD["EvaluatorKeyReader"]
        EV["Evaluator (u procesu, G4)"]
    end

    subgraph DB["G3: baza"]
        PUB[("lab_public_content / lab_public_task")]
        KEY[("lab_evaluator_key")]
    end

    subgraph EXT["G2: drugi timovi"]
        ACC["Access, IDN, ACC"]
        REV["AUT-01/AUT-06, REV (stanje objave)"]
        AUD["AUD (trajni audit)"]
    end

    S -->|"F1: sesija"| SV
    N -->|"F2: sesija"| PV
    N -->|"F3: ključ, samo upis"| KW
    SV --> UC
    PV --> UC
    KW --> UC
    UC -->|"F5: subjekat, radnja, resurs"| ACC
    REV -->|"F6: samo stanje"| UC
    UC -->|"F8: javni sadržaj"| PUB
    KW -.->|"F3: ključ, posle dozvole"| KEY
    KEY -.->|"F4: ključ, posle dozvole"| RD
    RD -.-> EV
    UC -->|"F7: radnja, laboratorija, akter, ishod"| AUD
    SV -->|"samo javna polja"| S
    PV -->|"samo javna polja"| N
```

Isprekidane linije su jedini putevi ključa. Nijedna ne ide ka browseru: odgovor na `student-view` i `preview` pravi `StudentViewProjector` od javnog sadržaja, a upis ključa vraća `204` bez tela.

## 2. Šta može poći po zlu? 3. Šta ćemo preduzeti?

Kolona „Zahtev“ je bezbednosni zahtev iz specifikacije koji kontrola ispunjava.

### AUT-04: odgovori nikad ne stižu do klijenta

| # | Tok | Imovina | Pretnja / zloupotreba | Zahtev | Kontrola | Automatski test | Dokaz | Stanje | Vlasnik |
|---|---|---|---|---|---|---|---|---|---|
| T1 | F1 | A1 | Student dobije tačne odgovore u JSON-u studentskog prikaza | AUT-04 | `StudentLabView` sadrži samo javna polja; projekcija iz `LabPublicContent`, koji nema ključ | `StudentView_Reflection_ContainsOnlyApprovedPublicProperties`, `StudentView_JsonContainsOnlyPublicData`, `EnrolledStudent_GetsOnlyPublicFields` | NUnit, CI | Urađeno | Gajić, Stojanović |
| T2 | F1, F2 | A1 | Programer greškom poveže kontroler sa skladištem ključa | AUT-04 | Arhitekturni test: nijedan kontroler ne zavisi od `IEvaluatorKeyStore` ni `EvaluatorKeyReader` | `NoController_DependsOnKeyStoreOrReader` | NUnit, CI | Urađeno | Kovačević |
| T3 | F8 | A1 | Upit za javni sadržaj pročita ili spoji tabelu ključa | AUT-04 | Odvojene tabele; javni redovi nemaju kolonu ni navigaciju ka ključu; `ILabPublicContentReader` ne može da nosi ključ | `PublicTable_HasNoAnswerColumn`, `PublicRows_HaveNoNavigationToEvaluatorKey`, `AnswerColumn_ExistsOnlyInEvaluatorKeyTable`, `PublicContentReaderContract_CannotCarryKey`, `EfReader_ReturnsPublicContent_WithoutAnswer` | NUnit, CI | Urađeno | Antonić |
| T4 | F8 | A1 | Isto kao T3, ali na pravom PostgreSQL-u (InMemory ne pokazuje stvarni SQL) | AUT-04 | Test hvata SQL javnog reader-a i proverava da ne pominje `lab_evaluator_key`; oba endpointa nad bazom | `ReaderSql_NeverTouchesEvaluatorKeyTable`, `KeyStoreSql_DoesTouchEvaluatorKeyTable` (kontrola), `Database_AnswerColumnExistsOnlyInEvaluatorKeyTable`, `StudentView_OverPostgres_ReturnsLabWithoutAnswer`, `Preview_OverPostgres_TeacherSeesDraftWithoutAnswer` | NUnit nad PostgreSQL-om u CI-ju (`scripts/test-labvisibility-postgres.ps1`, 0 preskočenih) | Urađeno (#245) | Antonić |
| T5 | F4 | A1 | Student, nastavnik drugog kursa, korisnik van kursa, blokiran nastavnik ili anoniman korisnik čita ključ | AUT-04, ACC-05 | `EvaluatorKeyPolicy` (`lab.key.read`): samo evaluator i aktivan nastavnik kursa; odbijanje vraća `null` bez razloga | `EnrolledStudent_IsDenied`, `TeacherOfAnotherCourse_IsDenied`, `UserOutsideCourse_IsDenied`, `BlockedTeacher_IsDenied`, `Anonymous_IsDenied` | NUnit, CI | Urađeno | Kovačević |
| T6 | interno | A1 | Odgovor procuri kroz `ToString`, log ili poruku izuzetka | AUD-03 | `EvaluatorKey`, `SaveEvaluatorKeyCommand` i `EvaluatorKeyAnswerInput` ne ispisuju odgovore; log nosi samo radnju, laboratoriju, aktera i ishod | `ToString_DoesNotExposeAnswers`, `Command_ToString_NeverContainsAnswer`, `AllowedRead_IsAuditedWithoutAnswer` | NUnit, CI | Urađeno | Gajić, Kovačević |
| T7 | F7 | A1 | Odgovor završi u trajnom auditu drugog tima | AUD-03 | Zapis `lab.visibility.accessed` ima samo `action` (jedna od radnji iz `LabVisibilityActions.Audited`), `laboratoryId` i fiksni `reasonCode`; tekst iz koda se nikad ne kopira; AUD katalog odbija sve ostalo | `RecordedAudit_NeverContainsAnswer`, `Mapping_MatchesAuditCatalog`, `UnexpectedOutcome_IsFailureWithFixedCode_AndNeverCopied`, `UnknownAction_IsNotWritten_AndAlarmHidesIt`, `KeyReads_AreStoredWithActorActionAndCorrelation_WithoutKeyContent` | NUnit; PostgreSQL test u CI-ju (`scripts/audit/test-postgres.ps1`) | Urađeno (#226) | Kovačević |
| T8 | F7 | A5 | Akter u auditu je lažiran ili pogrešno pripisan | AUD-01 | Akter je subjekat iz sesije: `User`, `Service` (evaluator) ili `Anonymous`; nikad ID iz zahteva | `TeacherReadsKey_RecordsSuccessWithUserActor`, `EvaluatorReadsKey_IsRecordedAsServiceActor`, `AnonymousReadsKey_IsRecordedWithAnonymousActor`, `KeyReads_AreStoredWithActorActionAndCorrelation_WithoutKeyContent` | NUnit, PostgreSQL | Urađeno (#226) | Kovačević |
| T9 | F7 | A5 | Zapis se tiho izgubi ili ispad AUD modula promeni odluku | AUD-01 | Odluka se ne menja (odbijanje ostaje odbijanje), diže se alarm `LabVisibilityAuditLost` bez sadržaja; upis ima sopstveni rok od 1 s, pa spor ili zaglavljen AUD ne zaustavlja odluku | `AuditUnavailable_KeepsDecisionAndRaisesAlarmWithoutAnswer`, `StudentReadsKey_IsDeniedAndRecordedAsDenied`, `HangingAudit_TimesOut_KeepsDecisionAndRaisesAlarm`, `CancelledClient_StillRecords` | NUnit | Urađeno (#226) | Kovačević |
| T10 | F3 | A1 | Student ili nastavnik drugog kursa upiše ključ i tako menja ocene | AUT-04, ACC-05 | `EvaluatorKeyWritePolicy` dopušta `lab.key.write` aktivnom nastavniku tog kursa dok su lokalni zapis i stanje kod izvora objave `Draft` | `EnrolledStudent_IsDeniedKeyWrite`, `SaveEvaluatorKey_IsResolvable_AndDeniesStudent`, `KeyWrite_OnDraft_ChecksTeachersCourse`, `SaveEvaluatorKey_TeacherSavesDraftKey`, `SaveEvaluatorKey_BlockedCourseTeacher_CannotReplaceDraftKey`, `MissingSession_Returns401WithoutCallingUseCase`, `InvalidSession_Returns401WithoutCallingUseCase`, `MissingCsrfToken_Returns403` | NUnit (#235), HTTP testovi AUT-04-5 | Urađeno (#235, #346) | Gajić, Stojanović |
| T11 | F3 | A1 | Ključ se promeni posle objave, pa se već predati radovi ocenjuju drugačije | AUT-04 | Za objavljenu ili arhiviranu laboratoriju nastavnik sa pravom pregleda dobija `Published`. Prethodno sačuvani ključ ostaje isti. Istovremena objava i upis obrađeni su u T27. | `SaveEvaluatorKey_AfterPublication_PreservesOriginalKey`, `SaveEvaluatorKey_ClosedLab_ProtectsStateAndKey`, `MapsOutcomeWithoutExposingAnswers` (HTTP `409`, `lab.published`, `Cache-Control: no-store`, bez odgovora) | NUnit (#235), HTTP test AUT-04-5 | Urađeno (#235, #346) | Gajić, Stojanović |
| T12 | F3 | A1 | Neispravan ključ prođe, ili poruka o grešci vrati poslat odgovor | AUT-04 | Domen zahteva tačno jedan važeći odgovor po zadatku. `SaveEvaluatorKey` validira zahtev pre čuvanja i za grešku vraća `Invalid` sa kodom iz `SaveEvaluatorKeyErrors`. | `CreateKey_UnknownTaskId_IsRejected`, `CreateKey_DuplicateAnswer_IsRejected`, `CreateKey_IncompleteKey_IsRejected`, `SaveEvaluatorKey_InvalidInput_PreservesPreviousKey`, `Answer_OverLengthLimit_IsRejectedWithoutEchoingValue`, `MapsOutcomeWithoutExposingAnswers`, `MissingAnswers_Returns400WithoutCallingUseCase`, `InvalidJson_Returns400WithoutCallingUseCase` | NUnit (#235), HTTP testovi AUT-04-5 | Urađeno (#235, #346) | Gajić, Stojanović |
| T13 | F3 | A1 | Odgovor na upis vrati ključ ili ga browser ili proxy sačuva u kešu | AUT-04 | `PUT /evaluator-key` vraća `204` bez tela; `Cache-Control: no-store` | `MapsOutcomeWithoutExposingAnswers`, `MissingSession_Returns401WithoutCallingUseCase`, `InvalidJson_Returns400WithoutCallingUseCase` | NUnit, HTTP i integracioni testovi AUT-04-5 | Urađeno (#346) | Stojanović |
| T14 | F1 | A2 | Napadač razlikuje „zabranjeno“ od „ne postoji“ i tako nabraja laboratorije | AUT-04 | Isti `404` i isto telo za odbijen i nepostojeći zahtev na serveru; frontend normalizuje `403` i `404` u istu poruku. `401` vodi na prijavu. | `Forbidden_And_Missing_LookTheSame`, `EnrolledStudent_RequestingMissingLab_GetsNotFound`, `UserOutsideCourse_GetsNotFound`; Vitest „jednako prikazuje odbijen i nepostojeći resurs“, „za status %i vraća istu poruku o nedostupnosti“ | NUnit; Vitest lokalno za KT2 dopunu | Urađeno; frontend dopuna na main-u (#358) | Stojanović, Cvetojević, Ferjuc |
| T15 | F1, F2 | A6 | Klijent pošalje lažan identitet (zaglavlje, razvojni nalog u produkciji) | IDN, ACC-05 | Ulazna radnja je vezana za sesiju; serverski razvojni identitet ograničen je na Development. Frontend prikazuje birač i šalje `X-Stub-User` samo uz `DEV` i `MODE=mock`; van mock režima čeka proveru prijave. | `EntryAction_IsSessionBound_AndLabActionsUseRealPolicies`, `InvalidSession_GetsUnauthorized`, `RequestWithoutIdentity_GetsUnauthorized`; Vitest „izostavlja razvojni identitet za DEV=$dev, MODE=$mode“, „van mock režima bez prijave ne učitava laboratoriju“, „ne prikazuje razvojni birač u režimu $mode“ | NUnit; Vitest lokalno za KT2 dopunu | Urađeno; frontend dopuna na main-u (#358) | Stojanović, Ferjuc |
| T16 | F5 | A6 | Razvojni stub članstva radi van testova ili opozvano članstvo i dalje omogućava pristup | ACC-05 | `AccCourseMembership` koristi ACC-02 `IMembershipReader` van Development/Testing okruženja; prihvata samo aktivnog studenta ili nastavnika za traženog korisnika i kurs. Članstvo se proverava pri svakom zahtevu; greška čitača znači odbijanje. Identitet dolazi iz validirane sesije | `Membership_MapsToLabRole`, `Environment_ChoosesMembershipSource`, `Production_KeyAccessFollowsAcc02Membership`, `Production_IgnoresInMemoryMembership`, `MembershipReturnedForWrongUser_IsDenied`, `MembershipReturnedForWrongCourse_IsDenied`, `MembershipLossOrAccFailure_DeniesAccess`, `InvalidSession_Returns401WithoutCallingUseCase` | NUnit, HTTP testovi | Urađeno (#318, #346); integracija sa stvarnom ACC bazom nije potvrđena | Kovačević, Stojanović |
| T17 | F5 | A1 | Nepoznata laboratorija ili neregistrovana radnja dobije podrazumevanu dozvolu | ACC-05 | Podrazumevano odbijanje kod tima 3; dupla registracija radnje ruši pokretanje | `UnknownLab_IsDeniedForEveryAction`, `UnregisteredLabAction_IsDeniedAsUnknown`, `RegisteringTwice_FailsAtStartup` | NUnit, CI | Urađeno | Kovačević |
| T27 | F3, F6 | A1 | Trka: nastavnik upisuje ključ u istom trenutku kad se laboratorija objavljuje, pa se ključ promeni posle objave | AUT-04 | Provera stanja i upis ključa u istoj transakciji, uz proveru verzije reda stanja; objava menja stanje samo uslovno (`UPDATE … WHERE state = očekivano`, `ILabPublicationStateStore`), pa dve istovremene promene ne mogu obe da prođu, a izgubljena trka vraća `state_changed` | `StateStore_ChangesOnlyFromExpectedState`, `Store_SaveForPublishedLab_ReturnsStateChangedAndKeepsOldKey`, `SaveEvaluatorKeyStateRaceTests`; paralelno nad PostgreSQL-om (`LabVisibilityPostgresConcurrencyTests`): `Publication_WaitsForKeyWrite_ThenPublishes`, `KeyWrite_WaitsForPublication_ThenRefusesAndKeepsKeyThatPublicationSaw`, `SimultaneousPublicationAndKeyWrite_AlwaysEndConsistent` (10 pokušaja) | NUnit nad PostgreSQL-om u CI-ju | Urađeno (uslovna promena stanja #274, `FOR UPDATE` #443, paralelni test #473) | Antonić, Gajić, Cvetojević |
| T28 | F5 | A1, A3 | Ispad Access, IDN ili ACC modula (izuzetak, timeout) se pretvori u dozvolu | ACC-05 | `AccCourseMembership` pri grešci ACC čitača vraća `CourseRole.None` (odbijanje), osim pri otkazivanju zahteva, kada prosleđuje `OperationCanceledException`. Nepoznato ili neaktivno članstvo takođe se odbija. Access middleware podrazumevano odbija pristup pri grešci odlučivanja | `AccCourseMembershipTests` (greška ACC čitača i neaktivno članstvo); `AccCourseMembershipHttpTests.MembershipLossOrAccFailure_DeniesAccess` (4 HTTP slučaja, uključujući ispad ACC za studentski prikaz i nastavnički pregled) | NUnit, HTTP test (4/4 nova testa prošla u Dockeru) | Delimično (ispad ACC testiran kroz HTTP; posebni scenariji ispada IDN/Access modula i upisa ključa još nisu testirani) | Stojanović |
| T29 | F4 | A1 | Korisnik se predstavi kao evaluator i dobije ključ | AUT-04 | Politika priznaje samo tačan ID `system:evaluator`; korisnički ID iz sesije je uvek GUID i ne može da bude jednak njemu | `EvaluatorIdVariant_IsDenied`, `BlockedEvaluator_IsDenied`, `EvaluatorId_IsNeverAValidUserId` | NUnit, CI | Urađeno | Kovačević |
| T30 | F3 | A1 | Upis novog ključa padne posle brisanja starog, ili se sadržaj nove laboratorije upiše a ključ ne, pa laboratorija ostane bez ključa ili sa pola ključa i radovi se pogrešno ocene | AUT-04 | `EfEvaluatorKeyStore.SaveAsync`: brisanje starog i upis novog ključa u jednoj transakciji; nova laboratorija: sadržaj i ključ u istom `SaveChanges` (`AddLabWithKey`); nepotpun ključ iz baze se odbija pri čitanju; nedostupna baza pri upisu daje `storage.unavailable` i API `503`; greška pre potvrde ostavlja stari ključ, a prekid tokom potvrde ima nepoznat ishod i rešava se ponovljenim upisom celog ključa (ADR-004) | `LabVisibilityStorageFailureTests`, `Store_FailedSave_ReturnsStorageUnavailable_RollsBackAndKeepsOldKey`, `NewLab_KeyFails_NothingIsSaved`, `NewLab_ContentAndKeyAreSavedTogether`, `Store_IncompleteKeyInDatabase_IsRejected`, `EfKeyStore_RejectsIncompleteKeyFromDatabase` | NUnit nad PostgreSQL-om u CI-ju | Urađeno (#245) | Antonić |

### AUT-07: pregled pre objave

| # | Tok | Imovina | Pretnja / zloupotreba | Zahtev | Kontrola | Automatski test | Dokaz | Stanje | Vlasnik |
|---|---|---|---|---|---|---|---|---|---|
| T18 | F2 | A3 | Student ili nastavnik drugog kursa otvori pregled nacrta | AUT-07 | `lab.preview`: samo nastavnik kursa; student za nacrt dobija `404` | `NotCourseTeacher_Gets404`, `EnrolledStudent_RequestingDraft_GetsNotFound`, `WithoutIdentity_Gets401` | NUnit, HTTP test | Urađeno | Cvetojević |
| T19 | F2 | A1 | Pregled pokaže odgovore, jer nastavnik „sme da ih vidi“ | AUT-04, AUT-07 | Pregled koristi isti `StudentViewProjector` kao student i ne zavisi od ključa | `PreviewJson_ContainsNoAnswer`, `PreviewStudentView_DoesNotDependOnEvaluatorKey` | NUnit | Urađeno | Cvetojević |
| T20 | F2 | A3 | Pregled se razlikuje od onoga što student zaista dobije, pa nastavnik objavi pogrešno | AUT-07 | Isti projektor za pregled i studentski prikaz; test jednakosti posle objave | `PreviewView_EqualsStudentViewOfSameContentAfterPublish`, `PreviewOfDraft_EqualsStudentViewAfterPublish_AndArchiveHidesLabFromStudent` (pregled nacrta, pa objava kroz `ApplyLabPublication`, pa studentski prikaz preko HTTP-a) | NUnit, HTTP test | Urađeno (#274) | Cvetojević |
| T21 | F6 | A4 | Objavi se laboratorija bez potpunog ključa | AUT-07 | `ApplyLabPublication`: nacrt → objavljena samo ako skup zadataka sa odgovorom tačno odgovara zadacima laboratorije (`IEvaluatorKeyCoverage` vraća samo ID-jeve zadataka, nikad odgovore; zadatak je pokriven samo ako odgovor u bazi nije prazan i nije duži od 4.096 znakova, provera je u SQL-u); inače `Rejected` sa kodom `key_incomplete`, laboratorija ostaje nacrt, pokušaj ide u audit (`lab.publication.publish`) | `DraftWithoutKey_IsRejected_StaysDraft_AndIsAudited`, `DraftWhoseKeyMissesNewTask_IsRejected`, `DraftWithCompleteKey_PublishedBySource_BecomesPublished_AndIsAudited`, `PublicationResultAndAudit_NeverContainAnswer`; nad PostgreSQL-om `Coverage_CountsOnlyRowsWithUsableAnswer`, `Publication_WithEmptyAnswerInDatabase_IsRejected_AndStaysDraft` | NUnit, PostgreSQL | Urađeno (#274; upotrebljiv odgovor #555) | Cvetojević |
| T22 | F1 | A2 | Arhivirana laboratorija ostane vidljiva studentu | AUT-07 | Objavljena → arhivirana kroz `ApplyLabPublication` (audit `lab.publication.archive`); student dobija isti `404`, nastavnik i dalje ima pregled | `Published_ArchivedBySource_BecomesArchived_AndIsAudited`, `PreviewOfDraft_EqualsStudentViewAfterPublish_AndArchiveHidesLabFromStudent` | NUnit, HTTP test | Urađeno (#274) | Cvetojević |
| T23 | F6 | A4 | Susedni tim javi lažno ili nepoznato stanje, ili kroz objavu pošalje odgovore | AUT-07 | Ugovor `ILabPublicationSource` nosi samo stanje; nepoznata laboratorija → `null`, ništa se ne menja; ključ se nikad ne čuva u nacrtu | `PublicationStub_ReturnsNullForUnknownLab`, `PublicationStub_ReturnsStateForDemoLabs`, `LabUnknownToPublicationSource_NothingChanges`, `InvalidTransition_IsRejected_AndStateIsKept` (arhivirana → objavljena, objavljena → nacrt, nacrt → arhivirana: odbijeno, `invalid_transition`, audit) | NUnit; ugovor u `docs/contracts/LabVisibility-KT2.md` | Urađeno (stub, #274); pravi adapter čeka REV/LAB (#418) | Cvetojević |
| T24 | F3 | A1 | Ekran za unos ključa prikaže postojeći ključ ili ga ponovi u grešci | AUT-04 | Forma šalje samo `PUT`, bez čitanja postojećeg ključa; polja se prazne posle uspeha i odgovora 401/403/404/409; greške upisa koriste fiksne poruke bez poslatih odgovora i detalja servera. Zatvaranje forme uklanja unos. | Vitest „počinje prazna, šalje samo PUT i briše odgovor posle uspeha“, „greška 400 ne prikazuje poslati odgovor ni detalje servera“, „greška %i ne vraća poslati odgovor ni detalje servera“, „za status $status briše odgovor i obaveštava ekran“, „promena laboratorije uklanja prethodni odgovor“ | Vitest lokalno: `EvaluatorKeyForm.test.tsx`, `api.test.ts`; rezultati u `frontend.md` | Urađeno (#358, main) | Ferjuc |
| T25 | F1, F2, F3 | A1 | Student vidi dugme ili stranicu za unos ključa | AUT-04 | Dugme i forma prikazuju se tek nakon dozvoljenog preview odgovora za `Draft`; studentski prikaz ih ne sadrži. Van mock režima neprijavljen korisnik ide na prijavu. Server mora nezavisno da proveri svaki upis (T10); UI kontrola nije zamena za autorizaciju. | Vitest „odbijenom studentu ne prikazuje formu ni dugme za ključ“, „korisnik %s ne dobija nastavničku formu“, „prikazuje $label i odgovarajuću dostupnost unosa“, „ne prikazuje formu za stanje %s“; povezani tok u `LabFlow.test.tsx` proverava studentski prikaz bez dugmeta i odgovora posle simulirane objave | Vitest lokalno: `LabPages.test.tsx`, `EvaluatorKeyForm.test.tsx`, `LabFlow.test.tsx`; rezultati u `frontend.md` | Urađeno (#358, main) | Ferjuc |
| T26 | F2 | A1 | Browser ili proxy sačuva odgovor pregleda | AUT-04 | `Cache-Control: no-store` na svakom odgovoru | `EveryResponse_IsNotCached` | NUnit, HTTP test | Urađeno | Cvetojević |
| T31 | F2, F5 | A3 | Blokiran ili arhiviran nastavnik kursa, čija sesija još važi, otvori pregled nacrta | AUT-07, ACC-05 | IDN ne daje sesiju neaktivnom nalogu (`401`); ako sesija još važi, `LabCaller` čita trenutni status naloga, a `IAccessDecision` odbija neaktivan nalog → isti `404` kao za zabranjeno | `InactiveCourseTeacher_WithStillValidSession_Gets404` (blokiran i arhiviran nastavnik) | NUnit, HTTP test | Urađeno (#274) | Cvetojević |

## 4. Da li je dovoljno?

### Procena rizika

Pravilo iz vežbe 4 (`ThreatRiskCalculator`): **rizik = verovatnoća (1–5) × uticaj imovine (1–5) × 2 ako tok prelazi granicu poverenja**. Scenario sa rizikom **24 ili više** mora da ima kontrolu (tretman). „Posle“ je procena verovatnoće kada kontrola radi; uticaj imovine se ne menja. Za `Plan KT2` redove „posle“ važi tek kad se kartica spoji.

| # | Uticaj | Verovatnoća pre | Granica (×2) | Rizik pre | Tretman (≥ 24) | Verovatnoća posle | Rizik posle | Preostali rizik |
|---|---|---|---|---|---|---|---|---|
| T1 | 5 | 4 | da | 40 | da | 1 | 10 | novo polje u modelu mora proći test refleksije |
| T2 | 5 | 3 | da | 30 | da | 1 | 10 | test pokriva samo kontrolere u `Platform.Api` |
| T3 | 5 | 3 | da | 30 | da | 1 | 10 | potvrđeno nad modelom, ne nad stvarnim SQL-om (T4) |
| T4 | 5 | 3 | da | 30 | da | 1 | 10 | administrator baze i dalje vidi tabelu ključa |
| T5 | 5 | 4 | da | 40 | da | 1 | 10 | zavisi od tačnosti članstva (T16, T28) |
| T6 | 5 | 3 | ne | 15 | ne, tretirano zbog AUD-03 | 1 | 5 | logovi drugih modula nisu pod našom kontrolom |
| T7 | 5 | 3 | da | 30 | da | 1 | 10 | — |
| T8 | 3 | 3 | da | 18 | ne, tretirano zbog AUD-01 | 1 | 6 | — |
| T9 | 3 | 3 | da | 18 | ne, tretirano | 3 | 18 | alarm otkriva gubitak zapisa, ali ga ne sprečava |
| T10 | 5 | 4 | da | 40 | da | 1 | 10 | provera nastavnika kursa i stanja nacrta u #235; HTTP testovi u AUT-04-5 |
| T11 | 5 | 3 | da | 30 | da | 1 | 10 | vidi T27 |
| T12 | 5 | 3 | da | 30 | da | 1 | 10 | — |
| T13 | 5 | 2 | da | 20 | ne, tretirano | 1 | 10 | — |
| T14 | 2 | 4 | da | 16 | ne, tretirano | 1 | 4 | vreme odgovora može da se razlikuje |
| T15 | 4 | 4 | da | 32 | da | 1 | 8 | — |
| T16 | 4 | 4 | da | 32 | da | 1 | 8 | asistent nema ulogu dok se ne definiše drugačije (#299) |
| T17 | 5 | 2 | da | 20 | ne, tretirano | 1 | 10 | — |
| T18 | 3 | 4 | da | 24 | da | 1 | 6 | — |
| T19 | 5 | 3 | da | 30 | da | 1 | 10 | — |
| T20 | 3 | 2 | da | 12 | ne, tretirano | 1 | 6 | — |
| T21 | 4 | 3 | da | 24 | da | 1 | 8 | provera ključa i promena stanja nisu u istoj transakciji (T27) |
| T22 | 2 | 3 | da | 12 | ne, tretirano | 1 | 4 | — |
| T23 | 4 | 3 | da | 24 | da | 2 | 16 | do pravog adaptera stanje dolazi iz stub-a |
| T24 | 5 | 3 | da | 30 | da | 1 | 10 | stvarni PUT 204 i pražnjenje forme potvrđeni ručno, i nad PostgreSQL-om sa audit zapisom bez odgovora ([dokaz testova](test-evidence.md#ručne-provere)) |
| T25 | 5 | 2 | da | 20 | ne, tretirano | 1 | 10 | skrivena forma ne sprečava ručni HTTP zahtev; neophodna je serverska kontrola T10 |
| T26 | 5 | 2 | da | 20 | ne, tretirano | 1 | 10 | — |
| T27 | 5 | 3 | da | 30 | da | 1 | 10 | InMemory skladište (lokalni demo bez baze) nema garanciju za istovremene operacije; dokaz je PostgreSQL test |
| T28 | 5 | 3 | da | 30 | da | 1 | 10 | — |
| T29 | 5 | 2 | da | 20 | ne, tretirano | 1 | 10 | — |
| T30 | 5 | 2 | da | 20 | ne, tretirano | 1 | 10 | — |
| T31 | 3 | 2 | da | 12 | ne, tretirano | 1 | 6 | zavisi od toga da je status naloga iz IDN-a tačan u trenutku zahteva |

Najveći rizik pre kontrole (40) imaju T1, T5 i T10, odnosno izlazak, čitanje i upis evaluator ključa. Sva tri imaju kontrolu na serveru i negativan test. Posle kontrola nijedan scenario ne prelazi prag 24. Najviši preostali rizik imaju T9 (18) i T23 (16): kod njih kontrola otkriva problem ili zavisi od stub-a, ali ga ne sprečava.

### Preostali rizici koje prihvatamo

- **ACC članstvo (T16):** Produkcija koristi ACC-02 `IMembershipReader`, dok Development i Testing koriste InMemory članstvo. Neaktivno, nepoznato ili nedostupno članstvo se odbija (fail-closed). Integracija sa stvarnom ACC bazom još nije potvrđena ovim HTTP testovima.
- **Asistent na kursu nema ulogu** u LabVisibility (`None`) dok se ne definiše drugačije (#299, T16).
- **Upis ključa i audit nisu u istoj transakciji** (nalaz B06). Svesno prihvaćen kompromis (ADR-002): ključ se sačuva i kada zapis ne uspe, a gubitak otkriva alarm (T9). Potpun trag bi tražio lokalni outbox u istoj transakciji i naknadno slanje u AUD.
- **Uspešan studentski prikaz nije u trajnom auditu**, samo u aplikacionom logu (dogovor sa timom 12, D6). Odbijanja i greške jesu.
- **Stanje objave dolazi iz stub-a** dok se ne napravi adapter (T23, nalaz B01). REV je u #418 opisao izvor stanja, ali gotov čitač ni događaj ne postoje. `ApplyLabPublication` postoji i testiran je, ali ga van testova ništa ne poziva, pa arhiviranje u REV/LAB modulu ne sakriva lokalno objavljenu laboratoriju. Popravka: adapter po `LabId` i reviziji (#405) i integracioni test arhiviranje → `404` za studenta.
- **Evaluator EVAL tima nije povezan.** Ključ čita samo `EvaluatorKeyReader` u istom procesu; drugi put do ključa ne postoji.
- **Administrator baze** može da pročita tabelu ključa, a lokalno uputstvo koristi bootstrap nalog i za aplikaciju (nalaz B04). Odvojena migraciona i izvršna uloga, uloga bez prava na `lab_evaluator_key` i zaštita rezervnih kopija su opcioni deo AUT-04-6. Običan hash ne pomaže kod malog skupa ponuđenih odgovora; za dump bi trebalo šifrovanje ključem van baze.
- **Isti `404`** za odbijeno i nepostojeće ne znači i isto vreme odgovora. Jednako vreme odgovora ne tvrdimo.
- **Skladište u memoriji van Development-a** (nalaz B02). Bez connection string-a modul bira memoriju u svakom okruženju, bez T27 garancije i sa gubitkom podataka pri restartu. Produkcijska konfiguracija mora imati `ConnectionStrings:LabVisibility`. Pad pri pokretanju nismo uveli jer bar 8 test klasa drugih timova diže aplikaciju u Production bez naše konekcije.
- **Dva nastavnika istog kursa mogu jedan drugom prepisati ključ** (nalaz E01). PostgreSQL zaključavanje ispravno serijalizuje upise, ali drugi upis zameni prvi bez upozorenja. Popravka je verzija ključa (`ETag`/`If-Match`), što menja API ugovor i formu.
- **Baza ne ograničava sadržaj odgovora i stanja** (deo nalaza B03 i B08). Aplikacija odbija prazan, predug i nekanonski podatak pri čitanju i objavi (T21, #554, #555), ali `CHECK` ograničenja u bazi traže novu migraciju.
- **Posle `401` ekran može da vrati korisnika sa prijave** (nalaz F01). Server je pristup već odbio; problem je samo zastarelo stanje prijave u React-u. Popravka traži integracioni test sa pravim ruterom.
- **Zaključani preduslovi i tekst zadatka** (nalaz E02). Student može videti zadatke laboratorije čiji preduslov nije ispunio. Da li zaključavanje treba da sakrije i tekst ili samo zabrani rad odlučuje LAB-06 (tim 8).
- **Zaglavlja za uokviravanje** (nalaz F04). `frame-ancestors` / `X-Frame-Options` za stranicu sa formom ključa zavise od produkcijskog hosta, koji nije u repozitorijumu.

### Nalazi bezbednosnog pregleda (5.12.2026)

Nezavisan pregled koda (`main` `dbdf759b`) nije potvrdio nijedan put kojim student dobija evaluator ključ. Sitni nalazi u našem kodu su ispravljeni, svaki u posebnom PR-u sa testom. Nalazi koji traže druge timove, promenu API ugovora ili migraciju su upisani kao preostali rizik iznad.

| Nalaz | Ozbiljnost | Šta | Odluka | PR | Test |
|---|---|---|---|---|---|
| B01 | Medium | Arhiviranje u REV/LAB ne stiže do lokalnog stanja (stub) | preostali rizik (T23) | — | — |
| B02 | Medium | Bez konekcije i van Development-a bira se memorija | preostali rizik | — | — |
| B03 | Medium | Objava je brojala red ključa i kad odgovor nije upotrebljiv | **ispravljeno** (bez `CHECK` u bazi) | #555 | `LabVisibilityPostgresCoverageTests` (4) |
| B04 | Medium | Aplikacija koristi bootstrap nalog; odgovori čitljivi u bazi | preostali rizik (AUT-04-6) | — | — |
| E01 | Medium | Dva nastavnika tiho prepisuju ključ | preostali rizik | — | — |
| B05 | Low | Studentski prikaz bez `no-store` | **ispravljeno** | #567 | `EnrolledStudent_GetsOnlyPublicFields`, `EnrolledStudent_RequestingMissingLab_GetsNotFound` |
| B06 | Low | Upis može ostati bez trajnog audita | prihvaćen kompromis (ADR-002, T9) | — | — |
| B07 | Low | Telo upisa ključa bez ograničenja veličine | **ispravljeno**: telo najviše 4 MiB pre deserializacije, inače `413`; broj odgovora se ne ograničava posebno, jer domen nema najveći broj zadataka | #569 | `EvaluatorKeyPut_HasFourMiBRequestSizeLimit`, `OversizedRequest_RealKestrel_Returns413WithoutCallingUseCase`, `LargeValidCyrillicKey_RealKestrel_ReachesUseCase` |
| B08 | Low | Stanje „1“ iz baze se čitalo kao `Published` | **ispravljeno**: samo `Draft`, `Published`, `Archived` | #554 | `EfReader_NonCanonicalState_ReturnsNullAndRaisesAlarm`, `StudentView_OverPostgres_NumericStateIsNotFound` |
| B09 | Low | JSON serijalizacija internog ključa nosi odgovore | **ispravljeno**: `[JsonIgnore]` na odgovorima u domenu i redu baze | #563 | `EvaluatorKeyJson_OmitsAnswersFromDomainObjectsAndDatabaseRow` |
| B10 | Info | Demo seed je logovao poruku greške baze | **ispravljeno**: loguje se samo tip greške (T6) | #552 | `LabVisibilityDependencyTests` |
| F01 | Low | Posle `401` ekran može da vrati sa prijave | preostali rizik | — | — |
| F02 | Low | Frontend je čuvao i polja koja ne poznaje | **ispravljeno**: kopiraju se samo javna polja | #562 | Vitest „kopira samo javna polja, bez evaluator podataka i deljenih referenci“ |
| F03 | Low | Forma ključa za `taskId` kao `constructor` | **ispravljeno** | #556 | Vitest „bezbedno obrađuje taskId %s, odbija nepotpun unos i prazni polja posle upisa“ |
| F04 | Info | Zaglavlja za uokviravanje zavise od hosta | preostali rizik | — | — |
| E02 | Info | Zaključani preduslovi i tekst zadatka | pitanje za LAB-06 (tim 8) | — | — |

## Održavanje modela

Model se menja kad dobijemo novi ulaz, integraciju, način čuvanja ili privilegovanu radnju.

1. U PR-u svoje kartice pronađi redove u kojima piše tvoje ime u koloni „Vlasnik“.
2. Umesto _upisuje …_ stavi tačno ime testa, a stanje promeni u `U PR-u`. Posle spajanja PR-a promeni ga u `Urađeno`.
3. Nova pretnja dobija sledeći broj (T30, T31…), red u obe tabele i, ako uvodi novi tok, oznaku na DFD-u. Kontrola bez automatskog testa se ne upisuje kao `Urađeno`.
4. Ako promena menja tok ili granicu, ažuriraj tabele tokova i granica i DFD.