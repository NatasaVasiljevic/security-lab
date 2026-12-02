# ACC-02: Result pattern umesto izuzetaka (#323)

**Tim:** 10 · **Modul:** `Platform.Membership` (ACC-02, upis studenta u kurs)

Očekivane greške se vraćaju kao vrednost, a ne bacaju. Kod modula ne sadrži `throw`
ni pomoćne metode koje bacaju (`ArgumentNullException.ThrowIfNull`,
`ThrowIfCancellationRequested`). Pravila su ista kao kod ostalih timova (ACC-05, Audit,
Identity, LAB-07): izuzetak biblioteke (Npgsql/EF) hvata se na granici i prevodi u rezultat,
a otkazivanje zahteva (`OperationCanceledException`) se ne hvata.

## Šta je promenjeno

| Mesto | Ranije | Sada |
|---|---|---|
| `CourseMember.Enroll` | `ArgumentException`, `ArgumentOutOfRangeException` | `MemberResult<CourseMember>`: `CourseRequired`, `AccountRequired`, `ActorRequired`, `UnknownRole` |
| `CourseMember.Leave` | `ArgumentException`, `InvalidOperationException` | `MemberResult`: `ActorRequired`, `NotActive`; odbijen ispis ne menja zapis |
| `MembershipAuditEvents` | `ThrowIfNull`, `throw` za nepoznatu ulogu | `null` (nema audit događaja, pa ni upisa) |
| `EfMembershipStore.AddAsync` | `ThrowIfNull`; greška baze izlazi kao izuzetak | `Unavailable` za nedostajući ulaz i grešku baze; `AlreadyActive` za jedinstveni indeks |
| `MembershipService` | greška baze kurseva, naloga ili članstva → 500 | `EnrollmentOutcome.Unavailable` → 503 `unavailable`; upozorenje u log-u samo sa tipom greške i korelacionim ID-jem (kao ACC-05) |
| `StoreMembershipReader` | `throw` za nepoznatu ulogu | `null` (nije član, Access odbija) |
| `AddMembershipModule` | `ThrowIfNull(environment)` | bez okruženja se registruje kao produkcija (fail-closed) |
| probni čitači kurseva i naloga | `ThrowIfCancellationRequested` | `ValueTask.FromCanceled` (isto kao ACC-05) |
| `MembershipDevelopmentSeed` | ishod upisa se ignorisao | neuspeh `Enroll`/`AddAsync` se beleži u log |

HTTP odgovori za postojeće ishode su isti. Novo je samo to da nedostupna baza tokom upisa
daje 503 `unavailable` (sa `correlationId`, bez detalja greške) umesto 500.

## Namerna granica: `StoreMembershipReader`

Ugovor `IMembershipReader` (Tim 3, ACC-05) vraća `CourseMembership?`, gde `null` znači
"nije upisan". Nedostupna baza zato ostaje izuzetak biblioteke koji naš kod samo propušta;
ne pretvara se u `null`. Hvataju ga potrošači na svojoj granici: Access (`AccessOperation`,
`PolicyError`), ACC-04 (`SharedMembershipAdapter`, `Offline`) i LabVisibility
(`AccCourseMembership`, `None`). Svi odbijaju pristup. Ako ugovor dobije vrednost za
"nedostupno" (dogovor sa Timom 3, #236), čitač treba prebaciti na nju.

Isto važi za `EnrollCourseMemberPolicy`: greška baze ide do Access-a, koji je beleži kao
`PolicyError` i odbija zahtev.

## Uticaj na druge timove

- `CourseMember.Enroll` sada vraća `MemberResult<CourseMember>`, a `Leave` vraća `MemberResult`.
  Prilagođen je test ACC-04 `Platform.Coursework.Tests/Acc04PersistentMembershipTests.cs`.
- Grana `feature/team21-final-integration` (Tim 21) menja iste fajlove (`EfMembershipStore`,
  `MembershipService`, `IMembershipStore`, `MembershipDevelopmentSeed`) i poziva
  `CourseMember.Enroll` u `Team21DevelopmentTeacherSeed`; pri spajanju treba uzeti vrednost
  iz `MemberResult`.

## Provera

- `CourseMemberTests`, `MembershipAuditEventsTests`: greške domena kao kodovi.
- `MembershipUnavailableDatabaseTests`, `MembershipServiceTests`, `StoreMembershipReaderTests`:
  baza koja ne odgovara (`127.0.0.1:1`, bez Docker-a) daje `Unavailable`, odnosno odbijanje.
- `MembershipUnavailableDatabaseTests`: greška baze koju EF umota (`InvalidOperationException` →
  `DbUpdateException` → `NpgsqlException`, prolazna greška tokom `SaveChanges`) prepoznaje se kao
  greška baze, a programska greška ne (isto pravilo kao `IsDatabaseFailure` u Identity modulu).
- `MembershipCompositionTests`: registracija bez okruženja.
- `MembershipServiceTests`: neuspeh baze i nesačuvan upis se beleže u log bez ID-ja naloga.

```
dotnet build backend/SecurityLab.slnx
dotnet test backend/Platform.Membership.Tests
```

`MembershipPostgresTests` traži Docker (Testcontainers). Test ACC-04 koji koristi `CourseMember`
pokreće se uz PostgreSQL podešavanje Coursework tima (`COURSEWORK_TEST_POSTGRES`).