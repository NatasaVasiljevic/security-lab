# Pretnje, kontrole, testovi i dokazi — ACC-02 i ACC-07

**Tim:** 10  
**Projektne celine:** ACC-02 (J) — dodela studenta kursu; ACC-07 (P) — privremena delegirana dozvola  
**Osnova:** projektna specifikacija, odeljci 2.1, 7, 7.1 i 8.1  
**Stanje koda:** grana `main`, 05.12.2026 (posle PR-a #441)

Specifikacija (7.1) traži da svaki modul održava tabelu pretnja–kontrola–test–dokaz. Bezbednosni zahtev nije
ispunjen samim opisom: kontrola mora da postoji na serveru, a pozitivni i negativni automatski testovi treba da
pokažu da radi (poglavlje 7). Zato za svaku pretnju ovde stoje kontrola u kodu, test koji je proverava i vrsta
dokaza da je test prošao.

Oznake tokova (F1–F29) su iz DFD-a za završnu odbranu: [ACC-02_ACC-07_DFD.md](ACC-02_ACC-07_DFD.md). Testovi su u
`backend/Platform.Membership.Tests` i navedeni su kao `Klasa.Metoda`.

## 1. Šta štitimo

| ID | Imovina | Gde je | Šta se štiti |
|---|---|---|---|
| A1 | Članstva u kursu: ko je student, nastavnik ili saradnik | `membership."CourseMembers"` (D1) | Najviše jedno aktivno članstvo po nalogu i kursu. Menja ga samo nastavnik tog kursa ili administrator. Istorija se ne briše. |
| A2 | Delegacije | `membership."CourseDelegations"` (D2) | Pravo važi samo za jednog saradnika, jednu radnju i jedan kurs, do roka i dok nije opozvano. |
| A3 | Audit zapisi o promeni prava | `audit.audit_events` (Tim 12) | Nema promene prava bez zapisa. Zapis nema tajni ni podataka van dozvoljenih polja. |
| A4 | Prava koja Access dobija od modula | `StoreMembershipReader` (P4) | Samo važeće članstvo i važeće delegacije. Kad izvor ne radi, pristup se odbija. |
| A5 | Identitet pozivaoca | validirana sesija (`IIdentityContext`) | Pozivaoca određuje server, nikad telo zahteva. |

## 2. Ključne pretnje iz specifikacije

Odeljak 7.1 navodi šest ključnih pretnji. Za ovaj modul važe četiri:

| Pretnja iz 7.1 | Redovi u tabeli |
|---|---|
| Neovlašćen pristup tuđim pokušajima i podacima kursa (preko članstva koje modul daje Access-u) | T10, D06, D09–D13, Z01 |
| Krađa nastavničkih ovlašćenja | T02–T05, D02–D05, D07 |
| Iscrpljivanje resursa | D17, Z06 |
| Probijanje granice između demonstracionog okruženja i platforme | Z04 |

Iznošenje tajnih ključeva evaluacije i zloupotreba prilaganja datoteka se na ovaj modul ne odnose: modul ne čuva
evaluatorske ključeve i ne prima datoteke.

## 3. Tabela pretnja–kontrola–test–dokaz

**Stanje:** *Urađeno* — kontrola postoji i automatski test je proverava. *Delimično* — kontrola postoji, ali test ne
pokriva ceo slučaj. *Otvoreno* — kontrola ne postoji.

**Dokaz:** vrsta testa. Svi testovi se izvršavaju u CI-ju (workflow „Starter checks", ceo `backend/SecurityLab.slnx`),
a konkretno izvršavanje se upisuje u odeljak 4.

### 3.1 ACC-02 — upis studenta

| ID | Pretnja | Zahtev | Tok | Kontrola | Automatski test | Dokaz | Stanje |
|---|---|---|---|---|---|---|---|
| T01 | Neprijavljen pozivalac upisuje studenta | SEC-01, SEC-03 | F1, F2 | `RequireAccess(course.member.enroll)` pre handler-a; pozivalac samo iz `IIdentityContext` sa `AuthLevel.Active`; servis ponavlja proveru (2.1) | `MembershipEndpointAuthorizationTests.Unauthenticated_request_returns_401`, `MembershipServiceTests.Without_a_caller_the_result_is_unauthenticated`, `MembershipAuthorizationTests.Unauthenticated_caller_cannot_enroll_through_service` | HTTP i NUnit, CI | Urađeno |
| T02 | Student ili drugi nalog bez prava upisuje studente | SEC-01, 2.1 | F2, F3 | `EnrollCourseMemberPolicy`: samo aktivni nastavnik tog kursa ili administrator iz serverske konfiguracije | `MembershipEndpointAuthorizationTests.Student_request_returns_403`, `MembershipAuthorizationTests.Student_cannot_enroll_anyone`, `MembershipAuthorizationTests.Student_cannot_enroll_another_student_through_service` | HTTP i NUnit, CI | Urađeno |
| T03 | Nastavnik jednog kursa upisuje studente u drugi kurs | SEC-01 | F2, F3 | politika čita članstvo pozivaoca baš u traženom kursu | `MembershipAuthorizationTests.Teacher_of_another_course_is_denied`, `MembershipAuthorizationTests.Teacher_of_another_course_cannot_enroll_through_service`, `MembershipEndpointAuthorizationTests.Teacher_of_another_course_is_forbidden` | HTTP i NUnit, CI | Urađeno |
| T04 | Nastavnik koji je napustio kurs, ili blokiran administrator, i dalje upisuje | SEC-01, 2.1 | F2, F3 | pravo se čita iz baze pri svakom zahtevu, bez keša; neaktivan nalog se odbija | `MembershipAuthorizationTests.Teacher_who_left_course_is_denied`, `MembershipAuthorizationTests.Blocked_administrator_is_denied` | NUnit, CI | Urađeno |
| T05 | Pozivalac u telu zahteva podmetne ko upisuje (`enrolledBy`) | SEC-01 | F1 | telo zahteva ima samo `accountId`; aktera, vreme i korelacioni ID određuje server | `MembershipEndpointAuthorizationTests.Spoofed_enrolledBy_does_not_grant_permission`, `MembershipServiceTests.Enrollment_is_audited_with_server_side_actor_and_correlation_id` | HTTP i NUnit, CI | Urađeno |
| T06 | Isti nalog dobije dva aktivna upisa u isti kurs (ponovljen ili istovremen zahtev) | ACC-02 | F3, F6, F7 | provera u `MembershipService` i delimični jedinstveni indeks `UX_CourseMembers_Course_Account_Active` (samo `Status = 'Active'`); konflikt indeksa daje 409 `already_enrolled` | `MembershipServiceTests.Same_student_cannot_be_enrolled_twice`, `MembershipServiceTests.Duplicate_rejected_by_database_during_a_race_is_reported_as_already_enrolled`, `MembershipModelTests.Only_one_active_membership_per_course_and_account`, `MembershipPostgresTests.Second_active_membership_is_rejected_by_the_database`, `MembershipPostgresTests.Two_simultaneous_enrollments_create_only_one_membership` | NUnit i PostgreSQL (Testcontainers), CI | Urađeno |
| T07 | Upis u arhiviran ili nepostojeći kurs, i upis dok se kurs upravo arhivira | ACC-01, ACC-02 | F2, F6, F8 | provera kursa preko ACC-01 (`ICourseReader`); u transakciji upisa zaključavanje kursa (`ICourseEnrollmentLock`, `courses.lock_course_for_enrollment`) | `MembershipServiceTests.Archived_course_accepts_no_new_students`, `MembershipServiceTests.Unknown_course_is_rejected`, `CourseEnrollmentLockPostgresTests.Archive_holds_the_row_until_commit_or_waiter_cancellation`, `CourseEnrollmentLockPostgresTests.Missing_or_deleted_course_cannot_create_membership`, `MembershipEndpointAuthorizationTests.Locked_course_result_preserves_the_HTTP_contract` | NUnit, PostgreSQL i HTTP, CI | Urađeno |
| T08 | Upis blokiranog ili nepostojećeg naloga; saznavanje statusa tuđeg naloga iz odgovora | ACC-02, IDN-03 | F2, F5 | status naloga iz Identity modula (`IdentityAccountStatusReader`); oba slučaja daju isti odgovor 422 `account_not_eligible` | `MembershipServiceTests.Blocked_account_is_rejected`, `MembershipServiceTests.Unknown_account_is_rejected` | NUnit, CI | Delimično: isti HTTP odgovor za oba slučaja nije pokriven testom |
| T09 | Upis bez audit zapisa (promena prava bez traga) | AUD-01, 2.1 | F6, F9 | članstvo i `course.member.role.changed` u istoj PostgreSQL transakciji (`ITransactionalAuditWriter`); ako zapis nije `Recorded`, nema commit-a | `MembershipServiceTests.Without_an_audit_record_nothing_is_enrolled`, `CourseEnrollmentLockPostgresTests.Enrollment_holds_the_row_until_membership_and_audit_finish`, `MembershipAuditEventsTests.Enrollment_is_recorded_as_role_change_from_none_to_student` | NUnit i PostgreSQL, CI | Urađeno |
| T10 | Ispisan ili neupisan student i dalje dobija pristup sadržaju kursa | SEC-01, ACC-05 | F18, F21 | `StoreMembershipReader` čita bazu pri svakom zahtevu i vraća samo aktivno članstvo za tačan nalog i kurs | `StoreMembershipReaderTests.Student_who_left_loses_access_on_the_next_request`, `StoreMembershipReaderTests.Student_who_is_not_enrolled_cannot_open_the_lab`, `StoreMembershipReaderTests.Not_enrolled_account_has_no_membership` | NUnit, CI | Urađeno |
| T11 | Ispis ili ponovni upis briše istoriju članstva | 2.1, SEC-08 | F6 | zapis se nikad ne briše: ispis menja status u `Left`, a ponovni upis pravi novi red | `CourseMemberTests.Leave_keeps_the_record_and_marks_it_as_left`, `CourseMemberTests.Leave_twice_is_rejected_and_keeps_the_first_exit`, `MembershipPostgresTests.A_student_who_left_can_enroll_again_and_history_stays` | NUnit i PostgreSQL, CI | Urađeno |

### 3.2 ACC-07 — delegacije

| ID | Pretnja | Zahtev | Tok | Kontrola | Automatski test | Dokaz | Stanje |
|---|---|---|---|---|---|---|---|
| D01 | Neprijavljen pozivalac ili sesija koja čeka MFA dodeljuje delegaciju | SEC-01, SEC-03 | F10, F11 | `RequireAccess` na sve tri rute; pozivalac samo iz potpuno prijavljene sesije; radnje su `SessionBound` | `DelegationEndpointTests.Unauthenticated_request_returns_401`, `DelegationEndpointTests.Session_waiting_for_MFA_cannot_grant`, `GrantDelegationServiceTests.Unauthenticated_caller_is_rejected` | HTTP (Development i Production) i NUnit, CI | Urađeno |
| D02 | Saradnik sam sebi ili drugima daje prava; student upravlja delegacijama | SEC-01, ACC-07 | F11, F23 | `ManageCourseDelegationsPolicy`: samo aktivni nastavnik tog kursa ili administrator | `DelegationAuthorizationTests.Assistant_cannot_grant_to_anyone_including_self`, `DelegationAuthorizationTests.Student_is_denied`, `DelegationEndpointTests.Student_and_assistant_cannot_grant` | HTTP i NUnit, CI | Urađeno |
| D03 | Nastavnik drugog kursa dodeljuje ili čita delegacije | SEC-01 | F11, F23 | politika proverava članstvo u traženom kursu | `DelegationAuthorizationTests.Teacher_of_another_course_is_denied`, `DelegationEndpointTests.Teacher_of_another_course_cannot_read_or_grant` | HTTP i NUnit, CI | Urađeno |
| D04 | Nastavnik koji je napustio kurs ili je blokiran i dalje upravlja delegacijama | SEC-01, 2.1 | F11, F23 | pravo se čita pri svakom zahtevu, bez keša | `DelegationAuthorizationTests.Teacher_who_left_the_course_is_denied_on_the_next_request`, `DelegationAuthorizationTests.Blocked_teacher_is_denied` | NUnit, CI | Urađeno |
| D05 | Nastavnik delegira sam sebi ili predaje radnju koja ne sme da se delegira (upis studenata, davanje delegacija) | SEC-05, ACC-07 | F10, F11 | dozvoljena je samo radnja iz `DelegationActions.Delegable` (`audit.events.read`, tačno poređenje); primalac mora biti različit od davaoca | `GrantDelegationServiceTests.Teacher_cannot_delegate_to_self`, `GrantDelegationServiceTests.Action_that_cannot_be_delegated_is_rejected`, `DelegationFoundationTests.Other_actions_cannot_be_delegated`, `DelegationEndpointTests.Action_that_cannot_be_delegated_returns_400` | HTTP i NUnit, CI | Urađeno |
| D06 | IDOR: opoziv ili čitanje delegacije drugog kursa podmetanjem ID-ja | SEC-01 | F10, F12, F24 | upit uvek traži i `courseId` i `delegationId`; tuđa delegacija daje isti odgovor kao nepostojeća (404) | `RevokeAndListDelegationTests.Delegation_of_another_course_looks_like_a_missing_one`, `RevokeAndListDelegationTests.List_returns_only_delegations_of_the_course_with_history`, `DelegationPostgresTests.Delegation_of_another_course_is_not_found`, `DelegationEndpointTests.Unknown_delegation_returns_404` | NUnit, PostgreSQL i HTTP, CI | Urađeno |
| D07 | Delegacija nalogu koji nije saradnik kursa (student, spoljni nalog) ili je blokiran | ACC-07 | F11, F23 | primalac mora imati aktivno članstvo `Assistant` u tom kursu i aktivan nalog; svi slučajevi daju isti odgovor 422 `grantee_not_eligible` | `GrantDelegationServiceTests.Student_or_outsider_cannot_receive_a_delegation`, `GrantDelegationServiceTests.Blocked_assistant_cannot_receive_a_delegation` | NUnit, CI | Urađeno |
| D08 | Delegacija bez kraja ili sa rokom u prošlosti | SEC-05, ACC-07 | F10, F25 | rok mora biti posle trenutka dodele i najviše 90 dana od nje; trenutak dodele određuje server | `GrantDelegationServiceTests.Expiry_in_the_past_or_too_far_is_rejected`, `CourseDelegationTests.Grant_rejects_expiry_that_is_not_in_the_future` | NUnit, CI | Urađeno |
| D09 | Saradnik koristi isteklu delegaciju (kriterijum ACC-07) | ACC-07, OPS-09 | F19, F20, F21 | `ActiveActionsAsync` vraća samo delegacije za koje važi `GrantedAt <= now < ExpiresAt`, po serverskom UTC vremenu, pri svakom zahtevu, bez keša | `DelegatedAccessTests.Assistant_with_delegation_has_access_until_expiry_then_loses_it`, `CourseDelegationTests.Delegation_expires_exactly_at_expires_at`, `DelegationPostgresTests.Grant_is_stored_with_one_audit_record_and_works_only_until_expiry`, `DelegationAcceptancePostgresTests.Access_ends_at_expiry_and_every_change_is_recorded`, `DelegatedAuditReadHttpTests.Assistant_reads_course_audit_only_while_the_delegation_is_valid` | NUnit, PostgreSQL i HTTP (Production host), CI | Urađeno |
| D10 | Saradnik koristi opozvanu delegaciju | ACC-07 | F12, F19 | opoziv upisuje `RevokedAt` i `RevokedBy`; provera ga uvažava već na sledećem zahtevu | `DelegatedAccessTests.Revoked_delegation_stops_access_on_the_next_request`, `DelegationPostgresTests.Revoke_ends_access_keeps_history_and_cannot_be_repeated`, `DelegatedAuditReadHttpTests.Assistant_reads_course_audit_only_while_the_delegation_is_valid` | NUnit, PostgreSQL i HTTP, CI | Urađeno |
| D11 | Klijent menja vreme (sat pregledača ili polje u zahtevu) da bi produžio ili ranije započeo delegaciju | OPS-09 | F10, F20, F25 | telo zahteva nema `GrantedAt`; sva poređenja koriste serversko UTC vreme (`TimeProvider`); pristup važi tek od `GrantedAt` | `CourseDelegationTests.Grant_records_who_what_and_until_when`, `CourseDelegationTests.Times_are_stored_in_utc`, `DelegationFoundationTests.Delegation_grants_access_only_from_GrantedAt_until_expiry`, `DelegationPostgresTests.Access_starts_at_GrantedAt` | NUnit i PostgreSQL, CI | Urađeno |
| D12 | Delegacija se iskoristi u drugom kursu ili za drugu radnju, ili prava dobije neko ko nije saradnik | SEC-01, ACC-07 | F18, F19 | čitanje po kursu i primaocu; delegirane radnje samo za ulogu `Assistant`; Access poredi tačan naziv radnje | `DelegatedAccessTests.Delegation_works_only_in_its_own_course`, `DelegatedAccessTests.Delegation_of_one_action_does_not_give_another`, `DelegatedAccessTests.Only_assistants_receive_delegated_actions` | NUnit, CI | Urađeno |
| D13 | Saradnik koji je napustio kurs zadržava delegirana prava | ACC-07 | F18, F21 | bez aktivnog članstva čitač vraća `null`, pa se delegacije i ne čitaju | `DelegatedAccessTests.Assistant_who_left_the_course_loses_delegated_access` | NUnit, CI | Urađeno |
| D14 | Dve aktivne delegacije iste radnje, pa opoziv jedne ne ukida pristup | ACC-07 | F12 | provera pod `pg_advisory_xact_lock` po kursu, saradniku i radnji; duplikat daje 409 `delegation_already_active` | `GrantDelegationServiceTests.Same_action_cannot_be_active_twice_for_the_same_assistant`, `DelegationPostgresTests.Second_active_grant_of_the_same_action_is_rejected_and_not_audited`, `DelegationPostgresTests.Two_simultaneous_grants_of_the_same_action_store_only_one`, `DelegationEndpointTests.Same_action_twice_for_the_same_assistant_returns_409` | NUnit, PostgreSQL i HTTP, CI | Urađeno |
| D15 | Dodela, opoziv ili istek bez audit zapisa; poricanje ko je promenio pravo | ACC-07, AUD-01 | F14, F29 | promena i audit u istoj transakciji; akter i korelacioni ID sa servera; istek beleži pozadinski posao kao akter `Service`, tačno jednom | `GrantDelegationServiceTests.Without_an_audit_record_nothing_is_granted`, `GrantDelegationServiceTests.Grant_is_audited_with_the_server_side_actor_and_correlation_id`, `RevokeAndListDelegationTests.Without_an_audit_record_nothing_is_revoked`, `DelegationPostgresTests.Without_an_audit_record_the_grant_is_rolled_back`, `DelegationPostgresTests.Expiry_is_recorded_once_with_a_service_actor`, `DelegationExpiryRecorderTests.When_audit_is_unavailable_nothing_is_marked_and_the_next_round_retries` | NUnit i PostgreSQL, CI | Urađeno |
| D16 | Istovremeni opoziv i istek, ili dva opoziva, ostave dvostruk ili protivrečan trag | AUD-01 | F12, F28 | uslovni UPDATE (`RevokedAt IS NULL AND ExpiryRecordedAt IS NULL`) u istoj transakciji sa auditom; upisan istek je konačan | `DelegationPostgresTests.Two_simultaneous_revokes_succeed_only_once`, `DelegationPostgresTests.Simultaneous_revoke_and_expiry_record_leave_exactly_one_audit_event`, `DelegationPostgresTests.Recorded_expiry_blocks_a_late_revoke`, `DelegationFoundationTests.Recorded_expiry_cannot_be_revoked_even_with_an_earlier_clock` | NUnit i PostgreSQL, CI | Urađeno |
| D17 | Pozadinski posao za istek obori API ili ga preoptereti | 7.1 | F26–F29 | najviše 100 delegacija po krugu, krug na 5 minuta; bez connection string-a se ne pokreće; kad baza ne radi, pokušava u sledećem krugu; gasi se bez izuzetka | `DelegationExpiryRecorderTests.One_round_records_at_most_100_delegations_and_the_rest_in_the_next_round`, `DelegationExpiryRecorderTests.Runs_every_five_minutes`, `DelegationExpiryRecorderTests.Without_a_membership_connection_string_the_service_does_not_run`, `DelegationExpiryRecorderTests.Unavailable_database_records_nothing_and_the_next_round_retries`, `DelegationExpiryRecorderTests.Cancelled_round_stops_without_an_exception` | NUnit, CI | Urađeno |

### 3.3 Zajedničko

| ID | Pretnja | Zahtev | Tok | Kontrola | Automatski test | Dokaz | Stanje |
|---|---|---|---|---|---|---|---|
| Z01 | Kad baza ili drugi izvor ne radi, zahtev dobije pristup, ili se kvar prikaže kao „nije upisan" ili „nema delegacija" (pa prođe dupli upis ili se vrati prazna lista) | SEC-01, ACC-05 | F3, F18, F19, F21, F24 | čitanja vraćaju `ReadResult` sa `Unavailable` ili `Failed`; politike tada odbijaju; čitač vraća `null`, a kad ne radi samo čitanje delegacija, vraća ulogu bez delegiranih radnji; posle autorizacije odgovor je 503 ili 500 | `MembershipServiceTests.Unavailable_membership_store_is_not_reported_as_not_enrolled`, `MembershipAuthorizationTests.Teacher_is_denied_while_the_membership_database_is_unavailable`, `StoreMembershipReaderTests.Enrolled_student_is_denied_while_the_database_is_unavailable`, `DelegatedAccessTests.Unavailable_delegation_store_denies_delegated_access_but_keeps_roles`, `RevokeAndListDelegationTests.List_from_an_unavailable_database_is_not_an_empty_list`, `DelegationEndpointTests.Without_a_connection_string_authorization_fails_closed_with_403`, `DelegationEndpointTests.Without_a_connection_string_delegations_return_503_after_authorization`, `MembershipUnavailableDatabaseTests.Enrollment_into_an_unreachable_database_returns_unavailable` | NUnit i HTTP, CI | Urađeno |
| Z02 | Radnja bez registrovane politike propusti zahtev | ACC-05 | F2, F11 | podrazumevano odbijanje (ACC-05): radnja bez politike se odbija; politika odbija i pogrešnu radnju | `MembershipServiceTests.Without_a_registered_policy_nobody_can_enroll`, `DelegationAuthorizationTests.Without_registered_policy_everyone_is_denied_ACC05`, `GrantDelegationServiceTests.Without_policy_everyone_is_denied_and_nothing_is_stored`, `MembershipAuthorizationTests.Wrong_action_is_denied` | NUnit, CI | Urađeno |
| Z03 | ID-jevi naloga, poruke izuzetaka ili detalji baze iscure u log ili u odgovor | SEC-02, AUD-03 | F5, F8, F13 | odgovor greške ima kod greške i `correlationId`, bez detalja iz baze; log ima naziv izvora, operaciju, tip greške i korelacioni ID, bez ID-jeva naloga, poruka i SQL-a | `MembershipServiceTests.Unavailable_database_is_reported_as_unavailable_and_logged`, `StoreMembershipReaderTests.Unavailable_database_denies_without_an_exception_and_is_logged`, `GrantDelegationServiceTests.Unavailable_account_source_is_not_reported_as_ineligible_grantee`, `DelegationUnavailableDatabaseTests.Assistant_keeps_the_role_but_gets_no_delegated_actions_while_delegations_are_unavailable`, `MembershipServiceTests.Database_defect_is_reported_as_failed_not_unavailable` | NUnit, CI | Delimično: `IdentityAccountStatusReader` još upisuje ceo izuzetak u log |
| Z04 | Probni nalozi, kursevi ili delegacije dospeju van lokalnog okruženja | 7.1 | — | `DelegationDevelopmentDemoSeed` radi samo u Development-u i samo uz izričitu zastavicu; van Development-a nema probnih kurseva, a Access čita članstvo iz baze; `scripts/team10/seed.sql` je ručna skripta samo za lokalnu bazu | `DelegationDevelopmentDemoSeedTests.Seed_is_registered_only_in_development`, `DelegationDevelopmentDemoSeedTests.Seed_is_off_unless_explicitly_enabled`, `MembershipCompositionTests.Outside_development_no_course_is_known_fail_closed`, `MembershipCompositionTests.Outside_development_access_checks_use_the_membership_database`, `MembershipCompositionTests.Without_an_environment_the_module_is_registered_as_in_production` | NUnit, CI | Urađeno |
| Z05 | CSRF: upis, dodela ili opoziv sa drugog sajta preko kolačića prijavljenog nastavnika | SEC-03 | F1, F10 | platformska CSRF zaštita (SEC-03) na POST rutama; testovi rade sa pravom sesijom i CSRF tokenom | nema negativnog testa u `Platform.Membership.Tests`; demo skripta proverava upis bez tokena (A7: 403 `csrf_invalid`) | demo skripta | Delimično: dodati automatski test bez CSRF tokena |
| Z06 | Veliki broj zahteva za upis ili dodelu iscrpi resurse | SEC-04, 7.1 | F1, F10 | rute traže potpuno prijavljenog nastavnika ili administratora, a posao za istek je ograničen (D17); posebnog ograničenja broja zahteva na rutama modula nema | — | — | Otvoreno |

## 4. Zapis izvršavanja

Po odeljku 8.1 dokaz čine ime testa, datum, verzija koda i izvršni rezultat. Imena testova su u tabeli; pre KT2 i
pre odbrane upišite poslednje izvršavanje:

| Datum | Commit | Gde je pokrenuto | Rezultat |
|---|---|---|---|
| | | | |

Najlakše je otvoriti GitHub Actions pokretanje za poslednji commit PR-a i prepisati datum, commit i rezultat, uz
link. Lokalno (testovi sa PostgreSQL-om traže Docker):

```
dotnet test backend/Platform.Membership.Tests --logger "trx;LogFileName=team10-pretnje.trx"
```

Samo testovi za glavni kriterijum ACC-07 (pristup prestaje istekom i opozivom):

```
dotnet test backend/Platform.Membership.Tests --filter "FullyQualifiedName~DelegatedAuditReadHttpTests|FullyQualifiedName~DelegationAcceptancePostgresTests"
```

## 5. Otvorene stavke

| Red | Šta fali | Predlog |
|---|---|---|
| Z05 | Negativni test bez CSRF tokena za rute upisa i delegacija | HTTP test po uzoru na `DelegationEndpointTests`, bez zaglavlja `X-CSRF-TOKEN`, koji očekuje 403 i proverava da ništa nije upisano |
| Z06 | Ograničenje broja zahteva (SEC-04) na rutama upisa i delegacija | limit po nalogu, kao kod prijave i AUD-06 rute |
| Z03 | `IdentityAccountStatusReader` upisuje ceo izuzetak u log | beležiti samo operaciju i tip greške, kao `EfMembershipStore` |
| T08, D07 | Isti HTTP odgovor (422) za nepostojeći, neaktivan i neodgovarajući nalog nije pokriven testom | HTTP test koji poredi odgovore |
| T01 | Sesija koja čeka MFA testirana je samo na rutama delegacija (D01) | isti test za `POST /api/courses/{courseId}/members` |

## 6. Napomene

- U Development-u centralni Access koristi probni čitač drugog tima, a ne `StoreMembershipReader`. Kontrole D09–D13 se
  zato dokazuju testovima; `DelegatedAuditReadHttpTests` ih proverava na Production hostu sa pravom bazom.
- Pristup prestaje tačno u `ExpiresAt`. Audit zapis o isteku stiže najkasnije 5 minuta kasnije (D15, D17) i ne
  produžava pravo.
- Kad se doda kontrola ili test, dopuniti odgovarajući red. ID-jevi se ne menjaju i ne koriste se ponovo.
