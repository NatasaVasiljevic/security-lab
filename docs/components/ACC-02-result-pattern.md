# ACC-02: Result pattern umesto izuzetaka (#323)

**Tim:** 10 · **Modul:** `Platform.Membership` (ACC-02, upis studenta u kurs)

Očekivane greške se vraćaju kao vrednost, a ne bacaju. Kod modula ne sadrži `throw`
ni pomoćne metode koje bacaju (`ArgumentNullException.ThrowIfNull`,
`ThrowIfCancellationRequested`). Pravila su ista kao kod ostalih timova (ACC-05, Audit,
Identity, LAB-07): izuzetak biblioteke (Npgsql/EF) hvata se na granici i prevodi u rezultat,
a otkazivanje zahteva (`OperationCanceledException`) se ne hvata.

Granica je adapter nad bazom: izuzetke biblioteke hvataju samo `EfMembershipStore` i
`IdentityAccountStatusReader` (Platform.Api), preko jednog pravila u `DatabaseFailures` (`IsDatabaseError` prepoznaje grešku baze, `IsUnavailable`
odvaja nedostupnost od ostalih grešaka).
Aplikacioni sloj (`MembershipService`, `EnrollCourseMemberPolicy`) nema `try/catch` i ne zna za
izuzetke baze: čitanja vraćaju `ReadResult<T>` sa `ReadStatus` `Found`, `NotFound`, `Unavailable` (izvor ne radi) ili
`Failed` (greška baze koja nije nedostupnost, npr. 42703).

## Šta je promenjeno

| Mesto | Ranije | Sada |
|---|---|---|
| `CourseMember.Enroll` | `ArgumentException`, `ArgumentOutOfRangeException` | `MemberResult<CourseMember>`: `CourseRequired`, `AccountRequired`, `ActorRequired`, `UnknownRole` |
| `CourseMember.Leave` | `ArgumentException`, `InvalidOperationException` | `MemberResult`: `ActorRequired`, `NotActive`; odbijen ispis ne menja zapis |
| `MembershipAuditEvents` | `ThrowIfNull`, `throw` za nepoznatu ulogu | `null` (nema audit događaja, pa ni upisa) |
| `EfMembershipStore.AddAsync` | `ThrowIfNull`; greška baze izlazi kao izuzetak | `Unavailable` za nedostajući ulaz, nedostupnu bazu ili nedostajući lock kursa; `Failed` za grešku baze koja nije nedostupnost; `AlreadyActive` za jedinstveni indeks; `CourseNotFound` i `CourseArchived` iz lock-a kursa (Tim 21) |
| `IMembershipStore.FindActiveAsync` | `CourseMember?`; greška baze izlazi kao izuzetak | `ReadResult<CourseMember>`; nedostupna baza je `Unavailable`, ostala greška baze `Failed`; nijedno nije "nije upisan" |
| `ICourseReader.FindAsync`, `IAccountStatusReader.GetStatusAsync` | `CourseInfo?`, `AccountState?` | `ReadResult<CourseInfo>`, `ReadResult<AccountState>` |
| `IdentityAccountStatusReader` | greška Identity baze izlazi kao izuzetak | `Unavailable` za nedostupnost, `Failed` za ostale greške baze |
| `MembershipService` | greška baze kurseva, naloga ili članstva → 500 | `EnrollmentOutcome.Unavailable` → 503 `unavailable`, a `Failed` → 500 `unexpected`, bez `try/catch`; upozorenje u log-u samo sa nazivom izvora i korelacionim ID-jem (kao ACC-05) |
| `EnrollCourseMemberPolicy` | greška baze izlazi do Access-a (`PolicyError`) | nedostupna baza → `false` (odbijanje) i upozorenje u log-u |
| `StoreMembershipReader` | `throw` za nepoznatu ulogu; greška baze izlazi kao izuzetak | `null` za nepoznatu ulogu i za nedostupnu bazu (Access odbija); pad baze se beleži kao upozorenje |
| `AddMembershipModule` | `ThrowIfNull(environment)` | bez okruženja se registruje kao produkcija (fail-closed) |
| probni čitači kurseva i naloga | `ThrowIfCancellationRequested` | `ValueTask.FromCanceled` (isto kao ACC-05) |
| `MembershipDevelopmentSeed` | ishod upisa se ignorisao | neuspeh `Enroll`/`AddAsync` se beleži u log |

HTTP odgovori za postojeće ishode su isti. Novo je samo to da nedostupna baza tokom upisa
daje 503 `unavailable` (sa `correlationId`, bez detalja greške) umesto 500, a greška baze koja nije
nedostupnost daje 500 `unexpected`, takođe bez detalja.

## Ugovori Tima 3: `StoreMembershipReader` i `EnrollCourseMemberPolicy`

Ugovor `IMembershipReader` (Tim 3, ACC-05) vraća `CourseMembership?`, a `IAccessPolicy` vraća
`bool`; nijedan nema vrednost za "nedostupno". Zato se `ReadStatus.Unavailable` tu pretvara u
odbijanje (`null`, odnosno `false`), uz upozorenje u log-u (bez ID-jeva naloga) koje razlikuje
pad baze od "nije upisan". Ishod za potrošače je isti kao ranije: Access, ACC-04
(`SharedMembershipAdapter`, `AttemptPolicy` odbija i `Missing` i `Offline`) i LabVisibility
(`AccCourseMembership`, `None`) odbijaju pristup, a HTTP odgovor ostaje 403.

Razlika je samo u Access audit zapisu: pad baze se više ne beleži kao `PolicyError`, nego kao
obično odbijanje; trag o padu je u našem upozorenju. Ako ugovor dobije vrednost za "nedostupno"
(dogovor sa Timom 3, #236), čitač i politiku treba prebaciti na nju.

## Uticaj na druge timove

- `CourseMember.Enroll` sada vraća `MemberResult<CourseMember>`, a `Leave` vraća `MemberResult`.
  Prilagođen je test ACC-04 `Platform.Coursework.Tests/Acc04PersistentMembershipTests.cs`.
- Integracija sa Timom 21 je spojena u `main`. `Team21DevelopmentTeacherSeed` i testovi Tima 21
  (`Team21.Acc.Tests`) koriste vrednost iz `MemberResult` koji vraća `CourseMember.Enroll`.
- `Team21CourseReader` (Tim 21) implementira `ICourseReader` preko ACC-01: vraća `Found` za aktivan i
  arhiviran kurs, `NotFound` za nepostojeći, `Unavailable` kad njihov izvor ne radi i `Failed` za ostale
  greške.
- Upis zaključava kurs u istoj transakciji preko `ICourseEnrollmentLock`, koji implementira Tim 21
  (`Team21CourseEnrollmentLock`, funkcija `courses.lock_course_for_enrollment`). Bez registrovanog lock-a
  upis se odbija (`Unavailable`) uz upozorenje u log-u.

## Provera

- `CourseMemberTests`, `MembershipAuditEventsTests`: greške domena kao kodovi.
- `MembershipUnavailableDatabaseTests`, `MembershipServiceTests`, `StoreMembershipReaderTests`:
  baza koja ne odgovara (`127.0.0.1:1`, bez Docker-a) daje `Unavailable`, odnosno odbijanje,
  bez izuzetka; nijedan test ne očekuje izuzetak iz našeg koda.
- `MembershipServiceTests`: nedostupan izvor kurseva, naloga ili članstva daje `Unavailable`, a ne
  `CourseNotFound`, `AccountNotFound` ili upis.
- `MembershipAuthorizationTests`: politika odbija kada baza članstva ne radi.
- `MembershipUnavailableDatabaseTests`: greška baze koju EF umota (`InvalidOperationException` →
  `DbUpdateException` → `NpgsqlException`, prolazna greška tokom `SaveChanges`) prepoznaje se kao
  greška baze, a programska greška ne (`DatabaseFailures`, isto pravilo kao `IsDatabaseFailure`
  u Identity modulu).
- `MembershipCompositionTests`: registracija bez okruženja.
- `MembershipServiceTests`: neuspeh baze i nesačuvan upis se beleže u log bez ID-ja naloga.

```
dotnet build backend/SecurityLab.slnx
dotnet test backend/Platform.Membership.Tests
```

`MembershipPostgresTests` traži Docker (Testcontainers). Test ACC-04 koji koristi `CourseMember`
pokreće se uz PostgreSQL podešavanje Coursework tima (`COURSEWORK_TEST_POSTGRES`).