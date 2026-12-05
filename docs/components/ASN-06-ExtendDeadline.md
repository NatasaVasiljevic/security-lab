# Project component: ASN-06, individual deadline extension

**Team:** 15

**Student:** Đorđić Stefan / PR 129/2021

**Specification requirements:** ASN-06. Also prepares ASN-19 (the extension stores who changed the deadline and the previous value) and relies on ASN-16 and ACC-17 (membership checked on the server).

## Responsibilities and boundaries

- Processes and user scenarios: `ExtendDeadlineService` lets an authorized instructor of the course give one student a later deadline for one assignment. The extension applies to that student only; other students and the assignment itself keep their deadline. A student can be extended more than once, and each new deadline must be later than the one it replaces. A student, an instructor of another course, or an unknown caller is denied. The use case builds on the `Assignment` model and is described together with it in [ASN-04-ASN06-15.md](ASN-04-ASN06-15.md).
- Contracts with other modules: `IAssignmentRepository` (existing, ASN-04) loads the assignment. `IDeadlineExtensionAuthorization` asks the Access module (Team 3) whether the caller is an instructor of the course, and `ICourseEnrollmentCheck` asks whether the student is an active member; both answer only yes or no. `IDeadlineExtensionStore` reads the student's current extension and saves a new one together with its audit entry, both or neither. `IDeadlineExtensionAuditWriter` records denied and failed attempts through an adapter to the Audit module (Team 12). Details: [../contracts/ASN-06-contracts.md](../contracts/ASN-06-contracts.md).
- Implementation status: `ExtendDeadlineService`, `StudentDeadlineOverride`, `PrincipalId`, the five contracts, and `Assignment.GetEffectiveDueAtUtc` / `GetAvailability(now, individualDueAtUtc)` are implemented and covered by 40 NUnit tests that use fake implementations of the interfaces. The PostgreSQL store, real authorization, enrollment and audit adapters, API endpoint, and the connection to the start-attempt flow remain planned work.

## Component architecture

```mermaid
flowchart TD
  A[ExtendDeadlineService] --> B[IAssignmentRepository]
  A --> C[IDeadlineExtensionAuthorization]
  A --> D[ICourseEnrollmentCheck]
  A --> E[IDeadlineExtensionStore]
  A --> F[IDeadlineExtensionAuditWriter]
  B --> G[Assignment and StudentDeadlineOverride domain]
  C -.-> H[Access module - Team 3]
  D -.-> H
  E -.-> I[(Storage - PostgreSQL)]
  F -.-> J[Audit module - Team 12]
```

`ExtendDeadlineService` holds the business logic; data access, authorization, membership checks, and audit go through interfaces. `Platform.Assignments` does not reference `Platform.Access`, `Platform.Audit`, or `Platform.Api`; the host connects them. Dotted lines are planned integration.

## Data flow diagram

### ASN-06: individual deadline extension

```mermaid
flowchart LR
  I[Instructor]
  subgraph CLIENT[Trust boundary: client]
    I
  end
  subgraph SERVER[Trust boundary: server]
    API[API - planned: resolves actor from session]
    EXT[Deadline extension service]
    ACCESS[Access and membership]
    ASSIGNMENTS[(Assignments)]
    OVERRIDES[(Individual deadlines)]
    AUDIT[(Audit log)]
  end
  I -->|Assignment ID, student ID, new deadline| API
  API -->|Trusted actor ID and request values| EXT
  EXT -->|Read assignment| ASSIGNMENTS
  EXT -->|Is actor instructor of the course| ACCESS
  ACCESS -->|Allow or deny| EXT
  EXT -->|Is student an active member| ACCESS
  EXT -->|Read current individual deadline| OVERRIDES
  EXT -->|Save deadline and audit entry in one unit| OVERRIDES
  OVERRIDES --- AUDIT
  EXT -->|Denied or failed attempt| AUDIT
  EXT -->|New deadline or generic denial| API
  API --> I
```

The client never supplies the actor, the course, or the current time. The actor ID comes from the server-side identity, the course from the assignment itself, and the time from `TimeProvider`. The audit entry of a successful extension is saved together with the change, so a change cannot exist without its record.

### Order of checks

```mermaid
flowchart TD
  A[Instructor sends request] --> B[Server API]
  B --> C[ExtendDeadlineService]
  C --> D{Assignment exists?}
  D -->|No| X[Denied: Forbidden]
  D -->|Yes| E{Caller is instructor of the course?}
  E -->|No| X
  E -->|Yes| E2{Student ID valid and assignment not archived?}
  E2 -->|No| Y[Failure: audit record]
  E2 -->|Yes| F{Student is an active member?}
  F -->|No| Y[Failure: audit record]
  F -->|Yes| G{New deadline is later than current and in the future?}
  G -->|No| Y
  G -->|Yes| H[IDeadlineExtensionStore: deadline and audit entry together]
  H --> I[StudentDeadlineOverride returned]
```

Negative flow: an unknown assignment, an unauthorized caller, and an invalid actor ID all return the same `Forbidden` result, and nothing is saved. Denied and failed attempts are audited on a best-effort basis; a failed audit write never turns a denial into access. The API, storage, and real adapters are planned parts of the full flow; the current implementation covers the service and its contracts. Expected failures are returned as `ExtendDeadlineError` values inside a `Result` (Result Pattern); the service and the `StudentDeadlineOverride` model do not throw exceptions.

## Security requirements

- Server-side access checks: the actor ID (`actorId`) must come from the trusted server context, never from the request body, and the course is taken from the assignment, never from the client. Authorization runs first, before any other data is read or changed. An unknown assignment, an unauthorized caller, and an invalid `actorId` give the same `Forbidden` result, so assignment IDs cannot be guessed. A student, an instructor of another course, or an unknown caller cannot extend a deadline.
- Input validation and sensitive data: actor and student IDs must match `^[A-Za-z0-9_-]{1,64}\z` (`PrincipalId`; `\z` is used because `$` accepts a trailing newline). The new deadline must be later than the current deadline and later than the current time, so an extension can never shorten a deadline, and an archived assignment cannot be extended. Audit entries contain only IDs, timestamps, and a fixed reason code; they hold no free text, tokens, or student answers.
- Negative scenarios: a student calls the use case; an instructor of another course; an unknown assignment; an invalid actor or student ID; a student who is not enrolled; an archived assignment; a deadline equal to, earlier than, or not later than the current one; a deadline in the past; a concurrent change by another instructor; a store failure; and an audit writer failure while denying. All are covered by tests.

## Evidence of work

- Changed files / commit / pull request: `backend/Platform.Assignments/Application/ExtendDeadlineService.cs`; `backend/Platform.Assignments/Contracts/` (`IDeadlineExtensionAuthorization`, `ICourseEnrollmentCheck`, `IDeadlineExtensionStore`, `IDeadlineExtensionAuditWriter`, `DeadlineExtensionAuditEntry`); `backend/Platform.Assignments/Domain/Models/StudentDeadlineOverride.cs`; `backend/Platform.Assignments/Domain/ValueObjects/PrincipalId.cs`; `backend/Platform.Assignments/Domain/Results/Result.cs`; `backend/Platform.Assignments/Domain/Enums/OverrideCreationError.cs`; `backend/Platform.Assignments/Application/ExtendDeadlineError.cs`; `backend/Platform.Assignments/Domain/Models/Assignment.cs` (added `GetEffectiveDueAtUtc` and `GetAvailability(now, individualDueAtUtc)`; the existing `GetAvailability(now)` behaves as before); `backend/Platform.Tests/Assignments/` (`ExtendDeadlineServiceTests.cs`, `AssignmentIndividualDeadlineTests.cs`, `StudentDeadlineOverrideTests.cs`, `ResultTests.cs`); `backend/SecurityLab.slnx` (adds `Platform.Assignments`); `docs/contracts/ASN-06-contracts.md`; `docs/components/ASN-06-ExtendDeadline.md` (this file); `docs/components/ASN-04-ASN06-15.md` (status and next steps); `docs/PROJECT_COMPONENTS.md` (Team 15 row); `README.md` (repository structure). Branch `feature/ASN-06-deadline-extension`; pull request: [add link].
- Run instructions: `dotnet test backend/SecurityLab.slnx --configuration Release`
- Tests and results: 40 NUnit tests for ASN-06 (`ExtendDeadlineServiceTests` 24 cases, `AssignmentIndividualDeadlineTests` 5, `StudentDeadlineOverrideTests` 9 cases, `ResultTests` 2). The last local run of the whole solution gave [paste the result of your local run]. The tests cover:
  1. A successful extension.
  2. A student calling the use case.
  3. An instructor of another course.
  4. An unknown assignment.
  5. An invalid instructor or student ID.
  6. A student who is not enrolled.
  7. An archived assignment.
  8. A deadline equal to, earlier than, or not later than the current one, and a deadline in the past.
  9. A concurrent change by another instructor.
  10. A store failure, and an audit writer failure while denying.

  The tests use fake implementations of the interfaces. They do not yet confirm a real database, atomic saving of the deadline and audit entry, or the integration with the authorization module.
- Next steps (team split): member 1 implements `IDeadlineExtensionStore` on PostgreSQL with a transaction for the deadline and audit entry and a check of the previous deadline, based on `StudentDeadlineOverride` and reporting a stale save or a failed save as a `DeadlineSaveOutcome` value instead of throwing; member 4 connects `IDeadlineExtensionAuthorization` and `ICourseEnrollmentCheck` to the Access and membership module (Team 3); member 5 writes the adapter for `IDeadlineExtensionAuditWriter`, agrees the event type with Team 12, and adds the API endpoint with the identity taken from the session, mapping `ExtendDeadlineError` to HTTP codes (Forbidden 403, InvalidStudent and InvalidDeadline 400, Archived, NotEnrolled and Conflict 409, StorageFailed 503), and integration tests for 401, 403, and 404; member 2 connects `StartAttemptService` (ASN-04) to `GetAvailability(now, individualDueAtUtc)`.
