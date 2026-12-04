# Komponenta: ASN-04 i ASN-06, Celina 5 — Audit i API

**Tim:** 15
**Celina:** 5 (audit adapter i kontroleri koji izlažu use-case-ove)
**Zahtevi specifikacije:** ASN-04, ASN-06. Oslanja se na ACC-05, AUD-01, AUD-03, AUD-04, ATT-01, SEC-01, SEC-03, OPS-08, OPS-09.

## Odgovornosti i granice

- **Moj deo:** HTTP kontroleri za dva use-case-a, ACC-05 akcije i politike za njih, subjekat iz sesije, audit adapter (`IDeadlineExtensionAuditWriter` i `IAssignmentAuditWriter`) prema centralnom `IAuditWriter`, validacija ulaza na granici API-ja i fail-closed podrazumevane implementacije portova dok saradnici ne registruju prave.
- **Nije moj deo (nije menjano, osim dve konstante):** `Assignment` i migracije (član 1), `StartAttemptService` (član 2), `ExtendDeadlineService` (član 3), adapteri `IStartAttemptAuthorization` / `IDeadlineExtensionAuthorization` nad `IAccessDecision` (član 4), Audit modul i njegov katalog događaja (Tim 12, AUD-01 do AUD-06).
- **Jedina izmena tuđeg koda:** u `StartAttemptService` dodate su javne konstante `AssignmentNotAvailableMessage` i `AttemptLimitReachedMessage` (tekst poruka i tipovi izuzetaka su isti), da bi API mapirao grešku bez upoređivanja „slobodnog“ teksta. Postojeći testovi člana 2 ostaju nepromenjeni.

## API

| Metoda i putanja | Use-case | Ulaz | Odgovori |
|-|-|-|-|
| `POST /api/assignments/{id}/attempts` | ASN-04 | cookie sesije, `X-CSRF-TOKEN`, `Idempotency-Key` (GUID). Telo se ne čita. | `201 {attemptId, assignmentId}`; `400 invalid_input`; `401`; `403 access_denied` (nepostojeća i zabranjena dodela isto); `409 attempt_limit_reached`; `409 assignment_unavailable`; `503 assignments_unavailable` |
| `POST /api/assignments/{id}/deadline-extensions` | ASN-06 | cookie, `X-CSRF-TOKEN`, JSON `{studentId, newDueAtUtc}`; rok obavezno sa zonom (`Z` ili `±hh:mm`); nepoznata polja (`actorId`, `courseId`...) se odbijaju | `200 {assignmentId, studentId, dueAtUtc, previousDueAtUtc, extendedAtUtc}`; `400 invalid_input / invalid_student / invalid_deadline`; `401`; `403 access_denied`; `409 extension_rejected`; `503` |

Svi odgovori imaju `Cache-Control: no-store`. Nevalidan ID u putanji daje `404` (rutiranje, ograničenje `{id:guid}`).

## Dijagram arhitekture

![Arhitektura](ASN-04-ASN-06-audit-api/ASN-04-ASN-06_Arhitektura.png)

Izvor: [ASN-04-ASN-06_Arhitektura.dot](ASN-04-ASN-06-audit-api/ASN-04-ASN-06_Arhitektura.dot) (Graphviz), vektorski: `.svg`.

```mermaid
flowchart TB
  CLIENT[Klijent] --> PIPE[Correlation, CSRF, Access ACC-05]
  PIPE --> SUBJ[AssignmentCommandSubjectProvider]
  PIPE --> AC[AssignmentAttemptsController]
  PIPE --> DC[DeadlineExtensionsController]
  AC --> SA[StartAttemptService - clan 2]
  DC --> ED[ExtendDeadlineService - clan 3]
  AC --> AW[AssignmentAuditWriter]
  DC --> AW
  ED -->|Denied / Failure| AW
  AW --> AUD[IAuditWriter - Tim 12]
  AW --> LOG[Bezbednosni log]
  SA --> PORTS[Portovi - clanovi 1 i 4]
  ED --> PORTS
  FC[Fail-closed podrazumevani portovi] -. dok ih clanovi 1 i 4 ne zamene .-> PORTS
```

## Dijagram toka podataka (DFD)

![DFD](ASN-04-ASN-06-audit-api/ASN-04-ASN-06_DFD.png)

Izvor: [ASN-04-ASN-06_DFD.dot](ASN-04-ASN-06-audit-api/ASN-04-ASN-06_DFD.dot).

Klijent nikada ne šalje pouzdanu ulogu, članstvo, kurs, broj pokušaja, aktera ni trenutno vreme. Akter je subjekat sesije (`AssignmentRequestActor`), kurs se čita iz sačuvane dodele, vreme daje `TimeProvider` na serveru, a korelacioni ID `ICorrelationContext`.

## Audit

`AssignmentAuditWriter` beleži **akter, radnju, vreme, ishod, korelacioni ID**, ID dodele, kursa i studenta, raniji i novi rok i reason code. Nikad ne beleži telo zahteva, token, cookie, odgovore ni slobodan tekst; reason code koji ne odgovara formatu `^[a-z][a-z0-9_]{0,31}$` se ne upisuje.

| Ishod | Bezbednosni log | Centralni Audit (Tim 12) |
|-|-|-|
| Success | da (Information) | ne: katalog još nema tip; uspešno produženje čuva `IDeadlineExtensionStore.SaveAsync` zajedno sa izmenom (član 1) |
| Denied | da (Warning) | da, postojeći tip `access.denied`: `action`, `denialReason=policy_denied`, `policyId` (`asn04.forbidden`, `asn04.attempt_limit`, `asn06.forbidden`), `policyVersion=v1` |
| Failure | da (Warning) | ne, isto kao Success |

Katalog Audit modula nije menjan (AUD-01 do AUD-06 su posao drugog tima). Predlog tipa `assignment.deadline.extended` ostaje otvoren za Tim 12 (vidi [../contracts/ASN-06-contracts.md](../contracts/ASN-06-contracts.md)). Neuspeh audit upisa nikad ne menja odluku: zabrana ostaje zabrana, a adapter podiže alarm u logu.

## Bezbednosni zahtevi

- Serverska provera pristupa: centralni ACC-05 middleware traži aktivnu sesiju; odluka po dodeli i kursu je u use-case-ovima preko portova člana 4. Podrazumevano je odbijanje: dok član 4 ne registruje adaptere, `DenyAll*` odbija sve.
- Nepostojeća i zabranjena dodela daju isti odgovor `403 access_denied` (nema pogađanja ID-jeva).
- CSRF (SEC-03) za svaki POST sa cookie sesijom.
- ATT-01: `Idempotency-Key` je obavezan; isti ključ vraća isti pokušaj.
- OPS-09: rok bez vremenske zone se odbija.
- Telo zahteva najviše 4 KB, samo `application/json`, samo poznata polja.

## Dokaz rada

- **Novi fajlovi:** `backend/Platform.Api/Controllers/Assignments/AssignmentAttemptsController.cs`, `DeadlineExtensionsController.cs`; `backend/Platform.Api/Modules/Assignments/Commands/` (`AssignmentCommandAccess.cs`, `AssignmentAuditWriter.cs`, `AssignmentCommandContracts.cs`, `AssignmentCommandsModule.cs`, `FailClosedAssignmentPorts.cs`); testovi `backend/Platform.Tests/Assignments/AssignmentAuditWriterTests.cs`, `AssignmentCommandsHttpTests.cs`, `AssignmentCommandsCompositionTests.cs`; ovaj dokument i dijagrami.
- **Izmenjeni fajlovi:** `backend/Platform.Api/Program.cs` (poziv `AddAssignmentCommands()` posle `AddAssignments`); `backend/Platform.Assignments/Application/StartAttemptService.cs` (dve konstante).
- **Pokretanje:** `dotnet build backend/SecurityLab.slnx --configuration Release`, zatim `dotnet test backend/SecurityLab.slnx --configuration Release --no-build`.
- **Testovi (NUnit):** audit adapter (centralni `access.denied`, polja loga, bez tajni, kvar Audita, prihvatanje u pravom katalogu); HTTP kroz pravi pipeline (201, limit 409 bez novog pokušaja, idempotentnost, ID iz tela ignorisan, 401/403/404/400/409, CSRF, samo nastavnik kursa produžava, `actorId` u telu odbijen, produženje važi samo za jednog studenta); kompozicija hosta (fail-closed portovi, tačno jedna Access akcija po ruti, samo POST).

## Sledeći koraci (drugi članovi)

- Član 1: PostgreSQL `IAttemptStore` sa atomskim limitom i `IDeadlineExtensionStore` (rok i audit zapis u jednoj transakciji). Registracija zamenjuje `Unavailable*`.
- Član 2: `StartAttemptService` da koristi individualni rok (`GetAvailability(now, individualDueAtUtc)`).
- Član 4: adapteri autorizacionih portova nad `IAccessDecision`. Registracija zamenjuje `DenyAll*`.
- Tim 12: odluka o tipu `assignment.deadline.extended` u katalogu.
