# ASN-02 / ASN-07: integracioni test celog toka

Test [`PrerequisiteFullFlowTests`](../../backend/Platform.MyAssignments.Tests/PrerequisiteFullFlowTests.cs) prolazi ceo tok preduslova kroz pravi HTTP pipeline Development hosta. Pokriva sesiju, CSRF, centralni Access, API nastavnika, listu „Moji zadaci“, start pokušaja i proveru preduslova pri startu:

1. Nastavnik kursa postavi preduslov (`POST /api/courses/{courseId}/assignment-prerequisites`, [API nastavnika](ASN-07-teacher-prerequisites-api.md)).
2. Student u `GET /api/me/assignments` vidi dodelu kao `locked`, a u `missingAssignmentIds` stoji dodela koju prvo treba da uradi.
3. Direktan `POST /api/assignments/{id}/attempts` mimo stranice vraća `409 prerequisite_not_met` i ne pravi pokušaj ([provera pri startu](ASN-07-start-check.md)).
4. Student pokrene prethodnu dodelu kroz isti API, a evaluacija je oceni kao uspešnu.
5. Dodela je u listi `available`, a start vraća `201`.

## Šta je zamenjeno

Zamenjeni su samo sesija, status naloga i CSRF (zajednički [`PrerequisiteTestHost`](../../backend/Platform.MyAssignments.Tests/PrerequisiteTestHost.cs)) i izvor ishoda pokušaja. Modul za pokušaje i evaluaciju (ATT-06, EVAL-04) ne postoji, pa test koristi `InMemoryAttemptOutcomeReader`. Ishod upisuje za pokušaj koji je student stvarno pokrenuo kroz API, kao što bi to uradila evaluacija. Lista i provera pri startu čitaju isti izvor ishoda i isto skladište preduslova.

## Negativni slučajevi istog toka

| Slučaj | Očekivano |
|---|---|
| Prethodna dodela je neuspešna, predata a neocenjena ili sa tehničkom greškom | dodela ostaje zaključana, start `409`, nema pokušaja |
| Prethodnu dodelu je uspešno uradio drugi student | dodela ostaje zaključana, start `409` |
| Posle uspeha student ima i neuspešan pokušaj | dodela ostaje otključana (raniji uspeh važi) |
| Nastavnik ukloni preduslov | dodela je otključana i start prolazi |
| Student pokuša da ukloni preduslov | `403`, dodela ostaje zaključana |

## Pokretanje

```powershell
dotnet test backend/Platform.MyAssignments.Tests --filter "FullyQualifiedName~PrerequisiteFullFlowTests"
```

Docker nije potreban: preduslovi su u memoriji, kao u Developmentu bez `AssignmentPrerequisites__UseDatabase=true`. Isto skladište nad PostgreSQL-om pokrivaju `MyAssignmentsLockIntegrationHttpTests` i `MyAssignmentsPrerequisiteDatabaseTests`.

## Šta test ne dokazuje

Rad sa pravim modulom pokušaja i evaluacije (ne postoji) ni sa trajnim dodelama (dodele su razvojne, u memoriji).
