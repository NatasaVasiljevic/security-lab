# ASN-07: API nastavnika za preduslove

Nastavnik kursa čita, dodaje i uklanja preduslove dodela svog kursa („vežba X se otključava tek kad student uradi Y“). Endpoint koristi postojeći katalog i skladište iz [modela preduslova](ASN-07-prerequisite-model.md). Zato nova veza odmah važi i u listi „Moji zadaci“ i u proveri pri pokretanju pokušaja ([ASN-07-start-check.md](ASN-07-start-check.md)).

## Rute

Sve tri rute traže Access radnju `assignment.prerequisite.manage` nad resursom `course` iz rute. Odgovori imaju `Cache-Control: no-store` i `correlationId`, isti kao u `X-Correlation-ID`.

| Metoda i ruta | Uspeh | Odbijanja |
|---|---|---|
| `GET /api/courses/{courseId}/assignment-prerequisites` | `200` sa `prerequisites` (`assignmentId`, `requiredAssignmentId`, `completionRequirement`, `createdAtUtc`) | `401`, `403`, `503` |
| `POST /api/courses/{courseId}/assignment-prerequisites` | `201` | `400 invalid_input`, `400 assignment_not_in_course`, `409 prerequisite_duplicate`, `409 prerequisite_cycle`, `401`, `403`, `503` |
| `DELETE /api/courses/{courseId}/assignment-prerequisites/{assignmentId}/{requiredAssignmentId}` | `204` | `404 not_found`, `401`, `403`, `503` |

Telo za `POST`:

```json
{ "assignmentId": "…", "requiredAssignmentId": "…", "completionRequirement": "passed" }
```

`completionRequirement` je `passed` (podrazumevano) ili `passedOrPartial`. Nepoznata vrednost je `invalid_input`, nikad blaži uslov. Autor veze se uzima iz sesije. Polje kao `createdById` u telu se ignoriše.

## Bezbednosne odluke

- **Ko sme:** `PrerequisiteManagementPolicy` dozvoljava samo aktivnom nastavniku kursa iz rute (`CourseRole.Teacher`, `MembershipStatus.Active`). Uloga se čita iz centralnog izvora članstava (`IMembershipReader`, ACC-17). Student, asistent i nastavnik drugog kursa dobijaju `403` od centralnog Access middleware-a, sa audit zapisom `access.denied`. Bez sesije odgovor je `401`.
- **Subjekat iz sesije:** `PrerequisiteManagementSubjectProvider` čita samo serverski proverenu sesiju (bez MFA-pending).
- **Isti kurs:** katalog proverava da obe dodele postoje i pripadaju kursu iz rute (`assignment_not_in_course`). Nastavnik zato ne može da veže dodelu sa drugog kursa, čak ni sa kursa koji takođe predaje.
- **Graf:** dodela ne može zavisiti od same sebe (`invalid_input`). Duplikat i ciklus odbija skladište, u istom koraku kao upis.
- **Brisanje:** briše se samo veza čiji je kurs isti kao kurs iz rute. Veza drugog kursa izgleda kao nepostojeća (`404`).
- **CSRF:** `POST` i `DELETE` prolaze kroz globalnu CSRF proveru kao ostale izmene.
- **Fail-closed:** van Developmenta skladište preduslova i dodele nisu povezani (`UnavailablePrerequisiteManagement`). Odgovor je `503 service_unavailable` bez podataka, a detalj ide samo u log.
- **Bez izuzetaka:** servis vraća `PrerequisiteManagementStatus`, a endpoint ga mapira na HTTP status. Ako skladište ipak baci izuzetak (baza nedostupna, timeout), obrađivač izuzetaka za rute ASN-02/ASN-07 (`UseUnhandledExceptionResponse` u `Program.cs`) daje `503 service_unavailable` samo sa correlation ID-jem, bez poruke, hosta i porta baze (`DependencyFailureHttpTests`).
- **Log:** uspešno dodavanje i uklanjanje beleže kurs, obe dodele, nastavnika i `correlationId`, bez tajni.

## Registracija

`AddAssignmentPrerequisiteManagement` (`Platform.Api/Modules/AssignmentPrerequisites/`) se poziva posle `AddMyAssignments` i pre `AddAccessControl`. U Developmentu koristi isto skladište kao lista i start (memorija ili PostgreSQL uz `AssignmentPrerequisites__UseDatabase=true`). Razvojni nastavnik `teacher@example.com` predaje oba kursa razvojnog studenta (`SeedPrerequisiteManagementDevelopmentTeacher`), ali ne i treći kurs.

## Testovi

`Platform.MyAssignments.Tests/AssignmentPrerequisiteEndpointsTests.cs` proverava kroz pravi HTTP pipeline (sesija, CSRF, Access, endpoint, katalog, skladište):

- nastavnik doda vezu, vidi je u listi kursa, a student odmah vidi dodelu kao zaključanu
- nastavnik ukloni vezu i dodela je otključana
- autor veze je nastavnik iz sesije, ne vrednost iz tela
- student i nastavnik drugog kursa dobijaju `403`, a bez sesije je `401`; ništa se ne upisuje
- preduslov sa drugog kursa, dodela sama sebi preduslov, ciklus, duplikat i neispravno telo se odbijaju
- veza drugog kursa ne može da se obriše kroz rutu svog kursa
- zahtev bez CSRF tokena se odbija
- van Developmenta pravi nastavnik dobija `503` bez podataka

Ručna provera da testovi hvataju grešku: kad politika propusti svakog, testovi za studenta i za nastavnika drugog kursa padaju.

```powershell
dotnet test backend/Platform.MyAssignments.Tests --filter "FullyQualifiedName~AssignmentPrerequisiteEndpointsTests"
```

## Ograničenja

- Van Developmenta API vraća `503` dok tim 15 nema trajne dodele, a skladište preduslova nije povezano u produkciji.
- Promena preduslova ide u log, ali ne i u centralni audit (`access.denied` se beleži samo za odbijanja).
- Nema prikaza na frontendu. Nastavnik koristi API.
