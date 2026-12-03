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
| 2. Dodela van Development-a vraća 404 | Rešeno na `main`-u: `Program.cs` koristi `Team21CourseReader` nad `ICourseEnrollmentPolicy` (ACC-01). | `DelegationEndpointTests` zamenjuje čitač kursa fiksnim, jer test proverava ACC-07 |
| 4. Opoziv i istek oba u auditu | Opoziv traži `ExpiryRecordedAt IS NULL` (kao što zapis isteka traži `RevokedAt IS NULL`); u domenu je upisan istek konačan (`StateAt`). Provera pristupa ima donju granicu `GrantedAt <= now` (`GrantsAccessAt`, `ActiveActionsAsync`). | `DelegationPostgresTests`: kasni opoziv posle upisanog isteka, istovremeni opoziv i istek (tačno jedan audit događaj), pristup od `GrantedAt`; `DelegationFoundationTests` |
| Log bez sirovog izuzetka | `EfDelegationStore` i `EfMembershipStore` beleže samo operaciju i tip greške (kao `Team21CourseReader`). | — |

Dodatno (nije u review-u): ista radnja ne može dvaput da bude aktivna za istog asistenta u kursu, jer
opoziv jedne inače ne bi ukinuo pristup. `EfDelegationStore.AddAsync` proverava to pod
`pg_advisory_xact_lock` (kao `PostgresLaboratoryStore`) i vraća `AddDelegationResult.AlreadyActive`,
što je HTTP 409 `delegation_already_active`. Testovi: `GrantDelegationServiceTests`,
`DelegationPostgresTests` (i osam istovremenih dodela), `DelegationEndpointTests`.

Tačka 3 (koje radnje smeju da se delegiraju i provera vlasništva u `AttemptPolicy`) traži dogovor sa
vlasnicima LAB i ACC-04/ATT i nije deo ove izmene.

## Uticaj na druge timove

- Tipovi delegacija (`CourseDelegation`, `IDelegationStore`, servisi) koriste se samo u
  `Platform.Membership` i `Platform.Api/Modules/Membership`.
- Integraciona grana za ACC-08 (#409) ima stariju verziju `StoreMembershipReader`-a i skladišta.
  ACC-08 ne poziva `IDelegationStore` direktno, nego čita `CourseMembership.DelegatedActions` preko
  `IMembershipReader`, pa mu ovaj refaktor ne menja ugovor. Fajlovi delegacija više nisu identični
  onima iz #409: kad se ACC-07 i ACC-08 sretnu u `main`-u, u tim fajlovima važi verzija iz ACC-07.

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

```
dotnet build backend/SecurityLab.slnx
dotnet test backend/Platform.Membership.Tests
```

`DelegationPostgresTests`, `DelegationAcceptancePostgresTests` i `MembershipPostgresTests` traže Docker (Testcontainers).
