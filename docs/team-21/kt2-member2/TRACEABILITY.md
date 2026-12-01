# KT2 sledljivost: zahtev → test

Format prati specifikaciju §8.1 (Requirement ID, preduslov, akcija, očekivano, dokaz).

**Provajderi:**
- **Mem** — EF InMemory;
- **SQLite** — SQLite in-memory;
- **PG** — pravi PostgreSQL 17.12, šema napravljena pravim migracijama;
- **HTTP** — pravi `Program` host preko `WebApplicationFactory`;
- **Vitest** — frontend testovi.

**Izvršeno:** 2026-12-01, na konsolidovanoj M2 isporuci (`integration/team21-m2-consolidated`: `19a80f43` + PR #367 + PR #369): backend 449 prošlo sa PostgreSQL-om; 399 prošlo i 50 preskočeno bez njega; frontend 428 prošlo (36 fajlova), build uspeo. Prethodni dokaz: 2026-11-30 390 / 359 + 31 / 359; 2026-12-01 na M2 baseline-u 449 / 399 + 50 / 359.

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
| Nastavnik upravlja grupom i članovima | 201/204; `CreatedBy`/`DeletedBy` = korisnik iz sesije; soft delete | `Api/GroupHttpSecurityTests.cs`: `Teacher_ManagesGroupAndMembers_WithSessionAndCsrf` | HTTP + Mem/PG | ulazi o ulozi u kursu su test double |
| Student, nastavnik drugog kursa i autsajder ne menjaju ništa | 404, baza nepromenjena, audit Denied | `NonTeacher_CannotCreateGroupOrChangeMembers` (×3) | HTTP + Mem/PG | — |
| Asistent, i sa `CanReview`, ne menja grupe (L4); pravo pregleda ostaje | izmene: 404, baza nepromenjena, 3× audit Denied; asistent sa pravom pregleda vidi ograničen materijal, bez prava ne vidi; grupe i članove ne čita | `NonTeacher_CannotCreateGroupOrChangeMembers` (asistent, asistent sa pravom pregleda), `ReviewingAssistant_KeepsReviewVisibilityButCannotManageGroups` | HTTP + Mem/PG | uloga i `CanReview` su test double ACC-02/ACC-07 |
| IDOR između kurseva i između grupa | 404, baza nepromenjena | `Teacher_CannotChangeGroupOfAnotherCourse`, `Teacher_CannotRemoveMemberOfAnotherGroupThroughWrongGroupPath` | HTTP + Mem/PG | — |
| Član drugog kursa ili nekonzistentan čitač | odbijeno, ništa nije upisano | `Groups/GroupServiceAddMemberTests.cs`: M12, M13, M14 | Mem | — |
| Duplirano članstvo i trke | 409; tačno jedan aktivan red | `DuplicateMembership_ReturnsConflict`; `Groups/GroupPostgreSqlTests.cs`: `AddMember_ConcurrentDuplicate_OneSucceedsOtherReturnsConflict` | HTTP, PG | — |
| Istovremeno uklanjanje uz stvarno zaključavanje reda | jedan uspeh, jedan 404, istorija pobednika, jedan audit | `RemoveMember_LoserWaitsOnWinnersRowLock_ReturnsNotFoundAndKeepsWinnersHistory` | PG | samo READ COMMITTED |
| Arhiviran kurs ili grupa | izmene vraćaju 409, baza nepromenjena | `ArchivedCourseAndGroup_RejectChanges` | HTTP + Mem/PG | stanje kursa je test double |
| Grupa B ne vidi materijal grupe A | nema je u listi; direktno 404 | `GroupBStudent_CannotListOrOpenGroupARestrictedMaterial`; `Groups/MaterialVisibilityServiceTests.cs`: `CanAccess_StudentInOtherGroup_ReturnsNotFound` | HTTP + Mem/PG, Mem | **samo reference**, ne sadržaj |
| Uklanjanje člana ukida pristup od sledećeg zahteva | 404, istorijski red ostaje | `RemovingMembership_RevokesAccessOnNextRequest`; `RemoveMember_SoftDeletedRowIsHistoryOnlyAndRestrictedMaterialIsDenied` | HTTP + Mem/PG, PG | — |
| Ponovni ulazak posle uklanjanja | novi red; stari nepromenjen; indeks dozvoljava samo jedan aktivan | `ReAddAfterRemoval_KeepsDeletedRowAndIndexAllowsOnlyOneActiveRow` | PG | — |
| Migracija grupa | šema, FK, 4 filtrirana jedinstvena indeksa, nema pending izmena | `Migration_EmptyDatabase_CreatesGroupsSchemaKeysAndFilteredUniqueIndexes` | PG | snapshot bez linije tokena (HANDOFF) |
| Snapshot modela grupa (T3) | snapshot i model se poklapaju za svako svojstvo; `GroupMember.IsDeleted` je concurrency token | `Groups/GroupMemberPersistenceTests.cs`: `MigrationsSnapshotMatchesRuntimeModelForEveryProperty` | EF model | — |
| ASN-05 preko ACC-06 adaptera | A vidi i pokreće; B ne; ceo kurs dostupan; drugi kurs ne važi; uklanjanje ukida; greška čitača odbija; otkazivanje se širi; nijedan odbijen zahtev ne pravi pokušaj | `Groups/AssignmentGroupIntegrationTests.cs` IN01–IN08; `Groups/AssignmentGroupMembershipAdapterTests.cs` (37) | Mem/PG | ASN nije hostovan; ASN skladišta su test double |
| Demo podaci izolovani (M2-05, T4) | seed samo uz Development i opt-in; demo publike ne utiču na ASN odluke (ASN tok čita samo `GroupMembers`/`Groups`) | `Groups/DemoSeedHostedServiceTests.cs` (27); T4 provera toka podataka u kodu | Mem | T4 je provera koda, nema posebnog testa |
| Prilozi: član dozvoljene grupe vidi referencu (M2-04-FINAL) | 200, telo je samo `type` i `materialId` | `Api/AttachmentVisibilityHttpTests.cs`: `AllowedGroupMember_OpensRestrictedAttachment` | HTTP + Mem/PG | modul priloga je TEST DOUBLE (AUT-05/10 bez tima) |
| Prilozi: druga grupa, bez grupe, drugi kurs | 404, bezbedno telo, audit razlog `NotInGroup` / `NotCourseMember` | `StudentOfOtherGroup_CannotOpenRestrictedAttachment`, `StudentWithoutGroup_CannotOpenRestrictedAttachment`, `CrossCourseAttachment_IsNotReachable` | HTTP + Mem/PG | — |
| Prilozi: ceo kurs; lista i direktan pristup se slažu | prilog za ceo kurs vidi svaki student kursa; lista = tačno ono što direktna provera dozvoljava | `CourseWideAttachment_IsVisibleToEveryCourseStudent` (×3), `CourseList_ShowsOnlyVisibleAttachments` | HTTP + Mem/PG | — |
| Prilozi: uklanjanje iz grupe, blokiran nalog, arhiviran kurs | uklanjanje kroz pravi endpoint ukida pristup od sledećeg zahteva; blokiran nalog 403 (ACC-05, pre ACC-06); arhiviran kurs: student 404, nastavnik 200 | `RemovingGroupMembership_RevokesAttachmentOnNextRequest`, `BlockedAccount_CannotOpenOrListAttachments`, `ArchivedCourse_DeniesStudentButKeepsTeacherAccess` | HTTP + Mem/PG | — |
| Prilozi: nepoznat prilog, ista oznaka kao zadatak, otkaz izvora članstva | 404 `NoRule`; vrsta je deo reference; otkaz izvora: ProblemDetails 500 sa fiksnom porukom i za direktan pristup i za listu, bez reference i teksta izuzetka, bez audit zapisa o odbijanju | `UnknownAttachmentOrOtherMaterialType_IsNotFound`, `MembershipSourceFailure_FailsClosed` | HTTP + Mem/PG | — |
| Otkaz zavisnosti ACC-06 vidljivosti | tehnička greška pojedinačnog čitača (`DbException`, `TimeoutException`, `HttpRequestException`, otkazivanje koje pozivalac nije tražio, ili izuzetak koji neku od njih obavija) daje `Error.Internal` „Material visibility is temporarily unavailable." (ProblemDetails 500), nikad dozvolu ni praznu listu; loguje se samo tip izuzetka i korelacija. Tehnička greška audita odbijanja ne menja odluku: ostaje 404, a izgubljen audit zapis se loguje kao greška. Programerski defekt i otkazivanje pozivaoca se propagiraju; kontrola: zdrave zavisnosti daju običan 404 | `Groups/MaterialVisibilityDependencyFailureTests.cs`: D01 (×5), D02 (×5), D03 (×4), D04 (×2), D05, D06 (×2), D07, D08 | jedinični | — |
| Prilozi: granica ka sadržaju | sadržaj se čita tek posle `CanAccessAsync`; odbijeno, opozvana dozvola grupe, blokiran nalog, oznaka zadatka i otkaz izvora ne čitaju sadržaj | `Groups/AttachmentContentBoundaryTests.cs` B01–B06 | servis + Mem/PG | `TestOnlyAttachmentContentProvider` je TEST DOUBLE, ne AUT |
| Frontend ACC-06 | sesija i CSRF; arhivirano samo za pregled; 401/403/404 brišu podatke; kasni odgovori se odbacuju; nema dvostrukog slanja | `components/acc06/Acc06.test.tsx` (15; 12 iz M2, 3 iz PR #369); `api/acc06.test.ts`; `api/team21Http.test.ts` | Vitest | — |
| ACC-01 frontend: pristupačnost i validacija (PR #367, aleksandarskopljak) | dijalog za arhiviranje: fokus, `Tab`, `Escape`, vraćanje fokusa; forma: `aria-invalid`, `aria-describedby`, fokus na neispravno polje; pravila validacije i normalizacije; prikaz arhiviranog kursa | `components/courses/ArchiveCourseDialog.test.tsx` (11), `CourseForm.test.tsx` (11), `CourseCard.test.tsx` (12), `lib/courseRules.test.ts` (22) | Vitest | ručna provera tastaturom NA ČEKANJU |
| ACC-06 frontend: uspešne izmene i naziv grupe (PR #369, Migee12) | kreiranje grupe i uklanjanje člana sa CSRF-om; duplikat naziva čuva formu; poruka za naziv duži od 100 znakova samo uz status 422 | `Acc06.test.tsx`: `creates a group with CSRF, selects it and preserves existing groups`, `keeps the group form and existing groups when the server refuses a duplicate name`, `removes a member with CSRF and shows a success message`; `acc06.test.ts` (2 nova) | Vitest | — |
| Frontend Result Pattern (RP-03) | nijedan poziv ne odbacuje promise za očekivanu grešku; mrežna greška ima status 0; neočekivani izuzetak postaje opšti neuspeh bez poruke; nema `throw` u 8 Team 21 modula | `api/team21Http.test.ts` (ugovor rezultata, statička provera i provera obuhvata); `hooks/useTeam21Action.test.tsx` (4) | Vitest | backend Result Pattern je otvoren (HANDOFF RP-BE) |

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
| OPS-03 | CI pokreće testove | PostgreSQL testovi se u CI-u preskaču | **BLOKIRANO** (M1-10) |
| OPS-05 | Bez lomljenja ugovora i migracija | `HasPendingModelChanges == false` (PG-A, `GroupMemberPersistenceTests`); snapshot jednak modelu (T3) | VERIFIKOVANO |
| OPS-07 | Bezbedne poruke o grešci | M2-08 provera tela; frontend mapiranje grešaka | VERIFIKOVANO |
| ACC-05 | Podrazumevano odbijanje | `CanAccess_UnknownAction_ReturnsNotFound`; deny-all čitači van Development-a; adapter AD04/AD06 | VERIFIKOVANO |

Kriterijumi eliminacije: poseban dokument ne postoji u repozitorijumu, pa se usklađenost **ne tvrdi**.
