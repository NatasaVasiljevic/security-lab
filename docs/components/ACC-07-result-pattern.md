# ACC-07: Result pattern umesto izuzetaka (#323)

**Tim:** 10 · **Modul:** `Platform.Membership` (ACC-07, privremene delegacije u kursu)

Ista pravila kao za ACC-02 (`ACC-02-result-pattern.md`): očekivane greške se vraćaju kao vrednost,
a ne bacaju. Kod delegacija ne sadrži `throw` ni pomoćne metode koje bacaju (`ThrowIfNull`,
`ThrowIfCancellationRequested`). Izuzetak biblioteke (Npgsql/EF) hvata se samo na granici sa bazom,
u `EfDelegationStore`, preko istog pravila kao u ACC-02 (`DatabaseFailures`). Otkazivanje
(`OperationCanceledException`) se ne hvata.

Domen delegacija koristi iste tipove kao domen članstva: `MemberResult`, `MemberResult<T>` i
`MemberError`. Čitanja vraćaju `ReadResult<T>` sa `ReadStatus` `Found`, `NotFound`, `Unavailable`
ili `Failed`, pa aplikacioni sloj (servisi, politika, čitač članstva, pozadinski posao) nema `try/catch`.

## Šta je promenjeno

| Mesto | Ranije | Sada |
|---|---|---|
| `CourseDelegation.Grant` | `ArgumentException`, `ArgumentOutOfRangeException` | `MemberResult<CourseDelegation>`: `CourseRequired`, `AccountRequired`, `ActorRequired`, `SelfDelegation`, `ActionRequired`, `ExpiryNotInFuture` |
| `CourseDelegation.Revoke` | `ArgumentException`, `InvalidOperationException` | `MemberResult`: `ActorRequired`, `NotActive`; odbijen opoziv ne menja zapis |
| `CourseDelegation.MarkExpiryRecorded` | `InvalidOperationException` | `MemberResult`: `NotExpired`, `ExpiryAlreadyRecorded` |
| `DelegationAuditEvents` | `ThrowIfNull` | bez provere; skladište proverava ulaz pre poziva |
| `IDelegationStore` (čitanja) | `CourseDelegation?`, lista, skup radnji; greška baze izlazi kao izuzetak | `ReadResult<T>`; pad baze je `Unavailable`, a ne "ne postoji" ili "nema delegacija" |
| `IDelegationStore.AddAsync` | `bool`; `ThrowIfNull` | `AddDelegationResult`: `Added`, `AlreadyActive`, `AuditUnavailable`, `Unavailable`, `Failed` |
| `IDelegationStore.RevokeAsync` | `ThrowIfNull`; greška baze izlazi kao izuzetak | `RevokeDelegationResult` dobija `Unavailable` i `Failed` |
| `IDelegationStore.RecordExpiryAsync` | `bool`; `ThrowIfNull` | `RecordExpiryResult`: `Recorded`, `NotPending`, `AuditUnavailable`, `Unavailable`, `Failed` |
| `EfDelegationStore` | greška baze izlazi kao izuzetak | hvata je na granici (`DatabaseFailures`, kao `EfMembershipStore`); `Failed` se beleži kao greška sa operacijom i tipom greške, bez poruke |
| `GrantDelegationService` | čitanje kursa, naloga i članstva preko `null` | `ReadResult` iz ACC-02; nedostupan izvor → `Unavailable` (503), greška izvora → `Failed` (500), uz log |
| `RevokeDelegationService`, `ListDelegationsService` | pad baze → izuzetak (500) | `Unavailable` (503) ili `Failed` (500), uz log; pregled pri padu baze nije prazna lista |
| `ManageCourseDelegationsPolicy` | pad baze izlazi do Access-a (`PolicyError`) | odbijanje (`false`) i upozorenje u log-u, kao `EnrollCourseMemberPolicy` |
| `StoreMembershipReader` | pad baze delegacija izlazi kao izuzetak | članstvo bez delegiranih radnji (fail-closed) i upozorenje u log-u |
| `DelegationExpiryRecorder` | `ThrowIfCancellationRequested`, `catch` + `throw;`, `catch (Exception)` oko svega | bez `try/catch` i `throw`; nedostupna baza → upozorenje i novi pokušaj; bez `ConnectionStrings:Membership` posao se ne pokreće (upozorenje); gašenje bez izuzetka (`ConfigureAwaitOptions.SuppressThrowing`) |
| `DelegationEndpoints` | — | `DelegationOutcome.Failed` → 500 `unexpected` |

HTTP odgovori za postojeće ishode su isti. Novo je samo to da nedostupna baza daje 503 `unavailable`
(sa `correlationId`, bez detalja greške) umesto 500, a greška baze koja nije nedostupnost 500 `unexpected`.

## Ugovori Tima 3: `StoreMembershipReader` i `ManageCourseDelegationsPolicy`

Ugovor `IMembershipReader` vraća `CourseMembership?`, a `IAccessPolicy` vraća `bool`; nijedan nema
vrednost za "nedostupno". Zato:

- `ManageCourseDelegationsPolicy` pad baze članstva vraća kao odbijanje (`false`), uz upozorenje u
  log-u koje ga razlikuje od "nije nastavnik" (isto kao `EnrollCourseMemberPolicy`).
- `StoreMembershipReader` pad baze članstva vraća kao `null` (kao u ACC-02). Ako ne radi samo
  čitanje delegacija, članstvo se vraća bez delegiranih radnji: asistent zadržava svoju ulogu, a
  delegirana radnja se odbija (fail-closed). Upozorenje u log-u nema ID-jeve naloga ni kursa.

## Pozadinski posao za istek

Skladište više ne baca, pa `DelegationExpiryRecorder` nema `try/catch` ni `throw`. Nedostupna baza ili
audit ostavljaju delegaciju bez `ExpiryRecordedAt`, pa je sledeći krug ponovo pokušava. Otkazani krug
(gašenje aplikacije) staje bez izuzetka.

Kad `ConnectionStrings:Membership` nije podešen (većina API test hostova), posao se ne pokreće i to
beleži upozorenjem, isto kao `MembershipDevelopmentSeed`. To je provera unapred, a ne `catch`: bez nje
bi Npgsql bacio `InvalidOperationException`, a izuzetak iz pozadinskog posla gasi ceo API
(`BackgroundServiceExceptionBehavior.StopHost`). Neispravan connection string i dalje zaustavlja
aplikaciju, što #323 dozvoljava za neispravnu konfiguraciju.

## Izmene posle review-a #441 (Tim 3)

| Tačka review-a | Izmena | Test |
|---|---|---|
| 1. Validna sesija ne prolazi na ACC-07 rutama | `course.member.delegation.grant/revoke/read` su u `IdentityAccessActions.SessionBound`; `IdentitySessionSubjectProvider` čuva potvrđenu sesiju za radnje iz `HandlerReadsSession`, a `DelegationEndpoints` čita pozivaoca iz `IIdentityContext` (isto kao ACC-02 na `main`-u). Access i handler vide isti identitet u svim okruženjima. | `DelegationEndpointTests` (prava sesija + CSRF, Development i Production; MFA na čekanju → 401) |
| 2. Dodela van Development-a vraća 404 | Rešeno na `main`-u: `Program.cs` koristi `Team21CourseReader` nad `ICourseEnrollmentPolicy` (ACC-01). | `DelegationEndpointTests.Grant_follows_the_ACC01_course_state`: kroz pravi `Team21CourseReader` aktivan kurs → 201, arhiviran → 409, nepostojeći → 404, nedostupan izvor → 503 |
| 3. Delegirane radnje se ne proveravaju na pravim operacijama | `DelegationActions.Delegable` je sužen na `audit.events.read`. Na zajedničkom kandidatu je AUD-06 ruta `GET /api/courses/{courseId}/audit-events`: S-15 servis Tima 12 (#450, spojen bez izmena) i tanak HTTP adapter (`Platform.Api/Modules/Audit/CourseAuditEventsEndpoint.cs`) koji samo mapira S-15 rezultate. `lab.read`, `attempt.read.course` i `attempt.review` se odbijaju (400 `invalid_input`), jer LAB i ACC-04 rute delegaciju još ne prihvataju. Vidi „Zajednički kandidat sa AUD-06" ispod. | `DelegatedAuditReadHttpTests` (HTTP, prave sesije, PostgreSQL); `DelegationFoundationTests`, `GrantDelegationServiceTests`; `DelegationAcceptancePostgresTests` |
| 4. Opoziv i istek oba u auditu | Opoziv traži `ExpiryRecordedAt IS NULL` (kao što zapis isteka traži `RevokedAt IS NULL`); u domenu je upisan istek konačan (`StateAt`). Provera pristupa ima donju granicu `GrantedAt <= now` (`GrantsAccessAt`, `ActiveActionsAsync`). | `DelegationPostgresTests`: kasni opoziv posle upisanog isteka, istovremeni opoziv i istek (tačno jedan audit događaj), pristup od `GrantedAt`; `DelegationFoundationTests` |
| Log bez sirovog izuzetka | `EfDelegationStore` i `EfMembershipStore` beleže samo operaciju i tip greške (kao `Team21CourseReader`). | — |
| HTTP ishod bez connection string-a | `EfDelegationStore` bez `ConnectionStrings:Membership` vraća `Unavailable` pre pristupa bazi (kao `EfMembershipStore`), bez izuzetka iz Npgsql-a. | `DelegationUnavailableDatabaseTests` (svih 7 operacija); `DelegationEndpointTests`: 503 posle autorizacije, 403 tokom nje |
| 403 / 503 / 500 i ista baza | Odeljci „HTTP odgovori kad baza ne radi" i „Deployment: jedna baza" ispod. | — |

Dodatno (nije u review-u): ista radnja ne može dvaput da bude aktivna za istog asistenta u kursu, jer
opoziv jedne inače ne bi ukinuo pristup. `EfDelegationStore.AddAsync` proverava to pod
`pg_advisory_xact_lock` (kao `PostgresLaboratoryStore`) i vraća `AddDelegationResult.AlreadyActive`,
što je HTTP 409 `delegation_already_active`. Testovi: `GrantDelegationServiceTests`,
`DelegationPostgresTests` (i osam istovremenih dodela), `DelegationEndpointTests`.

### Zajednički kandidat sa AUD-06 (tačka 3)

ACC-07 nudi samo radnju čija prava operacija prihvata delegaciju, da nastavnik ne bi dao pravo koje
ništa ne otvara. Danas je to samo `audit.events.read`. Da bi se ta operacija videla kroz API, ova grana
je zajednički kandidat:

| Deo | Odakle | Šta radi |
|---|---|---|
| S-15 `ICourseAuditViewQueryService` | #450 (Tim 12), spojeno bez izmena | Na svaki poziv razrešava pozivaoca iz sesije, ponovo pita Access za `audit.events.read`, čita jednu stranu (S-07), beleži `audit.events.viewed` i tek onda vraća stranu. |
| S-14 HTTP adapter `CourseAuditEventsEndpoint` | ova grana (`Platform.Api/Modules/Audit`) | `RequireAccess(audit.events.read, course, courseId)` pre handler-a; mapira S-15: Ok 200 (`no-store`), Unauthenticated 401, Forbidden 403, Invalid 400, Unavailable 503. Bez izuzetaka, bez detalja iz baze. |
| `Program.cs` | dva reda | `AddCourseAuditViewQueries()` posle `AddAudit(...)` i `MapCourseAuditEvents()` posle `MapMembershipAsync()`. |

`DelegatedAuditReadHttpTests` (Production host, prave sesije i CSRF, PostgreSQL za Membership i Audit u
istoj bazi): bez delegacije 403; posle dodele asistent dobija audit stranu kursa (sa zapisom dodele);
posle opoziva 403; nova dodela 200, posle isteka 403; posao za istek ga beleži tačno jednom; nastavnik
kroz isti API vidi obe dodele, opoziv, istek i asistentove preglede (`audit.events.viewed`).
Ruta i S-15 su deo Tima 12: adapter prati tabelu iz `docs/components/audit/S15-COURSE-AUDIT-VIEW-QUERY.md`
i Tim 12 ga može zameniti svojom S-14 implementacijom bez izmena u ACC-07.

Radnje koje ACC-07 još ne nudi:

| Radnja | Zašto još nije ponuđena |
|---|---|
| `lab.read` | `GET /api/laboratories/{id}` traži `laboratory.read` (`LaboratoriesEndpoints.cs`), a ne `lab.read`. |
| `attempt.read.course`, `attempt.review` | `SharedMembershipAdapter` (ACC-04) pretvara članstvo u `MembershipSnapshot` bez `DelegatedActions`, pa `AttemptPolicy` ne vidi delegaciju; `attempt.review` nema rutu. |

Kad vlasnik rute omogući da njegova provera prihvati delegaciju asistenta (preko
`CourseMembership.DelegatedActions` iz `IMembershipReader`), dodaje svoju radnju u
`DelegationActions.Delegable` i u `DelegationFoundationTests`, uz test svoje rute sa delegacijom.
Ostatak ACC-07 (dodela, opoziv, istek, audit, 409 za duplikat) radi za svaku radnju bez izmena.

## HTTP odgovori kad baza ne radi

Isti izvor greške daje različit odgovor, zavisno od toga **kada** se desi:

| Kada baza ne radi | Ko odgovara | HTTP | Zašto |
|---|---|---|---|
| Tokom provere prava (politika čita članstvo: `ManageCourseDelegationsPolicy`, `EnrollCourseMemberPolicy`) | Access middleware (ACC-05) | **403**, generički | Politika vraća `bool`, bez vrednosti „nedostupno". Odbijanje je fail-closed i ne otkriva da li je razlog nedostatak prava ili pad baze. Upozorenje u log-u ih razlikuje. |
| Posle provere prava (servis čita kurs, članstvo, nalog ili delegacije) | `DelegationEndpoints` / `MembershipEndpoints` | **503** `unavailable` | Pozivalac ima pravo, a izvor trenutno ne odgovara; zahtev može da se ponovi. |
| Greška baze koja nije nedostupnost (npr. 42703, nepostojeća kolona) | isto | **500** `unexpected` | Defekt, ne ispad. U log ide operacija i tip greške, bez poruke i SQL-a. |
| Bez `ConnectionStrings:Membership` | isto kao gore | 403 tokom provere prava, 503 posle | Skladišta vraćaju `Unavailable` pre pristupa bazi, bez izuzetka. |

Odgovori dodele, opoziva i pregleda delegacija:

| Ishod | HTTP | `error` |
|---|---|---|
| Nema prijavljene sesije (ili MFA na čekanju) | 401 | Access (`ProblemDetails`) |
| Nema prava ili baza ne radi tokom provere prava | 403 | Access (`ProblemDetails`) |
| Neispravan ulaz (radnja koja se ne delegira, rok u prošlosti ili predug, delegacija sebi) | 400 | `invalid_input` |
| Kurs ili delegacija ne postoji | 404 | `not_found` |
| Kurs je arhiviran | 409 | `course_archived` |
| Delegacija više nije aktivna (opozvana ili istekla) | 409 | `delegation_not_active` |
| Ista radnja je istom asistentu već aktivna | 409 | `delegation_already_active` |
| Primalac nije aktivan asistent kursa | 422 | `grantee_not_eligible` |
| Izvor ne odgovara posle provere prava | 503 | `unavailable` |
| Greška baze koja nije nedostupnost | 500 | `unexpected` |

Svaki odgovor greške ima `correlationId` (isti kao u zaglavlju `X-Correlation-ID`), bez detalja iz baze.

## Deployment: jedna baza

Upis i promena prava idu u istu PostgreSQL transakciju sa audit zapisom (S11-06 Tima 12), pa
**šema `membership` i audit šema moraju biti u istoj bazi**, na koju pokazuje `ConnectionStrings:Membership`.
Upis studenta (ACC-02) u istoj transakciji zaključava kurs funkcijom Tima 21
`courses.lock_course_for_enrollment`, pa je i **šema `courses` u toj istoj bazi**. Ako je neka šema u drugoj
bazi, upis i dodela vraćaju `Unavailable` ili `Failed` (nema delimičnog upisa bez audita).

## Uticaj na druge timove

- Tipovi delegacija (`CourseDelegation`, `IDelegationStore`, servisi) koriste se samo u
  `Platform.Membership` i `Platform.Api/Modules/Membership`.
- Integraciona grana za ACC-08 (#409) ima stariju verziju `StoreMembershipReader`-a i skladišta.
  ACC-08 ne poziva `IDelegationStore` direktno, nego čita `CourseMembership.DelegatedActions` preko
  `IMembershipReader`, pa mu ovaj refaktor ne menja ugovor. Fajlovi delegacija više nisu identični
  onima iz #409: kad se ACC-07 i ACC-08 sretnu u `main`-u, u tim fajlovima važi verzija iz ACC-07.

## Lokalna demonstracija (Development, privremeno dok ACC-03 nema vlasnika)

ACC-03 (dodela nastavnika i saradnika) nije dodeljen nijednom timu, a ACC-02 upisuje samo studente, pa
asistent ne može da se doda kroz API. Za lokalni prikaz dodele, pregleda i opoziva delegacije postoji
probni seed `DelegationDevelopmentDemoSeed` (samo Development, podrazumevano isključen):

| Šta | Vrednost |
| --- | --- |
| Kurs | `WEB-2026` (`21000000-0000-0000-0000-000000000002`), iz probnih kurseva Tima 21 |
| Nastavnik | `teacher@example.com` (`44444444-4444-4444-4444-444444444444`) |
| Saradnik (asistent) | `student@example.com` (`22222222-2222-2222-2222-222222222222`) |

Uloga važi po kursu: isti nalog ostaje student za demo upisa u `OIB-2026` (Tim 21, M1-07), pa se ta dva
prikaza ne sudaraju. Za poseban nalog `assistant@example.com` trebalo bi menjati `DevelopmentAccountSeeder`
i testove Identity tima (OPS-01), pa je izabran postojeći nalog.

Uključivanje, uz podešavanje iz README-a Tima 21 (ista baza za Courses, Membership i Audit, M1-08 lock):

```
Team21__DemoSeed__Enabled=true
Membership__Development__SeedDelegationDemo=true
```

Seed upisuje kroz pravi ACC-02 store (lock kursa i audit u istoj transakciji). Postojeće članstvo se ne
menja, a opozvano se ne vraća. Ako nalog, kurs, connection string ili baza nedostaju, ostaje samo
upozorenje u log-u i API se normalno pokreće.

Prikaz: prijava kao `teacher@example.com` (sa MFA), pa sa sesijom i CSRF tokenom, kao za ACC-02:

1. `POST /api/courses/21000000-0000-0000-0000-000000000002/delegations` sa
   `{"granteeId":"22222222-2222-2222-2222-222222222222","action":"audit.events.read","expiresAt":"<za 7 dana, UTC>"}` daje `201`.
2. Isti zahtev još jednom daje `409 delegation_already_active`.
3. `GET /api/courses/21000000-0000-0000-0000-000000000002/delegations` prikazuje delegaciju.
4. `POST .../delegations/{delegationId}/revoke` daje `204`, a lista je prikazuje kao opozvanu.

Probni podaci služe samo ACC-07 rutama. U Development-u centralni Access čita LAB-ov probni
`IMembershipReader`, koji ne zna za delegacije, pa se delegirani pristup lokalno ne vidi; van
Development-a ga daje `StoreMembershipReader`. Kad ACC-03 dobije vlasnika, seed i njegova
registracija u `MembershipApiExtensions` se brišu.

## Provera

- `CourseDelegationTests`, `DelegationFoundationTests`: greške domena kao kodovi; odbijena promena ne menja zapis.
- `DelegationUnavailableDatabaseTests`: baza koja ne odgovara (`127.0.0.1:1`, bez Docker-a) daje
  `Unavailable` za svaku operaciju, bez izuzetka; asistent tada zadržava ulogu bez delegiranih radnji.
- `GrantDelegationServiceTests`: nedostupan izvor kursa, članstva, naloga ili skladišta daje
  `Unavailable`, a ne `CourseNotFound` ili `GranteeNotEligible`; greška baze daje `Failed`; log bez ID-jeva naloga.
- `RevokeAndListDelegationTests`: opoziv i pregled pri padu baze daju `Unavailable`/`Failed`, a ne praznu listu.
- `DelegationAuthorizationTests`: politika odbija kada baza članstva ne radi.
- `DelegatedAccessTests`: pri padu baze delegacija delegirana radnja se odbija, a uloge ostaju.
- `DelegationExpiryRecorderTests`: nedostupna baza ne upisuje ništa i sledeći krug pokušava ponovo;
  otkazani krug staje bez izuzetka; bez connection string-a posao se ne pokreće i ne dira bazu;
  servis se i dalje čisto zaustavlja.
- `DelegationPostgresTests`, `DelegationAcceptancePostgresTests`: novi tipovi rezultata na pravoj bazi.
- `DelegatedAuditReadHttpTests`: AUD-06 ruta na zajedničkom kandidatu, asistent čita audit samo dok
  delegacija važi; opoziv i istek zatvaraju pristup i beleže se u auditu (Docker, Testcontainers).
- `DelegationFoundationTests`, `GrantDelegationServiceTests`: delegira se samo `audit.events.read`;
  `lab.read` i `attempt.*` se odbijaju. Test prihvatanja koristi pravu kompoziciju Access-a sa
  politikom Tima 12 (`RealAccess`), kao `CourseAuditAccessDecisionTests` Tima 12.
- `DelegationDevelopmentDemoSeedTests`: probni seed postoji samo u Development-u, bez zastavice ne radi ništa,
  koristi prave probne naloge, otkazivanje prosleđuje, a pad baze i nedostajući connection string samo beleži.

```
dotnet build backend/SecurityLab.slnx
dotnet test backend/Platform.Membership.Tests
```

`DelegationPostgresTests`, `DelegationAcceptancePostgresTests`, `DelegatedAuditReadHttpTests` i `MembershipPostgresTests` traže Docker (Testcontainers).
