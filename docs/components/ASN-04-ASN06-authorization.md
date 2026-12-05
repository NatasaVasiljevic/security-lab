# Project component: ASN-04 / ASN-06 server-side authorization (team 15, member 4)

**Team:** 15

**Student:** Vasiljević Nataša PR 150/2021

**Specification requirements:** ASN-04 and ASN-06 (uses ACC-02, ACC-03, ACC-04, ACC-05, ACC-17, IDN-03 and the access audit of AUD-01)

## Responsibilities and boundaries

- Processes and user scenarios: answers "may this account start an attempt on this assignment?" (ASN-04) and "may this account extend a deadline of this assignment?" (ASN-06). The Assignments module asks these questions through its own ports and never reads roles, memberships or accounts itself.
- Contracts with other modules:
  - Implements `IStartAttemptAuthorization`, `IDeadlineExtensionAuthorization` and `ICourseEnrollmentCheck` (owned by `Platform.Assignments`).
  - Calls `IAccessDecision` and `IMembershipReader` (owned by `Platform.Access`) and `IAccountStatusReader` (owned by `Platform.Identity`).
  - `Platform.Assignments` does not reference `Platform.Access`; the adapters live in the host (`Platform.Api/Modules/AssignmentsAccess`), which already references both.
- Implementation status: adapters, the account-state reader, the dependency injection extension `AddAssignmentsAccess()` and NUnit tests are implemented. `AddAssignmentsAccess()` is called from `Program.cs` before `AddAssignmentCommands()`, so the API of member 5 reaches the real adapters instead of its fail-closed defaults. The assignment-to-course lookup for the real database and the database stores of member 1 are still planned (see Open points).
- `ICourseEnrollmentCheck` is also registered by ASN-05 (`AddAssignments`) with an equivalent check. The adapter here is registered with `TryAdd`, so the ASN-05 registration stays in effect.

## Decisions

| Port | Engine action | Allowed roles | Why this action |
|-|-|-|-|
| `IStartAttemptAuthorization.CanStartAsync` | `attempt.create` on resource `assignment` | Student (active membership in the assignment's course) | Existing catalog action; no new action to register. |
| `IDeadlineExtensionAuthorization.CanExtendAsync` | `assignment.manage` on resource `assignment` | Teacher only | Existing catalog action. An assistant cannot receive it by delegation (`AllowAssistantDelegation` is false), so a delegated assistant cannot extend a deadline. |
| `ICourseEnrollmentCheck.IsActiveStudentAsync` | none (reads the membership) | Student with `Active` status in exactly that course | Yes or no only (ACC-17). |

Rules applied on every call:

1. **Fail closed.** A malformed ID, an unknown account, an engine error or a timeout of a dependency (including an `OperationCanceledException` that the caller did not ask for) all return `false`. Only a request cancelled by the caller (`cancellationToken.IsCancellationRequested`) is passed on.
2. **The course is not trusted from the caller.** The `courseId` argument of the two authorization ports is ignored for the decision. The access engine derives the course from the `assignment` resource, so a caller cannot gain access by naming a course it belongs to.
3. **Account state is checked.** Blocked, archived and unknown accounts are denied (IDN-03).
4. **Every decision is audited by the engine** (actor, action, resource, outcome, correlation ID), including denials.
5. **No secrets.** The adapters see account IDs and statuses only, never passwords, tokens or session IDs.

## Component architecture

```mermaid
flowchart LR
  SVC[Assignments application services<br/>StartAttemptService, ExtendDeadlineService] --> P1[IStartAttemptAuthorization]
  SVC --> P2[IDeadlineExtensionAuthorization]
  SVC --> P3[ICourseEnrollmentCheck]
  subgraph HOST[Platform.Api / Modules / AssignmentsAccess]
    A1[AccessStartAttemptAuthorization]
    A2[AccessDeadlineExtensionAuthorization]
    A3[MembershipCourseEnrollmentCheck]
    CHECK[AssignmentAccessCheck]
    STATE[IdentityAccountStateReader]
  end
  P1 --> A1
  P2 --> A2
  P3 --> A3
  A1 --> CHECK
  A2 --> CHECK
  CHECK --> STATE
  CHECK --> ENGINE[IAccessDecision<br/>Platform.Access]
  A3 --> MEM[IMembershipReader<br/>Platform.Access]
  STATE --> ID[IAccountStatusReader<br/>Platform.Identity]
  ENGINE --> POL[Course role policies]
  POL --> MEM
  POL --> RES[IResourceDescriptorResolver<br/>assignment to course]
  ENGINE --> AUD[Access audit writer]
```

## Data flow diagram

```mermaid
flowchart LR
  U[Student or instructor]
  subgraph CLIENT[Trust boundary: client]
    U
  end
  subgraph SERVER[Trust boundary: server]
    API[Assignment API<br/>member 5]
    SVC[Assignments service]
    ADAPTER[Authorization adapter]
    ENGINE[Access engine: deny by default]
    ACCOUNTS[(Accounts: status only)]
    MEMBERS[(Course memberships)]
    RESOURCES[(Assignment to course)]
    AUDIT[(Access audit log)]
  end
  U -->|Start attempt or extend deadline| API
  API -->|Account ID from the server session, assignment ID| SVC
  SVC -->|Account ID, assignment ID| ADAPTER
  ADAPTER -->|Read account status| ACCOUNTS
  ADAPTER -->|Subject, action, assignment resource| ENGINE
  ENGINE -->|Course of the assignment| RESOURCES
  ENGINE -->|Role and membership status| MEMBERS
  ENGINE -->|Actor, action, resource, outcome| AUDIT
  ENGINE -->|Allow or deny| ADAPTER
  ADAPTER -->|true or false only| SVC
  SVC -->|Result or the same safe denial| API
  API --> U
```

The client never supplies a trusted account, role, membership or course. The only values that leave the server to the client are the result of the use case or one fixed denial message, so a denial does not reveal whether an assignment exists or who belongs to a course.

## Security requirements

- Server-side access checks: every decision is made on the server by the platform engine, repeated in each use case (spec 2.1).
- Deny by default (ACC-05): a new action, an unknown assignment, a missing policy or an engine failure never grants access.
- Resource-level authorization (ACC-04): a student of another course, a former or suspended member and a non-member are denied for the assignment.
- Rights change on the next request (ACC-03): there is no cache in the adapters; removing a membership denies the next call.
- Input validation: account and assignment IDs must be non-empty GUIDs.
- Sensitive data: no secrets are read or logged by the adapters.

## Negative scenarios (covered by tests)

| Scenario | Expected result |
|-|-|
| Student tries to extend their own deadline | `false`, denial audited |
| Teacher of another course tries to extend a deadline | `false` |
| Caller names a course it belongs to for another course's assignment | `false` (the course argument is not trusted) |
| Assistant with the delegated action `assignment.manage` | `false` |
| Teacher membership removed between two calls | allowed, then `false` on the next call |
| Blocked, archived or unknown account | `false` |
| Student of another course, non-member, former or suspended member starts an attempt | `false` |
| Teacher starts an attempt | `false` |
| Unknown assignment, empty or non-GUID IDs | `false` |
| The access engine throws | `false` (fail closed) |
| The caller cancels the request | cancellation is passed on |
| The engine, the membership reader or the account reader times out on its own (the caller did not cancel) | `false` (fail closed) |

## Open points

- **Course identifier type.** `Assignment.CourseId` is a string (for example `course-oib`); `Platform.Access` uses a GUID. `MembershipCourseEnrollmentCheck` answers `false` for a course ID that is not a GUID instead of guessing. The teams must agree on one type (also noted in [../contracts/ASN-06-contracts.md](../contracts/ASN-06-contracts.md)).
- **Assignment to course lookup.** The access engine needs an `IResourceDescriptorResolver` that knows the course of an assignment. Today only the in-memory resolver exists, so with the default empty resolver every call is denied (safe). A resolver backed by `IAssignmentRepository` is needed together with member 1's database work.
- **Account IDs.** The ports use string IDs; the adapters require account GUIDs. The API (member 5) must pass the account ID of the logged-in user.
- **Wiring (done).** `AddAssignmentsAccess()` is called from `Program.cs` after `AddAssignments` and before `AddAssignmentCommands()`. The order matters: the fail-closed defaults of member 5 are registered with `TryAdd` and would otherwise win.
- **Stores.** The attempt store and the deadline extension store of member 1 are not registered yet, so the API answers "unavailable" for them.

## Evidence of work

- Changed files: `backend/Platform.Api/Modules/AssignmentsAccess/` (adapters, account-state reader, dependency injection extension); `backend/Platform.Api/Program.cs` (one line: `AddAssignmentsAccess()` before `AddAssignmentCommands()`); one project reference added to `backend/Platform.Api/Platform.Api.csproj`; `backend/Platform.Tests/Assignments/AssignmentsAccessAdapterTests.cs`; `backend/Platform.Tests/Assignments/AssignmentsAccessServiceIntegrationTests.cs`; `backend/Platform.Tests/Assignments/AssignmentCommandsCompositionTests.cs` (the authorization ports are now the real adapters); this document.
- Run instructions: `dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~AssignmentsAccessAdapterTests|FullyQualifiedName~AssignmentsAccessServiceIntegrationTests|FullyQualifiedName~AssignmentCommandsCompositionTests"`
- Tests and results: 43 of 43 NUnit tests in AssignmentsAccessAdapterTests, 12 of 12 in AssignmentsAccessServiceIntegrationTests and 13 of 13 in AssignmentCommandsCompositionTests pass locally (`dotnet test`, .NET SDK 10.0.403). The whole `Platform.Tests` project passes: 1321 tests, 0 failed, 39 skipped (they need PostgreSQL). The adapter tests use the real `DefaultDenyAccessDecision` with the real course role policies and in-memory data; they do not cover the database, the real identity store or HTTP. The composition test starts the real host and checks which adapters are registered.
- Next steps: member 1 registers the real assignment repository and the attempt and deadline stores (they are still unavailable); the course identifier type is agreed with the Access team.