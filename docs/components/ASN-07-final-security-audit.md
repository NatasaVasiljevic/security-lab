# ASN-02 / ASN-07 — završni tehnički i bezbednosni pregled (Tim 16)

**Pregledao:** Dimitrije Pešić (PR 126/2022), ASN-07 bezbednosni, negativni i integracioni testovi
**Datum:** 05.12.2026. (drugi pregled istog dana; prvi je bio na reviziji `eb1445c3`, v. odeljak 13); dopunjeno 06.12.2026. posle spajanja #584
**Revizija:** `6833f18d` na grani `feature/ASN-02-ASN-07` (posle PR-ova #571, #583 i #584). Prema istoj grani su otvoreni PR-ovi #585 (lista nad modulom kurseva i članstvima), #586 (naziv vežbe) i #590 (dokumentacija KT2, ovaj dokument). Dokaz koji postoji samo u otvorenom PR-u označen je brojem PR-a.

Ovaj dokument ne zamenjuje [KT1/KT2 pregled](ASN-02-ASN-07-KT1-KT2.md) niti dokumente pojedinačnih delova ([model](ASN-07-prerequisite-model.md), [provera pri startu](ASN-07-start-check.md), [prikaz „zaključano“](ASN-07-locked-view.md), [API nastavnika](ASN-07-teacher-prerequisites-api.md), [test celog toka](ASN-07-full-flow.md), [ASN-02 filtriranje](ASN-02-filtering.md), [ASN-02 frontend](ASN-02-frontend.md)). Sažima šta je provereno, šta nije i ko je vlasnik preostalog posla.

Oznake statusa: **IMPLEMENTED**, **TESTED**, **PARTIAL**, **BLOCKED**, **OPEN** (potvrđen nalaz koji nije ispravljen), **PENDING TEAM DECISION**. Težina: **CRITICAL / HIGH / MEDIUM / LOW / INFORMATIONAL**. Vrsta nalaza: potvrđena ranjivost, integracioni jaz, jaz u pokrivenosti testovima, defekt dokumentacije, arhitektonski kompromis.

## 1. Obim i metod

- Kod: `Platform.AssignmentOverview` (ASN-02 servis i zaključavanje, ASN-07 gate i `GuardedStartAttemptService`), `Platform.AssignmentPrerequisites` (model, `CompletionPolicy`, katalog, PostgreSQL skladište, migracija), `Platform.Api` (`MyAssignmentsEndpoints`, `MyAssignmentsModule`, `AssignmentPrerequisiteEndpoints`, `PrerequisiteManagement*`, `AssignmentCommandsModule`), uz čitanje koda tima 13 (`AssignmentLookupService`, `VisibleAssignmentsService`) i tima 15 (`AssignmentAttemptsController`, `StartAttemptService`, `IAttemptStore`, `IDeadlineExtensionStore`). Kod drugih timova nije menjan.
- Dokazi: automatski testovi izvršeni 05. i 06.12.2026. (odeljak 6) i probni HTTP testovi koji su postojali samo u izolovanim kopijama van repozitorijuma (otkaz baze i izvora ishoda, uloge, CSRF), nad revizijama `6b9adfdd`, `12f12be9` (kod PR-a #584, sadrži #583), `6a2f9dba` i `6833f18d` (posle spajanja #584; stablo identično `12f12be9`).
- Nije pregledano: frontend testovi (nisu ponovo izvršeni), produkcioni adapteri drugih timova (ne postoje), sadržaj CI logova (traže prijavu; korišćen je status provera).

## 2. Arhitektura i granice poverenja

- **Klijent → API:** student šalje samo ID dodele u ruti; nastavnik ID kursa u ruti i ID-jeve dodela u telu. Identitet se uzima isključivo iz serverske sesije (`IIdentityContext`, `IAccessSubjectProvider`). Sve tri rute prolaze kroz centralni Access pre endpointa: `assignment.list.visible`, `assignment.attempt.start` i `assignment.prerequisite.manage` (resurs `course` iz rute). Izmene traže CSRF token.
- **ASN-02 lista:** članstva (`IStudentCourseReader`), dodele (`IAssignmentRepository`), vidljivost grupa (`VisibleAssignmentsService`, tim 13), individualni rok (`IDeadlineExtensionStore`; u Developmentu `DevelopmentDeadlineExtensionStore` iz #571), zaključanost (`IAssignmentLockService`). Van Developmenta `Unavailable*` servisi → `503`.
- **ASN-07 pokretanje:** `POST /api/assignments/{id}/attempts` (`AssignmentAttemptsController`, tim 15) → `GuardedStartAttemptService` (registrovan u `AddMyAssignments`, #571 `51189b35`) → dodela → `IStartAttemptAuthorization` (`EnrollmentStartAttemptAuthorization`, centralna članstva) → vidljivost (`AssignmentLookupService`) → `AssignmentPrerequisiteGate` (`IAssignmentPrerequisiteStore`, `IAttemptOutcomeReader`, `CompletionPolicy`) → filtriranje ID-jeva kroz `IMyAssignmentsService` → `StartAttemptService` → `IAttemptStore` (u Developmentu `DevelopmentAttemptStore` u memoriji, van njega `UnavailableAttemptStore`). Van Developmenta je gate `UnavailablePrerequisiteGate` → `503`.
- **API nastavnika (#583):** `GET`, `POST` i `DELETE /api/courses/{courseId}/assignment-prerequisites`; samo aktivni nastavnik kursa iz rute (`PrerequisiteManagementPolicy`, `IMembershipReader`); katalog proverava da su obe dodele sa tog kursa; isto skladište kao lista i start. Van Developmenta `UnavailablePrerequisiteManagement` → `503`.
- **Baza:** šema `assignment_prerequisites`; upis veze je transakcija sa `pg_advisory_xact_lock` po kursu. `AddMyAssignments` poziva `AddAssignmentPrerequisites` samo u Developmentu uz `AssignmentPrerequisites:UseDatabase=true` (#564), a pri pokretanju primenjuje migraciju i razvojne preduslove; inače je skladište u memoriji. Van Developmenta skladište nije povezano.
- **Izuzeci:** rute ASN-02/ASN-07 (`/api/me/assignments`, `/api/assignments/{id}/attempts`, `/api/courses/{id}/assignment-prerequisites`) imaju obrađivač izuzetaka (`UseUnhandledExceptionResponse`, `UseExceptionHandler` u `Program.cs`); rute drugih timova zadržavaju svoje rukovanje. Neuhvaćen izuzetak na tim rutama u svakom okruženju daje `503 service_unavailable` samo sa correlation ID-jem, bez tipa, poruke i stack trace-a (R-1, R-3 rešeni). Lista vraća `503` sama; start i dalje hvata `InvalidOperationException` i vraća `409 assignment_unavailable` (R-2).

## 3. ASN-02 — funkcionalni nalazi

| # | Zahtev | Dokaz | Status |
|---|---|---|---|
| 1 | Samo dodele kurseva na kojima je student aktivan | `Student_SeesAssignmentsFromOwnCourses`, `Student_DoesNotSeeAssignmentFromOtherCourse`, `ForeignAssignment_IsFilteredEvenIfRepositoryReturnsIt`, HTTP `EnrolledStudent_GetsOnlyAssignmentsOfOwnCourses` | TESTED (Development podaci; izvor nad modulom kurseva tima 21 je u PR-u #585) |
| 2 | Grupne dodele samo članovima grupe; bez provere grupa ništa grupno | `Groups_StudentSeesOwnGroup_NotOtherGroup`, `Groups_WithoutVisibilityCheck_GroupAssignmentsAreHidden`, HTTP `GroupAssignment_OfOtherGroup_IsAbsentFromHttpResponse` | TESTED |
| 3 | Arhivirane dodele se ne prikazuju; bez duplikata | `ArchivedAssignment_IsNotShown`, `Availability_ArchivedAssignment_IsNotInList`, `DuplicateAssignment_IsShownOnlyOnce` | TESTED |
| 4 | Granice roka i početka dostupnosti, individualni rok | `Availability_AtExactDeadlineMoment_IsStillAvailable`, `Availability_AtExactAvailableFromMoment_IsAvailable`, `Availability_AtExactIndividualDeadline_IsStillAvailable`, `OtherStudentsExtension_DoesNotApply` | TESTED (servis) |
| 5 | Zaključane dodele označene na serveru | `MissingPrerequisite_LocksAssignment_AndNamesIt`, HTTP `Response_MarksAssignmentWithUnfinishedPrerequisiteAsLocked`, `RealPrerequisiteStore_LockedAssignmentIsLocked_AndHiddenPrerequisiteIsNotListed` (prava baza) | TESTED |
| 6 | U `missingAssignmentIds` samo vidljivi ID-jevi | `HiddenPrerequisite_LocksButIsNotRevealed`, HTTP test sa pravom bazom iz tačke 5 | TESTED |
| 7 | Nedostupne zavisnosti liste → fail-closed | `OutsideDevelopment_*`, `ServiceException_GivesControlled503_WithoutLeakingDetails`, `PrerequisiteDatabaseUnreachable_Returns503_WithoutDataOrErrorDetails`, `OutcomeReaderThrows_Returns503_WithoutDataOrErrorDetails`, `RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails` | TESTED |
| 8 | Bez internih izuzetaka i osetljivih ID-jeva u odgovoru liste | isti testovi proveravaju odsustvo `Exception`, stack trace-a, imena interfejsa, hosta i ID-jeva | TESTED |
| 9 | Autentifikacija i autorizacija | `NoSessionCookie_Returns401_AndServiceIsNotCalled`, `SessionWithPendingMfa_Returns401_*`, `UnknownOrRevokedSession_Returns401_*`, `ClientCannotChooseTheStudent_SessionAlwaysWins`, `Login_List_Logout_RevokedSessionIsRejected` (prava sesija, Testcontainers) | TESTED |
| 10 | Statusni kodovi `200/401/503` | testovi iz tačaka 7 i 9; `CorrelationIdInBody_MatchesResponseHeader` | TESTED |
| 11 | Lista ne pravi pokušaje | lista ne zavisi od `IAttemptStore` ni od `StartAttemptService` (pregled koda) | potvrđeno pregledom koda |
| 12 | Development i ostala okruženja razdvojena | `MyAssignmentsModule`: razvojni podaci samo u Developmentu, inače `Unavailable*`; `OutsideDevelopment_FailsClosed_InsteadOfReturningInventedData` | TESTED; produkcioni izvori ne postoje (PARTIAL) |

**F-01 (HIGH, dostupnost) — REŠEN:** posle spajanja sa `main` lista je uvek vraćala `503`, jer je `UnavailableDeadlineExtensionStore` bio registrovan u svim okruženjima. PR #571 (`f5b633bc`) u Developmentu registruje `DevelopmentDeadlineExtensionStore` (čitanje: nema produženja, važi opšti rok; upis produženja: `503`), a van Developmenta zadržava `UnavailableDeadlineExtensionStore`. Lista zato radi u Developmentu i bez pravog skladišta rokova; trajno skladište rokova je zasebno, otvoreno ograničenje (F-04). Regresioni test `RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails` i dalje važi i prolazi: sam zamenjuje registrovano skladište nedostupnim i očekuje `503` bez detalja.

## 4. ASN-07 — bezbednosna svojstva

| Svojstvo | Šta je provereno | Status |
|---|---|---|
| **S1** Jedinstveno odbijanje | Nepostojeća, skrivena (grupa ili upis) i nedozvoljena dodela daju isti `403 access_denied`, bez ID-ja dodele, kursa, grupe i preduslova. Servis: `Start_NonexistentHiddenAndUnauthorizedAssignments_GiveIdenticalDenial`; HTTP: `ForeignCourseAndUnknownAssignment_GetSame403` (isto telo), `NotEnrolled_LockedAssignment_Gets403_NotPrerequisiteNotMet`. Skrivena grupna dodela kroz HTTP nije posebno testirana (isti put u kodu, servisni P1 testovi). | IMPLEMENTED, TESTED (servis i HTTP) |
| **S2** Autorizacija pre preduslova | Pri svakom odbijanju skladište preduslova, čitač ishoda, ASN-02 lista i `StartAttemptService` imaju 0 poziva i pokušaj se ne pravi. | TESTED |
| **S3** Skriveni preduslovi | Ceo skup odlučuje o zaključanosti; prikazuju se samo ID-jevi iz studentove liste. HTTP `409 prerequisite_not_met` sadrži samo kod (`LockedAssignment_BodyHasOnlyTheCode`). | TESTED (servis i HTTP) |
| **S4** Fail-closed | Izuzetak zavisnosti nikad ne otključava dodelu i ne pravi pokušaj (servis: P4-T01…T11; probni HTTP testovi: 0 pokušaja). HTTP: `503` bez detalja za listu, API nastavnika i neočekivan izuzetak na startu (`DependencyFailureHttpTests`); `InvalidOperationException` na startu daje `409` (R-2). | TESTED; R-2 **OPEN** |
| **S5** Integritet baze | Duplikat, samoreferenca (CHECK), ciklus, istovremeni upisi (2 i 3 pisca), poništavanje odbijenog upisa, oslobađanje zaključavanja, trajnost, migracija na praznoj i postojećoj bazi, izolacija po kursu. | TESTED (prava baza, 99/99) |
| **S6** Limit i idempotentnost pokušaja | U Developmentu `DevelopmentAttemptStore` (memorija, pod zaključavanjem): isti `Idempotency-Key` daje isti pokušaj, iznad `MaxAttempts` `409 attempt_limit_reached` (`UnlockedAssignment_Returns201_AndSameKeyReturnsSameAttempt`, `AboveMaxAttempts_Returns409AttemptLimit_AndCreatesNothing`). Atomičnost u pravom skladištu nije proverena: ono ne postoji na grani (nacrt PR-a #581 tima 15 prema `main` nije spojen). | Development TESTED; produkcija BLOCKED |
| **S7** Javna ruta | `POST /api/assignments/{id}/attempts` ide kroz `GuardedStartAttemptService` (#571, `51189b35`); `StartAttemptService` se ne poziva direktno ni sa jedne rute. Zaključano → `409 prerequisite_not_met`, 0 pokušaja; otključano → `201`. | IMPLEMENTED, TESTED (HTTP) |
| **S8** Upravljanje preduslovima | Samo aktivni nastavnik kursa iz rute; student, nastavnik drugog kursa i zahtev bez sesije se odbijaju (`403`/`401`) bez upisa; autor veze iz sesije; obe dodele moraju biti sa kursa iz rute; samoreferenca, ciklus i duplikat odbijeni; brisanje samo veze tog kursa (`404` za tuđu); `POST` bez CSRF tokena odbijen. Probni testovi dodatno: suspendovan nastavnik, asistent i greška čitača članstava → `403`; `DELETE` bez CSRF tokena → `403 csrf_invalid`, veza ostaje. | IMPLEMENTED, TESTED (HTTP, 16 testova) |
| **S9** Odgovor pri otkazu zavisnosti | Lista i API nastavnika: `503` bez detalja (TESTED). Start: `503` bez detalja za `TimeoutException` i ostale neuhvaćene izuzetke (TESTED), `409 assignment_unavailable` za `InvalidOperationException` iz zavisnosti (R-2). | R-1, R-3 TESTED; R-2 **OPEN** |

Potvrđena ranjivost iz prvog pregleda, različit kod za nepostojeću i nedozvoljenu dodelu (P1b, nalaz Kristine Pavlović), ispravljena je u `eb1445c3`. Nalazi R-1, R-2 i R-3 tiču se obrade grešaka: nijedan ne omogućava pokretanje zaključane dodele, pravljenje pokušaja ni izmenu preduslova bez prava. R-1 i R-3 su rešeni obrađivačem; R-2 je otvoren.

## 5. Matrica pretnja – kontrola – test

Brojevi u koloni „Dokaz“ su izvršenja od 05.12.2026. (odeljak 6). „Grana“ je `6833f18d` (posle spajanja #584). T-28 označava test celog toka iz #584, koji je sada na grani.

| Pretnja | Kontrola | Test | Dokaz | Status |
|---|---|---|---|---|
| Pogađanje ID-ja otkrije postojanje dodele pri pokretanju | isti `403 access_denied` | servis: `Start_NonexistentHiddenAndUnauthorizedAssignments_GiveIdenticalDenial`, `Start_WhenAssignmentNotFound_ReturnsAccessDenied`; HTTP: `ForeignCourseAndUnknownAssignment_GetSame403` | 83/83, 8/8 (grana) | TESTED |
| Student van grupe/kursa sazna preduslove | vidljivost i autorizacija pre gate-a | P1-T01…T07 (`GuardedStartSecurityTests`); HTTP: `NotEnrolled_LockedAssignment_Gets403_NotPrerequisiteNotMet` | 83/83, 8/8 | TESTED |
| Odgovor otkrije skrivene preduslove | filtriranje kroz ASN-02 listu; `409` samo sa kodom | P2-T01…T06, `HiddenPrerequisite_LocksButIsNotRevealed`; HTTP: `RealPrerequisiteStore_LockedAssignmentIsLocked_AndHiddenPrerequisiteIsNotListed`, `LockedAssignment_BodyHasOnlyTheCode` | 83/83, 75/75, 8/8 | TESTED |
| **P3:** student direktnim HTTP pozivom pokrene zaključanu dodelu | `GuardedStartAttemptService` i gate preduslova na javnoj ruti | HTTP: `AssignmentStartPrerequisiteHttpTests.LockedAssignment_Returns409PrerequisiteNotMet_AndCreatesNoAttempt`; T-28: `PrerequisiteFullFlowTests.TeacherSetsPrerequisite_StudentIsLocked_CompletesRequired_AndAssignmentUnlocks` | nastavnik kroz HTTP doda preduslov (`201`); lista pokaže zavisnu dodelu kao zaključanu; direktan start → `409 prerequisite_not_met`, 0 pokušaja zavisne dodele; student uspešno završi preduslov; lista pokaže otključano; start → `201`, tačno 1 pokušaj. 8/8 (`AssignmentStartPrerequisiteHttpTests`), 8/8 (`PrerequisiteFullFlowTests`), grana `6833f18d` | IMPLEMENTED, spojeno i TESTED (HTTP, Development). Testne zamene: `ISessionManager`, `IAccountStatusReader`, `IAntiforgery` (CSRF) i `IAttemptOutcomeReader` (`InMemoryAttemptOutcomeReader`); preduslovi i pokušaji su u razvojnim skladištima u memoriji. Pokušaj se zaista pokreće kroz HTTP, ali ATT/EVAL i trajno skladište pokušaja nisu integrisani, pa ovo **nije** dokaz produkcionog toka |
| Tuđi, neuspešan ili neocenjen pokušaj otključa | `CompletionPolicy` po studentu | servis: `AttemptOfAnotherStudent_DoesNotUnlock`, `Start_WhenOtherStudentCompletedPrerequisite_StillLocked`, `SubmittedButNotEvaluatedPrerequisite_StaysLocked`; HTTP (T-28): `OtherStudentPassedRequired_AssignmentStaysLocked`, `RequiredNotPassed_AssignmentStaysLocked_AndStartIsRejected` | 99/99, 83/83; 8/8 | TESTED |
| Student, nastavnik drugog kursa ili zahtev bez sesije menja ili briše preduslove | Access `assignment.prerequisite.manage` (aktivni nastavnik kursa iz rute); autor iz sesije; brisanje samo veze kursa iz rute; CSRF | `Student_IsDenied_AndNothingIsStored`, `TeacherOfAnotherCourse_IsDenied_AndNothingIsStored`, `WithoutSession_Returns401_AndNothingIsStored`, `Teacher_AuthorIsTakenFromSession`, `Remove_LinkOfAnotherCourse_ReturnsNotFound_AndLinkStays`, `Add_WithoutCsrfToken_IsRejected_AndNothingIsStored`; T-28: `StudentCannotRemovePrerequisite_AssignmentStaysLocked` | 16/16, 8/8 | TESTED |
| Veza sa drugog kursa, samoreferenca, ciklus ili duplikat | katalog i skladište, CHECK i PK | `PrerequisiteFromAnotherCourse_IsRejected`, `AssignmentCannotDependOnItself`, `Cycle_IsRejected`, `Duplicate_IsRejected`; `PostgresStoreIntegrationTests` | 16/16, 99/99 | TESTED |
| Otkaz zavisnosti liste vrati podatke ili otključa | nepovezan servis: `OverviewResult.Unavailable` → `503`; izuzetak zavisnosti se ne hvata u listi ni u `AssignmentLockService`, nego ga obrađivač rute daje kao `503` bez detalja | `PrerequisiteDatabaseUnreachable_Returns503_WithoutDataOrErrorDetails`, `OutcomeReaderThrows_Returns503_WithoutDataOrErrorDetails`, `ServiceException_GivesControlled503_WithoutLeakingDetails`, `RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails`, P4-T09/T09b (greška izlazi iz servisa, ishodi se ne čitaju) | 88/88 | TESTED |
| Otkaz zavisnosti pri startu otključa ili napravi pokušaj | izuzetak se ne pretvara u otključavanje; `StartAttemptService` se ne poziva | servis: P4-T01…T11, `Start_WhenAssignmentRepositoryThrows_PropagatesError_AndTouchesNothingElse`; HTTP: samo probni testovi (0 pokušaja) | 83/83 | TESTED (servis); HTTP PARTIAL |
| Otkaz infrastrukture otkrije interne detalje ili se prikaže kao poslovni konflikt | kontrolisan `503` bez detalja | lista: testovi iz prethodnog reda; start i API nastavnika: `DependencyFailureHttpTests` (`Platform.MyAssignments.Tests`, 4: `GET`, `POST`, `DELETE` uz nedostupno skladište; start uz `TimeoutException` izvora ishoda, 0 pokušaja) | lista 75/75; `DependencyFailureHttpTests` 4/4 HTTP (bez obrađivača 0/4) i 9/9 provera da obrađivač važi samo za rute ASN-02/ASN-07 | lista, API nastavnika i R-1 TESTED; R-2 **OPEN** |
| Otkazivanje se pretvori u odbijanje ili ostavi delimičan upis | `OperationCanceledException` se ne hvata; transakcija se poništi | P1-T07, P4-T08/T08b, `LockStatuses_WhenCancelled_PropagatesCancellation`, `Add_WhenCancelledWhileWaitingForCourseLock_*` | 83/83, 99/99 | TESTED |
| Ciklus ili duplikat u grafu pri istovremenim izmenama | transakcija + zaključavanje kursa | `ConcurrentOppositeLinks_*`, `ConcurrentSameLink_*`, `ConcurrentTriangle_NeverStoresACycle` | 99/99 (prava baza) | TESTED |
| Nedostupna baza izgleda kao „nema preduslova“ | izuzetak umesto prazne liste | `Read_WhenDatabaseUnreachable_ThrowsInsteadOfReturningNoPrerequisites` | 99/99 | TESTED |
| Klijent izabere studenta | identitet iz sesije | `ClientCannotChooseTheStudent_SessionAlwaysWins` | 75/75 | TESTED |
| Prekoračen limit ili dupli pokušaj pri istovremenom startu | atomično `IAttemptStore` (tim 15) | Development: `UnlockedAssignment_Returns201_AndSameKeyReturnsSameAttempt`, `AboveMaxAttempts_Returns409AttemptLimit_AndCreatesNothing` | 8/8 (razvojno skladište) | produkcija BLOCKED |

Kvalitet testova: imena odgovaraju proverama; negativni testovi proveravaju i odsustvo sporednih efekata (broj pokušaja, broj poziva skladišta i čitača, upis veze). HTTP testovi koriste pravi pipeline (korelacija, sesija, centralni Access, endpoint ili kontroler, katalog, skladište). Zamenjeni su: `ISessionManager` i `IAccountStatusReader` (testna sesija), `IAntiforgery` (statičan CSRF token koji nije vezan za sesiju), u nekim testovima `IAuditWriter` i sat, a u testu celog toka i `IAttemptOutcomeReader` (`InMemoryAttemptOutcomeReader`, jer ATT/EVAL ne postoji). Autentifikacija i Access nisu isključeni. PostgreSQL testovi koriste jednokratne Testcontainers kontejnere.

## 6. Izvršeni testovi (05.12.2026.)

| Skup | Grana `6833f18d` (posle #584) | Grana `6a2f9dba` (pre #584) | #590 `8361b50a` (izolovano; zasnovano na `6b9adfdd`, bez #583 i #584) | Spoj `6a2f9dba` + #584–#586 (izolovana kopija) |
|---|---|---|---|---|
| `Platform.Api` build | 0 grešaka, 0 upozorenja | 0 grešaka, 0 upozorenja | uspešan (kroz testove) | uspešan (kroz testove) |
| `Platform.MyAssignments.Tests` | 75/75 | 67/67 | 51/51 | 81/81 |
| └ `AssignmentPrerequisiteEndpointsTests` (T-20, #583) | 16/16 | 16/16 | ne postoji | — |
| └ `PrerequisiteFullFlowTests` (T-28, #584) | 8/8 | ne postoji | ne postoji | — |
| `Platform.AssignmentOverview.Tests` | 83/83 | 83/83 | 83/83 | 83/83 |
| `Platform.AssignmentPrerequisites.Tests` (Testcontainers) | 99/99, 0 preskočeno | 99/99 | 99/99 | — |
| `Platform.Tests` (filter `Assignments`) | 278/278 | 278/278 | — | — |
| └ `AssignmentStartPrerequisiteHttpTests` | 8/8 | 8/8 | — | — |
| `Platform.Access.Tests` | 861 prošlo, 2 preskočena (ceo backend na istom stablu) | 861 prošlo, 2 preskočena | 861 prošlo, 2 preskočena | — |
| Ceo backend (`SecurityLab.slnx`, Release) | 7274 prošlo, 0 neuspešnih, 348 preskočenih (izvršeno na `12f12be9`, stablo identično `6833f18d`) | — | 7250 prošlo, 0 neuspešnih, 348 preskočenih | — |

Preskočeni testovi u celom backendu nisu ASN-02/ASN-07 testovi. Razlika od 24 testa između kolona celog backenda su 16 testova T-20 i 8 testova T-28, kojih nema na grani #590.

Pripremljeni regresioni testovi za R-1, R-2 i R-3 izvršeni su na kopijama grane `6a2f9dba` i `6833f18d`: oba puta 0 od 8 prolazi, što potvrđuje nalaze (`AssignmentStartDependencyFailureHttpTests`: `409` umesto `503` za R-2, `500` sa stack trace-om za R-1; `AssignmentPrerequisiteEndpointsFailureTests`: `500` sa `Npgsql`, `127.0.0.1:<port>` i stack trace-om za `GET`, `POST` i `DELETE`). Za R-1 i R-3 na granu su dodati `DependencyFailureHttpTests` (4); sa obrađivačem prolaze 4/4, a kad se obrađivač isključi padaju 4/4. Test za R-2 nije dodat dok vlasnik ne ispravi kod, jer bi oborio CI.

## 7. CI

Stanje GitHub Actions 05.12.2026. u 23:20 UTC, očitano preko GitHub API-ja (check runs i anotacije):

| PR | Revizija | backend | frontend | REV-05 domain and persistence |
|---|---|---|---|---|
| #535 (timska grana → `main`; CI gradi spoj sa `main`) | `6833f18d` | **neuspešan** (prevođenje) | uspešan | **neuspešan** (prevođenje) |
| #584 (test celog toka, pre spajanja; CI prema timskoj grani) | `12f12be9` | uspešan | uspešan | uspešan |
| #590 (ova dokumentacija, pre ove dopune) | `8361b50a` | uspešan | uspešan | uspešan |

Pad za #535 nije posledica ASN-07 koda ni #584: stablo `6833f18d` je identično `12f12be9`, čiji CI prolazi, a lokalno svi paketi prolaze (odeljak 6). Na `main` je spojen #575 (tim 15, ASN-06 Result pattern), koji menja `IDeadlineExtensionStore.SaveAsync` da vraća `DeadlineSaveOutcome`; spoj timske grane sa `main` se zato ne prevodi, jer `DevelopmentDeadlineExtensionStore` (#571) i `FakeDeadlineExtensionStore` (`Platform.AssignmentOverview.Tests/Support/Fakes.cs`) imaju stari potpis (anotacije CI-ja); isti potpis ima i zamena u `MyAssignmentsDeadlineStoreUnavailableHttpTests`. Nalaz F-12. CI za `pull_request` prema timskoj grani (#590, #585, #586) ne gradi spoj sa `main`, pa ga ovo ne pogađa. Pripremljeni regresioni testovi za R-1–R-3 namerno nisu deo grane, pa ne utiču na CI.

## 8. Nalazi i njihovo stanje

| ID | Težina | Vrsta | Komponenta | Opis i dokaz | Stanje | Vlasnik |
|---|---|---|---|---|---|---|
| P1b | MEDIUM | potvrđena ranjivost | `GuardedStartAttemptService` | različit kod za nepostojeću i nedozvoljenu dodelu otkrivao je postojanje dodele | REŠENO (`eb1445c3`) | Tim 16 (Kristina, Dimitrije) |
| F-01 | HIGH (dostupnost) | integracioni jaz | ASN-02 lista ↔ `IDeadlineExtensionStore` | posle spajanja sa `main` lista je uvek vraćala `503` | REŠENO u #571 (`f5b633bc`); trajno skladište rokova i dalje ne postoji (F-04) | tim 15 i Strahinja (#571) |
| F-02 | HIGH | integracioni jaz | javna start ruta | ruta je zvala `StartAttemptService` direktno, mimo ASN-07 | REŠENO u #571 (`51189b35`); HTTP: `AssignmentStartPrerequisiteHttpTests`, `PrerequisiteFullFlowTests` (T-28, #584), oba na grani | tim 15 i Strahinja (#571) |
| R-2 (= F-03) | MEDIUM | integracioni jaz, potvrđen | `AssignmentAttemptsController`, `catch (InvalidOperationException)` | Nedostupna PostgreSQL baza preduslova (EF/Npgsql izuzetak) i `InvalidOperationException` iz izvora ishoda daju `409 assignment_unavailable`, isti kod kao istekla dodela, umesto `503`. Reprodukovano dva puta probnim HTTP testom (`6b9adfdd`, `12f12be9`) i pripremljenim regresionim testom (`6a2f9dba` i `6833f18d`). Pokušaj se ne pravi i nema curenja; problem je što se otkaz zavisnosti prikazuje (i beleži u audit) kao poslovna odluka. Danas se javlja samo u Developmentu (van njega je gate `Unavailable`), a postaje aktivno kada se povežu prava skladišta. | **OPEN** | tim 15 (član 5, kontroleri) / Strahinja |
| R-1 | LOW | potvrđen nalaz (otkrivanje informacija) | `AssignmentAttemptsController`, nedostaje opšti `catch` ili obrađivač | `TimeoutException` iz izvora ishoda daje `500 text/plain` sa tipom izuzetka i stack trace-om u Developmentu. Pokušaj se ne pravi. Odgovor u Productionu nije proveren (taj put se tamo danas ne izvršava). Očekivano: `503` bez detalja. | **RESOLVED**: obrađivač (`UseUnhandledExceptionResponse`) daje `503` bez detalja u svakom okruženju; `DependencyFailureHttpTests`. Odbijanje se ne upisuje u audit kao `StorageUnavailable` (samo log). | tim 16 |
| R-3 | LOW (samo Development) | potvrđen nalaz (otkrivanje informacija) | API nastavnika (T-20, #583): `AssignmentPrerequisiteEndpoints`, `PrerequisiteManagementService` | Kada skladište preduslova nije dostupno, `GET`, `POST` i `DELETE` daju `500 text/plain` sa `Npgsql` izuzetkom, internim hostom i portom baze i stack trace-om; `TimeoutException` i `InvalidOperationException` iz skladišta takođe daju `500`. Nema neovlašćene ni delimične izmene (upis ne uspeva). Suprotno je dokumentaciji API-ja („`503` bez podataka“, „bez izuzetaka“). Van Developmenta skladište nije povezano (`503`). Postaje MEDIUM ako se skladište poveže u produkciji bez ispravke. | **RESOLVED**: obrađivač daje `503 service_unavailable` bez detalja za `GET`, `POST` i `DELETE`; `DependencyFailureHttpTests` (3). | autor PR-a #583 (T-20) |
| F-04 | MEDIUM | integracioni jaz | `IAttemptStore`, `IDeadlineExtensionStore` | samo razvojna skladišta u memoriji; atomičnost limita, istovremeni startovi i trajni rokovi nisu provereni; nacrt #581 (tim 15, prema `main`) nije spojen | OPEN (BLOCKED) | tim 15, član 1 |
| F-05 | MEDIUM | integracioni jaz | `IAttemptOutcomeReader`, produkcioni izvori | PostgreSQL skladište preduslova se registruje i migrira samo u Developmentu (#564); ATT/EVAL čitač ne postoji; van Developmenta lista, start i API nastavnika vraćaju `503` | PARTIAL (BLOCKED) | ATT/EVAL (vlasnik nije dodeljen), Jovan Budiša |
| F-06 | LOW | jaz u pokrivenosti (CI) | `PostgresStoreIntegrationTests` | testovi su se preskakali bez `ConnectionStrings__Assignments` | REŠENO u #564 (Testcontainers, 99/99, 0 preskočeno) | Jovan Budiša |
| F-07 | LOW | jaz u pokrivenosti | `GuardedStartAttemptService` | pad repozitorijuma dodela nije imao test | REŠENO (P4-T11) | Tim 16 |
| F-08 | LOW | defekt dokumentacije | KT dokument, `ASN-07-start-check.md` | zastarele tvrdnje | REŠENO u ovom pregledu (#590) | Tim 16 |
| F-09 | INFORMATIONAL | arhitektonski kompromis | P2 filtriranje | svako odbijanje zbog preduslova učitava celu ASN-02 listu | prihvaćeno | Tim 16 |
| F-10 | INFORMATIONAL | politika domena | `CompletionPolicy`, pravilo O7 | neurađen arhiviran preduslov trajno zaključava zavisnu dodelu dok nastavnik ne ukloni vezu; student ne vidi koji preduslov fali | O7 potvrđen kao namera (Jovan Budiša); upozorenje nastavniku (ASN-13) nije implementirano | Jovan Budiša |
| F-11 | LOW | jaz u auditu | API nastavnika | uspešna izmena preduslova ide samo u log, ne u centralni audit (odbijanja idu kroz Access) | OPEN (poznato ograničenje #583) | autor PR-a #583 |
| F-12 | MEDIUM (CI, integracija) | integracioni jaz | ugovor `IDeadlineExtensionStore` | posle #575 na `main` (`SaveAsync` vraća `DeadlineSaveOutcome`) spoj timske grane sa `main` se ne prevodi; CI za #535 pada (odeljak 7) | OPEN; blokira spajanje timske grane u `main`, ne ASN-07 testove na grani | sinhronizacija `main` u timsku granu; prilagođavanje: `DevelopmentDeadlineExtensionStore` (Strahinja, #571), `FakeDeadlineExtensionStore` (Danica), `MyAssignmentsDeadlineStoreUnavailableHttpTests` (Dimitrije) |

## 9. Preostale integracione zavisnosti

1. `503` za otkaz zavisnosti na start ruti: suziti `catch (InvalidOperationException)` na poslovne poruke `StartAttemptService`, tako da ostale greške stignu do obrađivača (R-2; tim 15, član 5 / Strahinja).
2. Audit `StorageUnavailable` za odbijanja koja završe u obrađivaču (start i API nastavnika); danas se beleže samo u logu.
3. Posle ispravki: dodati pripremljene regresione testove `AssignmentStartDependencyFailureHttpTests` i `AssignmentPrerequisiteEndpointsFailureTests` (Tim 16, Dimitrije).
4. Pravi `IAttemptStore` i `IDeadlineExtensionStore` sa migracijama (tim 15, član 1; nacrt #581). PR #575 (spojen u `main`) menja ugovor `IDeadlineExtensionStore.SaveAsync`, pa CI za #535 trenutno ne prolazi (F-12). Posle sinhronizacije `main`-a treba prilagoditi `DevelopmentDeadlineExtensionStore`, `FakeDeadlineExtensionStore` i zamenu u `MyAssignmentsDeadlineStoreUnavailableHttpTests`, uz istu bezbednosnu nameru testa (`503` bez podataka i detalja).
5. Pravi `IAttemptOutcomeReader` (ATT/EVAL).
6. Produkcioni izvor preduslova i dodela (Jovan Budiša, tim 13/15); ASN-13 upozorenje nastavniku.

## 10. Preostali rizici

- **Vremenska razlika između odbijanja (LOW, nije mereno):** nepostojeća dodela se odbije posle jednog čitanja, a skrivena posle provere upisa i grupe; kod i oblik odgovora su isti, ali trajanje nije izjednačeno.
- **TOCTOU između provere preduslova i upisa pokušaja (LOW):** nastavnik može da doda preduslov između provere i `TryStartAsync`; student sam ne može da „poništi“ urađen preduslov (kasniji neuspeh ne zaključava ponovo), pa student ovo ne može da iskoristi.
- **Ponovljen `Idempotency-Key` (INFORMATIONAL):** omotač ponovo proverava preduslove pre `StartAttemptService`; da li ponovljen zahtev sme da vrati već napravljen pokušaj i kad je dodela u međuvremenu zaključana, nije dogovoreno.
- **Sprovođenje zavisi od rute (INFORMATIONAL):** provera je u omotaču, ne u samom `StartAttemptService`; nova ruta za start koja ne koristi omotač zaobišla bi preduslove.

## 11. Kratke beleške za odbranu KT2

- **Šta štitimo:** student ne sme da pokrene zadatak bez urađenog preduslova, ne sme da sazna da tuđa ili nepostojeća dodela postoji i ne sme da vidi ID-jeve dodela koje ne vidi; preduslove menja samo nastavnik tog kursa.
- **Kako:** redosled je dodela → pravo → vidljivost (upis, grupa) → preduslovi → pokušaj. Svako odbijanje pristupa je isti `403 access_denied`. Zaključanost računa ceo skup preduslova; `409 prerequisite_not_met` sadrži samo kod. Otkaz zavisnosti nikad ne otključava i ne pravi pokušaj.
- **Dokaz:** RED → GREEN za P1, P2, P4 i P1b; HTTP: start kroz javnu rutu (`409`, 0 pokušaja, `201` posle uspeha), API nastavnika (16 testova), lista i tok (75 u `Platform.MyAssignments.Tests`), test celog toka nastavnik → student (8, T-28); 99 testova preduslova nad pravom jednokratnom bazom.
- **Šta nije gotovo:** `409` umesto `503` za `InvalidOperationException` iz zavisnosti na startu (R-2); pravo skladište pokušaja i rokova (tim 15); ATT/EVAL čitač. Sve u Developmentu, van njega `503`.

## 12. Završna ocena

- **ASN-07 kontrola pristupa (servis i javna HTTP ruta): IMPLEMENTED i TESTED** u Developmentu. P1, P1b, P2, P3 i P4 imaju negativne testove; P3 ima HTTP dokaz na grani, uključujući ceo tok nastavnik → student (T-28, #584) sa testnim zamenama sesije, statusa naloga, CSRF-a i izvora ishoda.
- **API nastavnika (#583): autorizacija TESTED**; obrada greške skladišta TESTED (R-3 rešen).
- **Obrada otkaza zavisnosti na startu:** R-1 rešen (TESTED); R-2 **OPEN**, vlasnik tim 15.
- **ASN-02 lista: TESTED u Developmentu**, fail-closed van njega (produkcioni izvori ne postoje).
- **Produkcija:** lista, start i API nastavnika vraćaju `503`; nijedan tok nije produkciono integrisan (F-04, F-05).
- **CI za #535 (timska grana → `main`):** trenutno pada na prevođenju zbog #575 na `main` (F-12); ne utiče na ASN-07 testove na grani, ali blokira spajanje u `main`.
- **Završno potpisivanje ASN-07 bezbednosti** čeka ispravku R-2 i njegov regresioni test.

## 13. Istorija pregleda

- **Prvi pregled (`eb1445c3`, 05.12.2026.):** ispravljen P1b; dodati testovi `Start_WhenAssignmentRepositoryThrows_PropagatesError_AndTouchesNothingElse` i `RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails`. Tada su javna ruta (F-02) i mapiranje grešaka (F-03) bili BLOCKED, a CI za PR #535 pao zbog F-01. Pun tekst tog pregleda je u Git istoriji ovog dokumenta.
- **Posle prvog pregleda:** #564 (PostgreSQL skladište u API-ju, Development; Testcontainers u CI-ju), #571 (`f5b633bc` razvojna skladišta i autorizacija starta, `51189b35` javna ruta kroz `GuardedStartAttemptService`), #583 (API nastavnika), #584 (test celog toka, spojen 05.12.2026. u 23:07 UTC, `6833f18d`). Otvoreni: #585, #586 i #590.
- **Drugi pregled (`6a2f9dba`, ovaj dokument):** F-01, F-02 i F-06 rešeni; F-03 potvrđen kao otvoren (R-2); dodati nalazi R-1 i R-3; pripremljeni regresioni testovi za R-1–R-3. Ispravljene su netačnosti iz prve verzije PR-a #590: F-01 je rešen u #571 (ne u #570), a F-03 nije „delimično/neprovereno“ nego reprodukovan i otvoren.
- **Dopuna (`6833f18d`, 06.12.2026.):** #584 spojen; P3 i ceo tok (T-28) su sada dokaz na grani; brojevi testova ažurirani; regresioni testovi R-1–R-3 i dalje 0/8; CI za #535 pada zbog #575 na `main` (F-12).
- **Dopuna (R-1, R-3):** obrađivač izuzetaka (`UseUnhandledExceptionResponse`) daje `503` bez detalja u svakom okruženju; R-1 i R-3 rešeni i pokriveni testovima `DependencyFailureHttpTests` (4 HTTP i 9 provera opsega rute; ograničen na rute ASN-02/ASN-07, jer test tima 21 `MembershipQueryDefectRemainsObservableThroughCourseService` namerno očekuje izuzetak sa svoje rute); R-2 ostaje otvoren. Pad CI-ja za #535 (F-12) rešava #605. Uklonjeni su `catch` blokovi iz liste (`MyAssignmentsEndpoints`) i `AssignmentLockService`: kod tima 16 više nema `try/catch`, a HTTP odgovor ostaje `503` bez podataka.
