# KT2 sledljivost: zahtev → test

Format prati specifikaciju §8.1 (Requirement ID, preduslov, akcija, očekivano, dokaz).

**Provajderi:**
- **Mem** — EF InMemory;
- **SQLite** — SQLite in-memory;
- **PG** — pravi PostgreSQL 17.12, šema napravljena pravim migracijama;
- **HTTP** — pravi `Program` host preko `WebApplicationFactory`;
- **Vitest** — frontend testovi.

**Završni kandidat `ed8a6c5c`** (izvršio Član 2, 2026-12-03; vidi [README.md](README.md#završna-provera-na-kandidatu-ed8a6c5c-izvršio-član-2-2026-12-03)):
- runner `All` 104/104 na Windows-u;
- `Team21.Acc.Tests` bez PostgreSQL-a 594 prošlo / 81 preskočeno;
- `Platform.Tests` Team21 88 prošlo / 2 preskočeno;
- frontend 659/659 na `38326717` (`ed8a6c5c` + ispravka testa);
- runtime demonstracija sa pravim nalozima, MFA i CSRF i ručna provera u pregledaču (RUNBOOK §6); B6b (drugi tab) **FAIL**, vlasnik Team 1.

**Zajednička osnova `71e54728`** (istorijski; prijavio Član 1; vidi [README.md](README.md#rezultati-na-zajedničkoj-osnovi-71e54728-prijavio-član-1)):
- runner `All` 104/104 na Windows-u, uključujući Acc06 63/63 i LeastPrivilegeAudit 4/4;
- host testovi 36/36;
- backend bez PostgreSQL-a 542 prošlo / 81 preskočeno;
- ranije pali M1 test je rešen.

Član 2 ove rezultate nije sam izvršio, a TRX još nije dostavljen. Frontend nije ponovo pokretan.

**Istorijski, `1357fef7`** (izvršio Član 2; vidi [README.md](README.md#poslednji-izmereni-rezultati-istorijski-commit-1357fef7)):
- sa PostgreSQL-om 623 otkrivena: 618 prošlo, 1 M1 pad, 4 preskočena;
- najmanja prava posebno 4/4;
- bez PostgreSQL-a 541 + 1 + 81;
- frontend 638 (50 fajlova);
- negativne kontrole 5/5.

Redovi ispod koji se odnose na transakcione testove, negativne kontrole i simulirane COMMIT ishode oslanjaju se na ovo izvršavanje.

Raniji dokazi: 2026-12-01 449 / 399 + 50 / 428; 2026-11-30 390 / 359 + 31 / 359.

**Promena provajdera (BL-SH-01-M2):** EF InMemory ne podržava transakcije. Zato testovi koji menjaju grupe (servisni, HTTP i ASN integracioni) od `1357fef7` koriste SQLite bazu umesto InMemory skladišta grupa. U redovima ispod je to označeno kao SQLite.

Putanje test fajlova su relativne u odnosu na `backend/Team21.Acc.Tests/`, osim frontend testova (`frontend/src/`).

## ACC-01 Kreiranje i arhiviranje kursa

| Scenario | Očekivano | Test(ovi) | Provajder | Ograničenje |
|---|---|---|---|---|
| Ovlašćen korisnik kreira kurs | 201, kurs sačuvan, audit Success | `Courses/CourseServiceTests.cs`: `Create_ValidRequest_CreatesCourse`; `Courses/CourseServiceAuthorizationTests.cs`: `Create_AuthorizedUser_RecordsSuccessAudit` | Mem | prava daje `ICourseAuthorization` (Development: fiksni test menadžer) |
| Neovlašćen korisnik ne kreira | 403, audit Denied | `Create_UserWithoutPermission_ReturnsForbidden`, `Create_UserWithoutPermission_RecordsDeniedAudit` | Mem | — |
| Duplirana šifra i neispravan unos | 409 / 422 | `Create_DuplicateCode_ReturnsConflict`, `Create_EmptyName_ReturnsValidationError`, `Create_InvalidInput_ReturnsValidation` | Mem | — |
| Arhiviranje sprečava nove upise, istorija ostaje | arhiviran kurs, nema novih upisa, podaci isti | `Courses/CourseTests.cs`: `ArchiveDisallowsNewEnrollmentAndPreservesCourseData`; `Courses/CoursePersistenceTests.cs`: `ArchiveRoundTripKeepsCourseVisibleAndCreationMetadataUnchanged`, `ArchivePreservesRelatedHistoryAndRestrictForeignKeyProtectsIt` | Mem, SQLite | sprovođenje „bez novih upisa" u ACC-02 nije u ovom lancu |
| Ponovljeno i zastarelo arhiviranje | idempotentno; prvi arhivator ostaje | `Archive_Twice_IsIdempotent`, `RepeatedArchiveKeepsOriginalActorAndTime`, `StaleArchiveCannotOverwriteFirstArchiveActor` | Mem, SQLite | — |
| Migracija i ograničenja | migracija prolazi, CHECK ograničenje odbija loše podatke | `Courses/CoursePostgreSqlTests.cs`: `MigrationArchiveAndConstraintsWorkOnPostgreSql`; `PostgreSqlMigrationMatchesModelAndOnlyAddsCourses` | PG, SQLite | — |
| Neovlašćeno arhiviranje | 404, bez otkrivanja postojanja | `Archive_UserWithoutPermission_ReturnsNotFound`, `Archive_CourseNotAuthorizedForCaller_ReturnsNotFound` | Mem | — |
| Frontend: lista sa servera, sesija i CSRF | GET bez `X-Test-User`; POST sa CSRF tokenom; lista se posle izmene ponovo čita | `api/courses.test.ts`; `pages/CoursesPage.test.tsx` (27; 19 iz M2, 8 iz PR #367) | Vitest | prava za dugmad u UI-ju ne postoje kao API (vidi HANDOFF) |
| Frontend: izmena uspela, osvežavanje palo | prijavljeno odvojeno, bez ponovnog slanja | `CoursesPage.test.tsx`: `reports a created course as created when only the list refresh fails…`, `reports an archive as done but drops the list…` | Vitest | — |
| Frontend: zastareli podaci posle osvežavanja (T1) | detalji i dijalog prate listu sa servera; 401/403 brišu listu i detalje; neuspelo ponovno čitanje posle 404/409 briše staru listu; poruka posle gubitka pristupa bez naziva kursa | `CoursesPage.test.tsx`: `closes the details of a course that a successful refresh no longer returns`, `shows the server version of open details after a successful refresh`, `drops the list and the open details when the refresh after a create is forbidden…`, `drops the old list when the reread after a 404 archive fails…` | Vitest | — |

## ACC-06 Grupe i ograničena vidljivost

| Scenario | Očekivano | Test(ovi) | Provajder | Ograničenje |
|---|---|---|---|---|
| Nastavnik upravlja grupom i članovima | 201/204; `CreatedBy`/`DeletedBy` = korisnik iz sesije; soft delete | `Api/GroupHttpSecurityTests.cs`: `Teacher_ManagesGroupAndMembers_WithSessionAndCsrf` | HTTP + SQLite/PG | ulazi o ulozi u kursu su test double |
| Potvrđeno odbijanje po ulozi (D9, `24cd47cd`) | upisan, aktivan student menja grupu: 404 i tačno jedan centralni `access.denied` sa proverenim `CourseId`; bez zapisa za neaktivan nalog, nedostajuće ili nekonzistentno članstvo i tehnički otkaz; neuspeh upisa zadržava odbijanje | `Groups/GroupServiceDenialAuditTests.cs`: `ConfirmedRoleDenial_RecordsOneCentralDenial`, `MissingMembership_RecordsNoCentralDenial`, `InconsistentMembership_RecordsNoCentralDenial`, `AccountNotActive_RecordsNoCentralDenial`, `TechnicalFailure_RecordsNoDenial`, `CentralRecordNotConfirmed_KeepsTheDenial` | SQLite; runtime PG na `ed8a6c5c` (RUNBOOK §6 R4) | odbijanja čitanja materijala i Visibility audit nisu centralni (odloženo) |
| Student, nastavnik drugog kursa i autsajder ne menjaju ništa | 404, baza nepromenjena, audit Denied | `NonTeacher_CannotCreateGroupOrChangeMembers` (×3) | HTTP + SQLite/PG | — |
| Asistent, i sa `CanReview`, ne menja grupe (L4); pravo pregleda ostaje | izmene: 404, baza nepromenjena, 3× audit Denied; asistent sa pravom pregleda vidi ograničen materijal, bez prava ne vidi; grupe i članove ne čita | `NonTeacher_CannotCreateGroupOrChangeMembers` (asistent, asistent sa pravom pregleda), `ReviewingAssistant_KeepsReviewVisibilityButCannotManageGroups` | HTTP + SQLite/PG | uloga i `CanReview` su test double ACC-02/ACC-07 |
| IDOR između kurseva i između grupa | 404, baza nepromenjena | `Teacher_CannotChangeGroupOfAnotherCourse`, `Teacher_CannotRemoveMemberOfAnotherGroupThroughWrongGroupPath` | HTTP + SQLite/PG | — |
| Član drugog kursa ili nekonzistentan čitač | odbijeno, ništa nije upisano | `Groups/GroupServiceAddMemberTests.cs`: M12, M13, M14 | SQLite | — |
| Duplirano članstvo i trke | 409; tačno jedan aktivan red | `DuplicateMembership_ReturnsConflict`; `Groups/GroupPostgreSqlTests.cs`: `AddMember_ConcurrentDuplicate_OneSucceedsOtherReturnsConflict` | HTTP, PG | — |
| Istovremeno uklanjanje uz stvarno zaključavanje reda | jedan uspeh, jedan 404, istorija pobednika, jedan audit | `RemoveMember_LoserWaitsOnWinnersRowLock_ReturnsNotFoundAndKeepsWinnersHistory` | PG | samo READ COMMITTED |
| Arhiviran kurs ili grupa | izmene vraćaju 409, baza nepromenjena | `ArchivedCourseAndGroup_RejectChanges` | HTTP + SQLite/PG | stanje kursa je test double |
| Grupa B ne vidi materijal grupe A | nema je u listi; direktno 404 | `GroupBStudent_CannotListOrOpenGroupARestrictedMaterial`; `Groups/MaterialVisibilityServiceTests.cs`: `CanAccess_StudentInOtherGroup_ReturnsNotFound` | HTTP + SQLite/PG, jedinični | **samo reference**, ne sadržaj |
| Uklanjanje člana ukida pristup od sledećeg zahteva | 404, istorijski red ostaje | `RemovingMembership_RevokesAccessOnNextRequest`; `RemoveMember_SoftDeletedRowIsHistoryOnlyAndRestrictedMaterialIsDenied` | HTTP + SQLite/PG, PG | — |
| Ponovni ulazak posle uklanjanja | novi red; stari nepromenjen; indeks dozvoljava samo jedan aktivan | `ReAddAfterRemoval_KeepsDeletedRowAndIndexAllowsOnlyOneActiveRow` | PG | — |
| Migracija grupa | šema, FK, 4 filtrirana jedinstvena indeksa, nema pending izmena | `Migration_EmptyDatabase_CreatesGroupsSchemaKeysAndFilteredUniqueIndexes` | PG | snapshot bez linije tokena (HANDOFF) |
| Snapshot modela grupa (T3) | snapshot i model se poklapaju za svako svojstvo; `GroupMember.IsDeleted` je concurrency token | `Groups/GroupMemberPersistenceTests.cs`: `MigrationsSnapshotMatchesRuntimeModelForEveryProperty` | EF model | — |
| ASN-05 preko ACC-06 adaptera | A vidi i pokreće; B ne; ceo kurs dostupan; drugi kurs ne važi; uklanjanje ukida; greška čitača odbija; otkazivanje se širi; nijedan odbijen zahtev ne pravi pokušaj | `Groups/AssignmentGroupIntegrationTests.cs` IN01–IN09 (IN09: direktan pristup po ID-ju, BL-EXT-01); `Groups/AssignmentGroupMembershipAdapterTests.cs` (37) | SQLite/PG (integracioni), Mem (adapter) | **servisni nivo, nije HTTP**: ASN nije hostovan; ASN skladišta su test double |
| Demo podaci izolovani (M2-05, T4) | seed samo uz Development i opt-in; demo publike ne utiču na ASN odluke (ASN tok čita samo `GroupMembers`/`Groups`) | `Groups/DemoSeedHostedServiceTests.cs` (27); T4 provera toka podataka u kodu | Mem | T4 je provera koda, nema posebnog testa |
| Prilozi: član dozvoljene grupe vidi referencu (M2-04-FINAL) | 200, telo je samo `type` i `materialId` | `Api/AttachmentVisibilityHttpTests.cs`: `AllowedGroupMember_OpensRestrictedAttachment` | HTTP + SQLite/PG | modul priloga je TEST DOUBLE (AUT-05/10 bez tima) |
| Prilozi: druga grupa, bez grupe, drugi kurs | 404, bezbedno telo, audit razlog `NotInGroup` / `NotCourseMember` | `StudentOfOtherGroup_CannotOpenRestrictedAttachment`, `StudentWithoutGroup_CannotOpenRestrictedAttachment`, `CrossCourseAttachment_IsNotReachable` | HTTP + SQLite/PG | — |
| Prilozi: ceo kurs; lista i direktan pristup se slažu | prilog za ceo kurs vidi svaki student kursa; lista = tačno ono što direktna provera dozvoljava | `CourseWideAttachment_IsVisibleToEveryCourseStudent` (×3), `CourseList_ShowsOnlyVisibleAttachments` | HTTP + SQLite/PG | — |
| Prilozi: uklanjanje iz grupe, blokiran nalog, arhiviran kurs | uklanjanje kroz pravi endpoint ukida pristup od sledećeg zahteva; blokiran nalog 403 (ACC-05, pre ACC-06); arhiviran kurs: student 404, nastavnik 200 | `RemovingGroupMembership_RevokesAttachmentOnNextRequest`, `BlockedAccount_CannotOpenOrListAttachments`, `ArchivedCourse_DeniesStudentButKeepsTeacherAccess` | HTTP + SQLite/PG | — |
| Prilozi: nepoznat prilog, ista oznaka kao zadatak, otkaz izvora članstva | 404 `NoRule`; vrsta je deo reference; otkaz izvora: ProblemDetails 500 sa fiksnom porukom i za direktan pristup i za listu, bez reference i teksta izuzetka, bez audit zapisa o odbijanju | `UnknownAttachmentOrOtherMaterialType_IsNotFound`, `MembershipSourceFailure_FailsClosed` | HTTP + SQLite/PG | — |
| Otkaz zavisnosti ACC-06 vidljivosti | tehnička greška pojedinačnog čitača (`DbException`, `TimeoutException`, `HttpRequestException`, otkazivanje koje pozivalac nije tražio, ili izuzetak koji neku od njih obavija) daje `Error.Internal` „Material visibility is temporarily unavailable." (ProblemDetails 500), nikad dozvolu ni praznu listu; loguje se samo tip izuzetka i korelacija. Tehnička greška audita odbijanja ne menja odluku: ostaje 404, a izgubljen audit zapis se loguje kao greška. Programerski defekt i otkazivanje pozivaoca se propagiraju; kontrola: zdrave zavisnosti daju običan 404 | `Groups/MaterialVisibilityDependencyFailureTests.cs`: D01 (×5), D02 (×5), D03 (×4), D04 (×2), D05, D06 (×2), D07, D08 | jedinični | — |
| Prilozi: granica ka sadržaju | sadržaj se čita tek posle `CanAccessAsync`; odbijeno, opozvana dozvola grupe, blokiran nalog, oznaka zadatka i otkaz izvora ne čitaju sadržaj | `Groups/AttachmentContentBoundaryTests.cs` B01–B06 | servis + Mem/PG | `TestOnlyAttachmentContentProvider` je TEST DOUBLE, ne AUT; zamena je dozvoljena pravilima §2.5 jer AUT-05/AUT-10 nemaju tim (#320) |
| Atomska grupna izmena (BL-SH-01-M2) | izmena i centralni audit u istoj transakciji; nijedno bez drugog; obavezna zavisnost `IGroupMutationAudit` | `Groups/GroupServiceTransactionTests.cs` T01, T12; `Api/GroupHttpSecurityTests.cs` H01 (red u `audit.audit_events`) | SQLite, PG, HTTP | — |
| Audit nije potvrdio upis | 503, ništa nije sačuvano, nema audit reda | `GroupServiceDependencyFailureTests`: `MutationAuditFailure_PreventsCommit` (×5); `AuditNotConfirmed_Returns503AndCommitsNothing` (×3) | SQLite, PG, HTTP | — |
| Otkazivanje pozivaoca pre i tokom COMMIT-a | otkazivanje se propagira; ništa se ne loguje kao nesiguran ishod | `GroupServiceTransactionTests` T03, T04 (`CallerCancellationDuringCommit_Propagates`) | SQLite | — |
| Nepotvrđen ishod COMMIT-a | 503 „could not be confirmed“, bez automatskog ponavljanja | T05, T07; `CommitOutcomeUnknown_Returns503UnconfirmedWithoutRetry` (×2) | SQLite, PG, HTTP | gubitak potvrde je **simuliran** interceptorom, a ne stvarnim prekidom mreže |
| Server izričito odbio COMMIT | 503, izmena sigurno nije sačuvana | T06 | SQLite | — |
| Otkaz čišćenja ili logger-a | potvrđen uspeh ostaje uspeh; instanca servisa se blokira (503) | T08–T11 | SQLite | blokada važi samo za tu instancu `GroupService` |
| Najmanja prava za audit | sa `INSERT` na `audit.audit_events` uspeh; bez `INSERT` 503 i rollback; bez `UPDATE`/`DELETE` | `Api/GroupLeastPrivilegeAuditPostgreSqlTests.cs`: `GroupMutationsEnforceLeastPrivilege` (True/False) | PG, posebne uloge | izvršava se samo uz LP promenljive (RUNBOOK §2) |
| Tehnički otkaz zavisnosti grupa (BL-M2-01) | 503 sa fiksnom porukom; bez detalja; otkazivanje i defekt se propagiraju | `Groups/GroupServiceDependencyFailureTests.cs`; `GroupServiceDependencyFailurePostgreSqlTests.cs`; HTTP `GroupServiceDependencyFailure_Returns503WithoutChange` | SQLite, PG, HTTP | vidljivost materijala za isti tip otkaza vraća 500 (red iznad) |
| Frontend ACC-06 | sesija i CSRF; arhivirano samo za pregled; 401/403/404 brišu podatke; kasni odgovori se odbacuju; nema dvostrukog slanja | `components/acc06/Acc06.test.tsx` (15; 12 iz M2, 3 iz PR #369); `api/acc06.test.ts`; `api/team21Http.test.ts` | Vitest | — |
| ACC-01 frontend: pristupačnost i validacija (PR #367, aleksandarskopljak) | dijalog za arhiviranje: fokus, `Tab`, `Escape`, vraćanje fokusa; forma: `aria-invalid`, `aria-describedby`, fokus na neispravno polje; pravila validacije i normalizacije; prikaz arhiviranog kursa | `components/courses/ArchiveCourseDialog.test.tsx` (11), `CourseForm.test.tsx` (11), `CourseCard.test.tsx` (12), `lib/courseRules.test.ts` (22) | Vitest | ručna provera tastaturom NA ČEKANJU |
| ACC-06 frontend: uspešne izmene i naziv grupe (PR #369, Migee12) | kreiranje grupe i uklanjanje člana sa CSRF-om; duplikat naziva čuva formu; poruka za naziv duži od 100 znakova samo uz status 422 | `Acc06.test.tsx`: `creates a group with CSRF, selects it and preserves existing groups`, `keeps the group form and existing groups when the server refuses a duplicate name`, `removes a member with CSRF and shows a success message`; `acc06.test.ts` (2 nova) | Vitest | — |
| Frontend Result Pattern (RP-03) | nijedan poziv ne odbacuje promise za očekivanu grešku; mrežna greška ima status 0; neočekivani izuzetak postaje opšti neuspeh bez poruke; nema `throw` u 8 Team 21 modula | `api/team21Http.test.ts` (ugovor rezultata, statička provera i provera obuhvata); `hooks/useTeam21Action.test.tsx` (4) | Vitest | backend Result Pattern za `Course.cs` je otvoren (HANDOFF RP-BE, BL-M1-06) |
| Frontend: validacija odgovora, 503 i `unconfirmed` (BL-M2-04) | neispravan oblik odgovora → `invalidResponse`; 503 → posebna poruka; nepotvrđena izmena se ne ponavlja i lista se označava kao zastarela; greška renderovanja ostaje u `Team21ErrorBoundary` | `api/team21Http.test.ts`, `api/courses.test.ts`, `api/acc06.test.ts`, `components/team21/Team21ErrorBoundary.test.tsx`, `CoursesPage.test.tsx`, `Acc06.test.tsx` | Vitest | — |

## SEC i OPS

| ID | Kontrola | Dokaz | Status |
|---|---|---|---|
| SEC-01 | Server odlučuje o svemu; IDOR između kurseva i grupa se odbija | M2-08 H02–H04, H08; M2-01 M12–M14; M2-09 IN02, IN04; M2-04-FINAL AT02, AT03, AT05, AT10 | VERIFIKOVANO za ACC-01/06 endpointe; **nije** za sadržaj ASN/LAB |
| SEC-03 | Sesija i CSRF | M2-08 H05; `SessionCurrentActorHostIntegrationTests`; frontend `acc06.test.ts`, `courses.test.ts` | VERIFIKOVANO za ACC-01/06 putanje |
| SEC-05 | Validacija ulaza; bezbedan prikaz grešaka | `GroupService*Tests`, `CourseServiceTests`; adapter AD06; frontend `team21Http.test.ts` (nasleđeni ključevi i neočekivan status) | VERIFIKOVANO |
| SEC-02 | Bez tajni u logu i odgovorima | `DemoSeedHostedServiceTests` DS09/DS10; M2-08 provera tela odgovora | delimično |
| SEC-08 | — | Istorija članstva u grupama **nije** dokaz za SEC-08 (zahtev se odnosi na pokušaje i revizije laboratorija) | ne tvrdi se |
| OPS-01 | Migracije na praznoj bazi; demo seed samo uz opt-in | PG-A; `CoursePostgreSqlTests`; DS01–DS03 | VERIFIKOVANO lokalno |
| OPS-02 | Pozitivni i negativni testovi, mutacione provere | svi gore | VERIFIKOVANO |
| OPS-03 | CI pokreće testove | `.github/workflows/ci.yml` ne pokreće Team 21 testove; M1 runner je na `71e54728` prijavljen kao 104/104 na Windows-u (Član 1); Linux izvršavanje i CI nisu urađeni | **OTVORENO** (Član 1, BL-M1-09) |
| OPS-05 | Bez lomljenja ugovora i migracija | `HasPendingModelChanges == false` (PG-A, `GroupMemberPersistenceTests`); snapshot jednak modelu (T3) | VERIFIKOVANO |
| OPS-07 | Bezbedne poruke o grešci | M2-08 provera tela; frontend mapiranje grešaka | VERIFIKOVANO |
| ACC-05 | Podrazumevano odbijanje | `CanAccess_UnknownAction_ReturnsNotFound`; deny-all podrazumevane registracije modula (host ih zamenjuje autoritativnim čitačima); adapter AD04/AD06 | VERIFIKOVANO |
| Runtime (`ed8a6c5c`) | Upis, članstvo u grupama, D9, A/B izolacija i trajni audit sa pravim nalozima, MFA i CSRF | RUNBOOK §6 R1–R7 | VERIFIKOVANO ručno i HTTP-om; otvoreno: R-1 (runbook, Član 1) i B6b **FAIL** (Team 1), oba u HANDOFF-u |
| §2.1 (revizija privilegovanih radnji) | Uspešne grupne izmene imaju centralni audit zapis u istoj transakciji | redovi „Atomska grupna izmena“ i „Najmanja prava za audit“ iznad | VERIFIKOVANO za uspešne izmene (istorijski `1357fef7`; GroupAudit 1/1 i Acc06 63/63 na `71e54728` prijavio Član 1). Potvrđena grupna odbijanja su centralna (D9, `24cd47cd`, red iznad). Centralni audit **odbijanja čitanja materijala i vidljivosti nije integrisan** (odloženo; zavisi od BL-M1-04; #321, komentar 7357193135; HANDOFF B8) |

Kriterijumi eliminacije: poseban dokument ne postoji u repozitorijumu, pa se usklađenost **ne tvrdi**.
