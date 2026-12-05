# ASN-02 / ASN-07 — završni tehnički i bezbednosni pregled (Tim 16)

**Pregledao:** Dimitrije Pešić (PR 126/2022), ASN-07 bezbednosni, negativni i integracioni testovi
**Datum:** 05.12.2026.
**Revizija:** `eb1445c3` na grani `feature/ASN-02-ASN-07` (lokalna grana jednaka `origin/feature/ASN-02-ASN-07` bez novog fetch-a), uz izmene iz ovog pregleda navedene u odeljku 12.

Ovaj dokument ne zamenjuje [KT1/KT2 pregled](ASN-02-ASN-07-KT1-KT2.md) niti dokumente pojedinačnih delova ([model](ASN-07-prerequisite-model.md), [provera pri startu](ASN-07-start-check.md), [prikaz „zaključano“](ASN-07-locked-view.md), [ASN-02 filtriranje](ASN-02-filtering.md), [ASN-02 frontend](ASN-02-frontend.md)). Sažima šta je provereno, šta nije i ko je vlasnik preostalog posla.

Oznake statusa: **IMPLEMENTED**, **TESTED**, **PARTIAL**, **BLOCKED**, **PENDING TEAM DECISION**. Težina: **CRITICAL / HIGH / MEDIUM / LOW / INFORMATIONAL**. Vrsta nalaza: potvrđena ranjivost, integracioni jaz, jaz u pokrivenosti testovima, defekt dokumentacije, arhitektonski kompromis.

## 1. Obim i revizija

- Kod: `Platform.AssignmentOverview` (ASN-02 servis i zaključavanje, ASN-07 gate i `GuardedStartAttemptService`), `Platform.AssignmentPrerequisites` (model, `CompletionPolicy`, PostgreSQL skladište, migracija), `Platform.Api` (`MyAssignmentsEndpoints`, `MyAssignmentsModule`), uz čitanje ugovora tima 13 (`AssignmentLookupService`, `VisibleAssignmentsService`) i tima 15 (`StartAttemptService`, `IAttemptStore`, `IDeadlineExtensionStore`).
- `main` je pregledan samo za čitanje, preko lokalne reference `origin/main` = `aad3480e`. Grana nije spajana; za proveru CI-ja korišćen je `git merge-tree` (spoj u memoriji, bez promene grane i radnog direktorijuma) i izvoz tog stabla u privremeni direktorijum.
- Nije pregledano: frontend testovi (nisu izvršeni), produkcioni adapteri drugih timova (ne postoje), CI logovi (traže prijavu na GitHub).

## 2. Arhitektura i granice poverenja

- **Klijent → API:** jedini ulaz studenta je ID dodele u ruti; identitet se uzima isključivo iz serverske sesije (`IIdentityContext`, `IAccessSubjectProvider`). `GET /api/me/assignments` prolazi kroz centralni Access (`assignment.list.visible`) pre endpointa.
- **ASN-02 lista:** članstva (`IStudentCourseReader`), dodele (`IAssignmentRepository`), vidljivost grupa (`VisibleAssignmentsService`, tim 13), individualni rok (`IDeadlineExtensionStore`, tim 15, opciono), zaključanost (`IAssignmentLockService`). Van Development režima registrovani su `Unavailable*` servisi → `503`.
- **ASN-07 pokretanje:** `GuardedStartAttemptService` → dodela (`IAssignmentRepository`) → `IStartAttemptAuthorization` → vidljivost (`AssignmentLookupService`) → `AssignmentPrerequisiteGate` (`IAssignmentPrerequisiteStore`, `IAttemptOutcomeReader`, `CompletionPolicy`) → filtriranje ID-jeva kroz `IMyAssignmentsService` → `StartAttemptService` tima 15 (`IAttemptStore`). Servis **nije registrovan u DI** i nijedna ruta ga ne poziva.
- **Baza:** šema `assignment_prerequisites`; upis veze je transakcija sa `pg_advisory_xact_lock` po kursu. `AddAssignmentPrerequisites` postoji, ali ga `Program.cs` ne poziva.

## 3. ASN-02 — funkcionalni nalazi

| # | Zahtev | Dokaz | Status |
|---|---|---|---|
| 1 | Samo dodele kurseva na kojima je student aktivan | `Student_SeesAssignmentsFromOwnCourses`, `Student_DoesNotSeeAssignmentFromOtherCourse`, `ForeignAssignment_IsFilteredEvenIfRepositoryReturnsIt`, HTTP `EnrolledStudent_GetsOnlyAssignmentsOfOwnCourses` | TESTED (Development podaci) |
| 2 | Grupne dodele samo članovima grupe; bez provere grupa ništa grupno | `Groups_StudentSeesOwnGroup_NotOtherGroup`, `Groups_WithoutVisibilityCheck_GroupAssignmentsAreHidden`, HTTP `GroupAssignment_OfOtherGroup_IsAbsentFromHttpResponse` | TESTED |
| 3 | Arhivirane dodele se ne prikazuju; bez duplikata | `ArchivedAssignment_IsNotShown`, `Availability_ArchivedAssignment_IsNotInList`, `DuplicateAssignment_IsShownOnlyOnce` | TESTED |
| 4 | Granice roka i početka dostupnosti, individualni rok | `Availability_AtExactDeadlineMoment_IsStillAvailable`, `Availability_AtExactAvailableFromMoment_IsAvailable`, `Availability_AtExactIndividualDeadline_IsStillAvailable`, `OtherStudentsExtension_DoesNotApply` | TESTED (servis) |
| 5 | Zaključane dodele označene na serveru | `MissingPrerequisite_LocksAssignment_AndNamesIt`, HTTP `Response_MarksAssignmentWithUnfinishedPrerequisiteAsLocked`, `RealPrerequisiteStore_LockedAssignmentIsLocked_AndHiddenPrerequisiteIsNotListed` (prava baza) | TESTED |
| 6 | U `missingAssignmentIds` samo vidljivi ID-jevi | `HiddenPrerequisite_LocksButIsNotRevealed`, HTTP test sa pravom bazom iz tačke 5 | TESTED |
| 7 | Nedostupne zavisnosti → fail-closed | `OutsideDevelopment_*`, `ServiceException_GivesControlled503_WithoutLeakingDetails`, `PrerequisiteDatabaseUnreachable_Returns503_*`, `OutcomeReaderThrows_Returns503_*`, `RegisteredDeadlineStoreUnavailable_Returns503_*` | TESTED |
| 8 | Bez internih izuzetaka i osetljivih ID-jeva u odgovoru | isti testovi proveravaju odsustvo `Exception`, stack trace-a, imena interfejsa, hosta i ID-jeva | TESTED |
| 9 | Autentifikacija i autorizacija | `NoSessionCookie_Returns401_AndServiceIsNotCalled`, `SessionWithPendingMfa_Returns401_*`, `UnknownOrRevokedSession_Returns401_*`, `ClientCannotChooseTheStudent_SessionAlwaysWins`, `Login_List_Logout_RevokedSessionIsRejected` (prava sesija, Testcontainers) | TESTED |
| 10 | Statusni kodovi `200/401/503` | testovi iz tačaka 7 i 9; `CorrelationIdInBody_MatchesResponseHeader` | TESTED |
| 11 | Lista ne pravi pokušaje | lista ne zavisi od `IAttemptStore` ni od `StartAttemptService` (pregled koda `MyAssignmentsEndpoints`, `MyAssignmentsService`, `AssignmentLockService`) | potvrđeno pregledom koda |
| 12 | Development i ostala okruženja razdvojena | `MyAssignmentsModule`: razvojni podaci samo u Development, inače `Unavailable*`; `OutsideDevelopment_FailsClosed_InsteadOfReturningInventedData` | TESTED; produkcioni izvori ne postoje (PARTIAL) |

**Nalaz F-01 (HIGH, integracioni jaz, potvrđen reprodukcijom):** posle spajanja sa `main` lista ne radi. Opis u odeljku 8.

## 4. ASN-07 — bezbednosni nalazi

| Svojstvo | Šta je provereno | Status |
|---|---|---|
| **S1** Jedinstveno odbijanje | Nepostojeća, skrivena (grupa ili upis) i nedozvoljena dodela daju isti `StartAttemptResult` (`access_denied`, bez `AttemptId`, prazan spisak); tekst rezultata ne sadrži ID dodele, kurs, grupu, reviziju ni ID preduslova. `GET /api/assignments/{id}` (tim 13) nije menjan: poslednje izmene `AssignmentsModule` i `AssignmentLookupService` su commit-i tima 13 (`cc945514`, `c2a2618e`), pa ostaje `404 not_found`. | IMPLEMENTED (`eb1445c3`), TESTED (servis); HTTP BLOCKED |
| **S2** Autorizacija pre preduslova | U svim slučajevima odbijanja skladište preduslova, čitač ishoda, ASN-02 lista i `StartAttemptService` imaju 0 poziva, pokušaj se ne pravi. | TESTED |
| **S3** Skriveni preduslovi | Ceo skup odlučuje o zaključanosti; vidljivi ID se prikazuje, skriveni/arhivirani/nepostojeći ne; svi skriveni → `prerequisite_not_met` sa praznim spiskom (i dalje zaključano); lista „nedostupna“ → prazan spisak; lista baci izuzetak → izuzetak, bez pokušaja. | TESTED |
| **S4** Fail-closed | Baza preduslova, čitač ishoda, ASN-02 lista, autorizacija, skladište pokušaja i (novo) repozitorijum dodela: izuzetak izlazi netaknut, pokušaj se ne pravi. Upis na kurs i grupa: tim 13 hvata grešku → dodela „nije vidljiva“ → `access_denied` (poslovno odbijanje i otkaz zavisnosti se tu ne razlikuju, namerno). Otkazivanje se svuda prosleđuje kao `OperationCanceledException`. | TESTED (servis); HTTP mapiranje PENDING TEAM DECISION |
| **S5** Integritet baze | Duplikat, samoreferenca (CHECK), ciklus, istovremeni upisi (2 i 3 pisca), poništavanje odbijenog upisa, oslobađanje zaključavanja posle odbijanja i otkazivanja, trajnost kroz novi kontekst, migracija na praznoj bazi i ponovljena migracija, izolacija po kursu i kontejneru. | TESTED (prava baza, 95/95) |
| **S6** Pokušaji i konkurentnost | Preduslovi se proveravaju jednom, neposredno pre `StartAttemptService`; limit i idempotentnost (`requestId`) su odgovornost `IAttemptStore` tima 15. Pravo skladište pokušaja ne postoji ni na grani ni na `main` (samo `UnavailableAttemptStore`). | BLOCKED |
| **S7** Javna ruta | `POST /api/assignments/{id}/attempts` postoji samo na `main` (`AssignmentAttemptsController`, PR #482) i poziva `StartAttemptService` direktno. Nepoznata i zabranjena dodela tamo već daju isti `403 access_denied`, što je usklađeno sa S1. `prerequisite_not_met` se ne mapira (ASN-07 se ne poziva). Sve `InvalidOperationException` mapiraju se u `409 assignment_unavailable`, a pad baze preduslova kroz EF stiže baš kao `InvalidOperationException`. Danas ruta ne može da napravi pokušaj (`DenyAllStartAttemptAuthorization`, `UnavailableAttemptStore`). | BLOCKED (integracioni jaz F-02, F-03) |

Potvrđena ranjivost u ovom obimu bila je razlika `assignment_not_found` / `access_denied` pri pokretanju (otkrivanje postojanja dodele, nalaz Kristine Pavlović). Ispravljena je u `eb1445c3`; pre ispravke je 7 od 52 `StartCheck` testova palo, posle ispravke svi prolaze. Druga potvrđena ranjivost u kodu Tima 16 nije nađena.

## 5. Matrica pretnja – kontrola – test

| Pretnja | Kontrola | Test | Dokaz | Status |
|---|---|---|---|---|
| Pogađanje ID-ja otkrije postojanje dodele pri pokretanju | isti `access_denied` | `Start_WhenStudentMayNotStartAssignment_ReturnsAccessDenied_WithoutPrerequisiteEvaluation` (4 slučaja), `Start_NonexistentHiddenAndUnauthorizedAssignments_GiveIdenticalDenial`, `Start_WhenAssignmentNotFound_ReturnsAccessDenied` | RED 7/52 → GREEN 53/53 | TESTED (servis) |
| Student van grupe/kursa sazna preduslove | vidljivost pre gate-a | P1-T01…T07 (`GuardedStartSecurityTests`) | 53/53 | TESTED |
| Odgovor otkrije skrivene preduslove | filtriranje kroz ASN-02 listu | P2-T01…T06, `HiddenPrerequisite_LocksButIsNotRevealed`, HTTP sa pravom bazom | 53/53, 83/83, 41/41 | TESTED |
| Prazan spisak ID-jeva otključa dodelu | odluka na celom skupu | `Start_WhenMissingPrerequisiteIsInOtherGroup_DoesNotRevealItsId`, `Start_WhenStudentAssignmentListUnavailable_StaysLocked_AndRevealsNoIds` | 53/53 | TESTED |
| Tuđi ili neocenjen pokušaj otključa | `CompletionPolicy` po studentu | `AttemptOfAnotherStudent_DoesNotUnlock`, `Start_WhenOtherStudentCompletedPrerequisite_StillLocked`, `SubmittedButNotEvaluatedPrerequisite_StaysLocked` | 95/95, 53/53 | TESTED |
| Otkaz zavisnosti otključa ili napravi pokušaj | izuzeci prolaze, `null` ishodi = „nije urađeno“ | P4-T01…T11, `AssignmentLockServiceFailureTests` | 53/53, 83/83 | TESTED |
| Otkaz zavisnosti liste vrati delimične podatke ili 500 | `OverviewResult.Unavailable` / `catch` → `503` | `PrerequisiteDatabaseUnreachable_*`, `OutcomeReaderThrows_*`, `ServiceException_*`, `RegisteredDeadlineStoreUnavailable_*` | 41/41 | TESTED |
| Otkazivanje se pretvori u odbijanje ili ostavi delimičan upis | `OperationCanceledException` se ne hvata; transakcija se poništi | P1-T07, P4-T08/T08b, `LockStatuses_WhenCancelled_PropagatesCancellation`, `Add_WhenCancelledWhileWaitingForCourseLock_*` | 53/53, 95/95 | TESTED |
| Ciklus ili duplikat u grafu pri istovremenim izmenama | transakcija + zaključavanje kursa | `ConcurrentOppositeLinks_*`, `ConcurrentSameLink_*`, `ConcurrentTriangle_NeverStoresACycle` | 95/95 (prava baza) | TESTED |
| Nedostupna baza izgleda kao „nema preduslova“ | izuzetak umesto prazne liste | `Read_WhenDatabaseUnreachable_ThrowsInsteadOfReturningNoPrerequisites` | 95/95 | TESTED |
| Klijent izabere studenta | identitet iz sesije | `ClientCannotChooseTheStudent_SessionAlwaysWins` | 41/41 | TESTED |
| Zaključana dodela pokrenuta kroz javnu rutu | `GuardedStartAttemptService` na ruti | — | ruta zove `StartAttemptService` direktno (`main`) | BLOCKED |
| Prekoračen limit ili dupli pokušaj pri istovremenom startu | atomično `IAttemptStore` (tim 15) | samo lažnjaci | nema pravog skladišta | BLOCKED |

Kvalitet testova: imena odgovaraju proverama; negativni testovi proveravaju i odsustvo sporednih efekata (brojači poziva skladišta, čitača, liste, unutrašnjeg servisa i upisa). HTTP testovi koriste pravi pipeline (korelacija, sesija, centralni Access, endpoint); zamenjen je samo `ISessionManager`, autentifikacija nije isključena. PostgreSQL testovi koriste jednokratne kontejnere. U `StartCheck` testovima vidljivost (upis i grupa) ide kroz prave servise tima 13 (`AssignmentLookupService`, `VisibleAssignmentsService`), sa lažnim izvorima podataka; `IStartAttemptAuthorization` je lažnjak koji vraća zadatu odluku (dozvoljeno, zabranjeno po kursu ili izuzetak), pa testovi proveravaju šta omotač radi sa tom odlukom, a ne pravu autorizaciju tima 15, koja još ne postoji (na `main` samo `DenyAllStartAttemptAuthorization`).

## 6. PostgreSQL i HTTP verifikacija

- `Platform.AssignmentPrerequisites.Tests`: 95/95, 0 preskočeno, nad jednokratnim `postgres:17-alpine` (nasumična lozinka, nasumičan port samo na `127.0.0.1`, kontejner obrisan posle run-a; obrazac iz `scripts/test-prerequisites-postgres.ps1`). Bez `ConnectionStrings__Assignments`: 86 prošlo, 9 preskočeno.
- `PostgresStoreFailureIntegrationTests` i `CleanDatabaseMigrationTests` same podižu bazu (Testcontainers) i zato rade i u CI-ju.
- `Platform.MyAssignments.Tests`: 41/41, uključujući `MyAssignmentsLockIntegrationHttpTests` (pravo PostgreSQL skladište preduslova registrovano kroz `AddAssignmentPrerequisites` samo u testnom hostu) i `MyAssignmentsRealSessionTests` (prava prijava i sesija nad Testcontainers PostgreSQL-om).

## 7. CI nalazi i ograničenja testova

- CI za PR #535 se pokreće na `pull_request`, pa gradi `refs/pull/535/merge` (grana spojena sa `main`), ne samu granu.
- „Starter checks“ / backend je pao za `696de8cc`, `c073235d`, `916972c2` i `eb1445c3`, u koraku „Test backend solution with isolated Audit PostgreSQL“. Frontend posao i „REV-05 checks“ su prošli.
- CI logovi traže prijavu. Uzrok je utvrđen lokalnom reprodukcijom: spoj `eb1445c3` sa `origin/main` (`aad3480e`) daje `Platform.MyAssignments.Tests` 32 prošlo / 8 palo, sve sa `AssignmentPortUnavailableException: Assignment port 'IDeadlineExtensionStore' is not available`; `Platform.AssignmentOverview.Tests` na istom spoju 82/82. Lokalna referenca `main` može biti starija od one koju koristi GitHub, pa ostali uzroci pada u CI-ju nisu isključeni.
- Na samoj grani (bez `main`) sve izvršene ASN-02/ASN-07 svite prolaze; to je zato što na grani niko ne registruje `IDeadlineExtensionStore`. Zeleni lokalni rezultat zato **ne** znači da je PR spreman za `main`.
- Ceo `Platform.Tests`: 1048 prošlo, 33 preskočeno (nisu ASN-02/ASN-07, uzrok nije analiziran). Frontend testovi nisu izvršeni.

## 8. Potvrđeni defekti i nalazi

| ID | Težina | Vrsta | Komponenta | Opis i dokaz | Ispravljeno | Vlasnik |
|---|---|---|---|---|---|---|
| P1b | MEDIUM | potvrđena ranjivost | `GuardedStartAttemptService` | različit kod za nepostojeću i nedozvoljenu dodelu otkrivao je postojanje dodele | DA, `eb1445c3` | Tim 16 (Kristina, Dimitrije) |
| F-01 | HIGH (dostupnost) | integracioni jaz, potvrđen | ASN-02 lista ↔ ASN-06 (`IDeadlineExtensionStore`) | na `main` `AddAssignmentCommands` registruje `UnavailableDeadlineExtensionStore` u svim okruženjima; `MyAssignmentsService` ga koristi ako je registrovan; posle spajanja lista uvek vraća `503` (pre `5e4b5bef`: `500`). Fail-closed, bez curenja. Regresioni test `RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails`. | NE (granica timova) | tim 15, član 1 (pravo skladište) i ASN-02 (Lazar Mitrović, Danica Nikolić) za dogovor o ponašanju |
| F-02 | HIGH | integracioni jaz | javna start ruta (`main`) | `AssignmentAttemptsController` zaobilazi ASN-07; danas neiskoristivo zbog `DenyAll`/`Unavailable` portova, ali postaje ranjivost čim se povežu pravi adapteri bez `GuardedStartAttemptService` | NE (BLOCKED) | tim 15, član 5 (kontroleri) i Kristina |
| F-03 | MEDIUM | integracioni jaz | mapiranje grešaka rute | `catch (InvalidOperationException)` → `409 assignment_unavailable` bi otkaz baze preduslova prikazao kao poslovnu odluku | NE (PENDING TEAM DECISION) | tim 15, član 5 i Kristina |
| F-04 | MEDIUM | integracioni jaz | `IAttemptStore` | nema pravog skladišta: limit, idempotentnost, istovremeni startovi i rollback nisu provereni | NE (BLOCKED) | tim 15, član 1 |
| F-05 | MEDIUM | integracioni jaz | `IAttemptOutcomeReader`, DI | nema ATT/EVAL čitača; `AddAssignmentPrerequisites` se ne poziva; migracije se ne primenjuju pri pokretanju API-ja; van Developmenta lista je `503` | NE (BLOCKED) | ATT/EVAL (vlasnik nije dokumentovan u ovom repozitorijumu), Jovan Budiša i integracija API-ja |
| F-06 | LOW | jaz u pokrivenosti (CI) | `PostgresStoreIntegrationTests` | bez `ConnectionStrings__Assignments` 9 testova se preskače, a CI ga ne postavlja | NE | Jovan Budiša |
| F-07 | LOW | jaz u pokrivenosti | `GuardedStartAttemptService` | pad repozitorijuma dodela nije imao test | DA, test P4-T11 | Tim 16 |
| F-08 | LOW | defekt dokumentacije | KT dokument, `ASN-07-start-check.md` | zastarele tvrdnje (PR #166 „otvoren“, ruta „nije na `main`“, `StartCheck` 23, redosled bez vidljivosti) | DA, označeno u mestu | Tim 16 |
| F-09 | INFORMATIONAL | arhitektonski kompromis | P2 filtriranje | svako odbijanje zbog preduslova učitava celu ASN-02 listu (dodatna obrada i zavisnost); van Developmenta lista je `Unavailable`, pa se ID-jevi ne prikazuju | prihvaćeno | Tim 16 |
| F-10 | INFORMATIONAL | politika domena | `CompletionPolicy`, pravilo O7 | neurađen arhiviran preduslov trajno zaključava zavisnu dodelu dok nastavnik ne ukloni vezu; student ne vidi koji preduslov fali; upozorenje (ASN-13) samo planirano | PENDING TEAM DECISION | Jovan Budiša |

## 9. Preostale integracione zavisnosti

1. Povezati `POST /api/assignments/{id}/attempts` sa `GuardedStartAttemptService` i registrovati ga u DI (tim 15, član 5; Kristina Pavlovic).
2. HTTP mapiranje: isti `403` za `access_denied`, poseban odgovor za `prerequisite_not_met` (samo vidljivi ID-jevi), `503` za otkaz zavisnosti ASN-07 pre opšteg `catch (InvalidOperationException)` (tim 15, član 5; Kristina).
3. Pravi `IAttemptStore` i `IDeadlineExtensionStore` sa migracijama (tim 15, član 1).
4. Ponašanje ASN-02 liste kad skladište rokova nije dostupno (tim 15 i ASN-02: Lazar Mitrović, Danica Nikolić).
5. Pravi `IAttemptOutcomeReader` (ATT/EVAL).
6. Poziv `AddAssignmentPrerequisites`, connection string i primena migracija (Jovan Budiša i integracija API-ja); postavljanje baze za 9 testova u CI-ju (Jovan).
7. Odluka o politici O7 i ASN-13 (Jovan Budiša).

## 10. Preostali rizici

- **Vremenska razlika između odbijanja (LOW, nije mereno):** nepostojeća dodela se odbije posle jednog čitanja, a skrivena posle provere upisa i grupe; kod i oblik odgovora su isti, ali trajanje nije izjednačeno.
- **TOCTOU između provere preduslova i upisa pokušaja (LOW):** nastavnik može da doda preduslov između provere i `TryStartAsync`; student sam ne može da „poništi“ urađen preduslov (kasniji neuspeh ne zaključava ponovo), pa student ovo ne može da iskoristi.
- **Ponovljen `Idempotency-Key` (INFORMATIONAL):** omotač ponovo proverava preduslove pre `StartAttemptService`; da li ponovljen zahtev sme da vrati već napravljen pokušaj i kad je dodela u međuvremenu zaključana, nije dogovoreno.
- **`invalid_student` (INFORMATIONAL):** taj kod je moguć samo posle uspešne autorizacije, a ID studenta dolazi iz sesije, pa ne otkriva postojanje dodele.

## 11. Kratke beleške za odbranu KT2

- **Šta štitimo:** student ne sme da pokrene zadatak bez urađenog preduslova, ne sme da sazna da tuđa ili nepostojeća dodela postoji i ne sme da vidi ID-jeve dodela koje ne vidi.
- **Kako:** redosled je dodela → pravo → vidljivost (upis, grupa) → preduslovi → pokušaj. Svako odbijanje pristupa je isti `access_denied`. Zaključanost računa ceo skup preduslova, a prikazuju se samo ID-jevi iz studentove liste. Svaki otkaz zavisnosti je fail-closed: izuzetak ili `503`, nikad „otključano“ ni pokušaj.
- **Dokaz:** RED → GREEN za P1, P2, P4 i P1b; 53 `StartCheck`, 83 `AssignmentOverview`, 41 HTTP (pravi pipeline, prava baza preduslova, prava sesija), 95 testova preduslova nad pravom jednokratnom bazom, uključujući istovremene upise i otkazivanje.
- **Šta nije gotovo i zašto:** javna start ruta je tima 15 i još ne koristi ASN-07; nema pravog skladišta pokušaja ni ATT/EVAL čitača; PR #535 ne prolazi CI zbog skladišta rokova tima 15 posle spajanja sa `main`. To su integracioni koraci sa jasnim vlasnicima, ne propusti u proveri ASN-07.
- **Razlika servis / HTTP:** ASN-07 je završen i proveren na nivou servisa; na javnom HTTP nivou proverena je samo ASN-02 lista, ne pokretanje.

## 12. Završna ocena

- **ASN-07 (Tim 16, servisni nivo): COMPLETE i TESTED.** P1, P1b, P2 i P4 su implementirani, pokriveni negativnim testovima i provereni nad pravom bazom gde je to moguće.
- **ASN-02 lista: TESTED na grani, PARTIAL u celini** (samo Development podaci; posle spajanja sa `main` ne radi zbog F-01).
- **Javno pokretanje sa ASN-07: BLOCKED** (F-02, F-03, F-04, F-05).
- **PR #535 nije spreman za spajanje u `main`** dok se F-01 ne reši; ASN-07 deo ne treba menjati zbog toga.

Izmene u ovom pregledu (revizija `eb1445c3`, bez commit-a): regresioni testovi `Start_WhenAssignmentRepositoryThrows_PropagatesError_AndTouchesNothingElse` (`GuardedStartSecurityTests`) i `RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails` (novi `MyAssignmentsDeadlineStoreUnavailableHttpTests`), označene ispravke u [KT1/KT2 pregledu](ASN-02-ASN-07-KT1-KT2.md) i [proveri pri startu](ASN-07-start-check.md), i ovaj dokument. Produkcioni kod nije menjan.

## 13. Stanje nalaza posle pregleda (05.12.2026, KT2)

Pregled iznad opisuje reviziju `eb1445c3` i ostaje nepromenjen. Posle njega su nalazi rešeni ovako:

| ID | Stanje | Čime |
|---|---|---|
| F-01 | rešeno | #570: `DevelopmentDeadlineExtensionStore` u Developmentu, `UnavailableDeadlineExtensionStore` van njega (fail-closed). Backend CI za PR #535 prolazi. |
| F-02 | rešeno | #571: `AssignmentAttemptsController` ide kroz `GuardedStartAttemptService`. HTTP dokaz: `AssignmentStartPrerequisiteHttpTests` i test celog toka `PrerequisiteFullFlowTests` (#584). |
| F-03 | delimično | Ishod „zavisnost nedostupna“ koji vrati provera (`PrerequisiteReasonCodes.Unavailable`) i izuzeci nedostupnih portova tima 15 mapiraju se na `503`. Da li izuzetak EF-a iz skladišta preduslova i dalje stiže do `catch (InvalidOperationException)` (`409 assignment_unavailable`) nije ponovo provereno. |
| F-04 | otvoreno | Nema pravog `IAttemptStore` (tim 15). |
| F-05 | delimično | #564: PostgreSQL skladište se registruje i migracija primenjuje pri pokretanju (Development, `AssignmentPrerequisites__UseDatabase=true`). ATT/EVAL čitač i dalje ne postoji. |
| F-06 | rešeno | #564: PostgreSQL testovi preduslova koriste Testcontainers i izvršavaju se u CI-ju bez `ConnectionStrings__Assignments`. |
| F-10 | otvoreno | Politika O7 i upozorenje nastavniku (ASN-13) nisu menjani. |

Novo posle pregleda: API nastavnika za preduslove sa proverom „samo nastavnik kursa“ (#583, [dokument](ASN-07-teacher-prerequisites-api.md)) i test celog toka (#584, [dokument](ASN-07-full-flow.md)). Ažurna matrica pretnja–kontrola–test je u [KT1/KT2 pregledu, odeljak 6.1](ASN-02-ASN-07-KT1-KT2.md#61-asn-07-bezbednosna-verifikacija-tim-16).

