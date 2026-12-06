# Project component: ASN-04 / ASN-06 server-side authorization (team 15, member 4)

**Team:** 15

**Student:** Vasiljević Nataša PR 150/2021

**Specification requirements:** ASN-04 and ASN-06 (uses ACC-02, ACC-03, ACC-04, ACC-05, ACC-17, IDN-03 and the access audit of AUD-01)

## Responsibilities and boundaries

- Processes and user scenarios: answers "may this account start an attempt on this assignment?" (ASN-04) and "may this account extend a deadline of this assignment?" (ASN-06). The Assignments module asks these questions through its own ports and never reads roles, memberships or accounts itself.
- Contracts with other modules:
  - Implements `IStartAttemptAuthorization`, `IDeadlineExtensionAuthorization` and `ICourseEnrollmentCheck` (owned by `Platform.Assignments`).
  - Start uses `IAccountStatusReader` (`Platform.Identity`) and `ICourseEnrollmentCheck`. Extension calls `IAccessDecision` (`Platform.Access`) and `IAccountStatusReader`. `ICourseEnrollmentCheck` is answered through `IMembershipReader` (`Platform.Access`).
  - `Platform.Assignments` does not reference `Platform.Access`; the adapters live in the host (`Platform.Api/Modules/AssignmentsAccess`), which already references both.
- Implementation status: adapters, the account-state reader, the dependency injection extension `AddAssignmentsAccess()` and NUnit tests are implemented. `AddAssignmentsAccess()` is called from `Program.cs` after `AddAssignments` and before `AddAssignmentCommands()`, so the API of member 5 reaches these adapters instead of the Development or fail-closed defaults (including `EnrollmentStartAttemptAuthorization`, which is only a default and is replaced in the host).
- `ICourseEnrollmentCheck` is also registered by ASN-05 (`AddAssignments`) with an equivalent check. The adapter here is registered with `TryAdd`, so the ASN-05 registration stays in effect.

## Decisions

| Port | How it decides | Allowed | Why |
|-|-|-|-|
| `IStartAttemptAuthorization.CanStartAsync` | Account state (Identity) and `ICourseEnrollmentCheck` | Active account that is an active Student of the assignment's course | The engine action `attempt.create` is not used (see below). |
| `IDeadlineExtensionAuthorization.CanExtendAsync` | Engine action `assignment.manage` on resource `assignment` | Teacher only | Existing catalog action. An assistant cannot receive it by delegation (`AllowAssistantDelegation` is false), so a delegated assistant cannot extend a deadline. |
| `ICourseEnrollmentCheck.IsActiveStudentAsync` | Reads the membership | Student with `Active` status in exactly that course | Yes or no only (ACC-17). |

### ASN-04: how the start is authorized

`AccessStartAttemptAuthorization` allows a start only when (1) the account is **Active** (read on the server through Identity, `IAccountStateReader`) and (2) the account is an **active student** of the assignment's course (`ICourseEnrollmentCheck`, ACC-02/ACC-17). The course is the one stored in the assignment: `StartAttemptService` loads the assignment and passes its course, so it never comes from the request.

The adapter deliberately does **not** use the engine action `attempt.create`. That action also carries business rules (availability, deadline, attempts remaining, laboratory and course status) that need attributes this module does not own. Those rules are enforced by `StartAttemptService` (limit, deadline, group) and by the ASN-07 prerequisite check. A blocked, archived or unknown account, a malformed ID, an error or an internal timeout of a dependency all give "not allowed" (fail closed); only a cancellation requested by the caller is passed on.

Rules applied on every call:

1. **Fail closed.** A malformed ID, an unknown account, an engine or membership error or a timeout of a dependency (including an `OperationCanceledException` that the caller did not ask for) all return `false`. Only a request cancelled by the caller (`cancellationToken.IsCancellationRequested`) is passed on.
2. **The course is not trusted from the caller.** For the start, the course comes from the stored assignment (passed by `StartAttemptService`). For the extension, the `courseId` argument is ignored and the access engine derives the course from the `assignment` resource, so a caller cannot gain access by naming a course it belongs to.
3. **Account state is checked.** Blocked, archived and unknown accounts are denied (IDN-03).
4. **Extension decisions are audited by the engine** (actor, action, resource, outcome, correlation ID), including denials. The start adapter itself writes no audit record.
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
  A1 --> STATE
  A1 --> P3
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
    ENGINE[Access engine: deny by default<br/>deadline extension]
    ACCOUNTS[(Accounts: status only)]
    MEMBERS[(Course memberships)]
    RESOURCES[(Assignment to course)]
    AUDIT[(Access audit log)]
  end
  U -->|Start attempt or extend deadline| API
  API -->|Account ID from the server session, assignment ID| SVC
  SVC -->|Account ID, assignment ID, course of the stored assignment| ADAPTER
  ADAPTER -->|Read account status| ACCOUNTS
  ADAPTER -->|Start: is an active student of the course| MEMBERS
  ADAPTER -->|Extension: subject, action, assignment resource| ENGINE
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

- Server-side access checks: every decision is made on the server, repeated in each use case (spec 2.1).
- Deny by default (ACC-05): a missing policy, an unknown account, an error or a timeout never grants access.
- Resource-level authorization (ACC-04): a student of another course, a former or suspended member and a non-member are denied.
- Rights change on the next request (ACC-03): there is no cache in the adapters; removing a membership denies the next call.
- Input validation: account IDs must be non-empty GUIDs; the course must be a GUID that matches an active student membership.
- Sensitive data: no secrets are read or logged by the adapters.

## Negative scenarios (covered by tests)

| Scenario | Expected result |
|-|-|
| Student tries to extend their own deadline | `false`, denial audited |
| Teacher of another course tries to extend a deadline | `false` |
| Caller names a course it belongs to for another course's assignment (extension) | `false` (the course argument is not trusted) |
| Assistant with the delegated action `assignment.manage` | `false` |
| Teacher membership removed between two calls | allowed, then `false` on the next call |
| Blocked, archived or unknown account | `false` |
| Student of another course, non-member, former or suspended member starts an attempt | `false` |
| Student asks to start with a course that is not their course | `false` |
| Teacher starts an attempt | `false` |
| Empty or non-GUID IDs | `false` |
| The access engine (extension) or the membership source (start) throws | `false` (fail closed) |
| The caller cancels the request | cancellation is passed on |
| The engine, the membership reader or the account reader times out on its own (the caller did not cancel) | `false` (fail closed) |

## Open points

- **Course identifier type.** `Assignment.CourseId` is a string; `Platform.Access` uses a GUID. `MembershipCourseEnrollmentCheck` answers `false` for a course ID that is not a GUID instead of guessing. The Development data already uses GUID strings; the teams must keep one type (also noted in [../contracts/ASN-06-contracts.md](../contracts/ASN-06-contracts.md)).
- **Resolver for the resource `assignment` (ASN-06).** The access engine needs a resolver that knows the course of an assignment (`IResourceDescriptorResolver`) and an attribute resolver for the type `assignment`. In the real host neither is registered (the default resolver is empty), so the deadline extension is denied for every caller (safe, fail closed). A resolver backed by `IAssignmentRepository` is the next step. The start does not depend on it.
- **Account IDs.** The ports use string IDs; the adapters require account GUIDs. The API (member 5) passes the account ID of the logged-in user.
- **Wiring (done).** `AddAssignmentsAccess()` is called from `Program.cs` after `AddAssignments` and before `AddAssignmentCommands()`. The order matters: the Development and fail-closed defaults are registered with `TryAdd` and would otherwise win.
- **Stores.** In Development the attempt and deadline stores are in memory (`DevelopmentAttemptStore`, `DevelopmentDeadlineExtensionStore`, saving a deadline still fails closed). Outside Development they are unavailable until member 1 registers the database stores.

## Evidence of work

- Changed files: `backend/Platform.Api/Modules/AssignmentsAccess/` (adapters, account-state reader, dependency injection extension; `AccessStartAttemptAuthorization.cs` checks account state and enrollment); `backend/Platform.Api/Program.cs` (one line: `AddAssignmentsAccess()` before `AddAssignmentCommands()`); one project reference added to `backend/Platform.Api/Platform.Api.csproj`; `backend/Platform.Tests/Assignments/AssignmentsAccessAdapterTests.cs`; `backend/Platform.Tests/Assignments/AssignmentsAccessServiceIntegrationTests.cs`; `backend/Platform.Tests/Assignments/AssignmentCommandsCompositionTests.cs` (the authorization ports are now these adapters); this document.
- Run instructions: `dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~AssignmentStartPrerequisiteHttpTests|FullyQualifiedName~AssignmentsAccess|FullyQualifiedName~AssignmentCommandsCompositionTests"`
- Tests and results (local, `dotnet test`, .NET SDK 10.0.403): 78 of 78 pass in the filter above (adapter tests, service integration tests, composition test and the 8 start HTTP tests of ASN-07). The whole `Platform.Tests` project passes: 1351 tests, 0 failed, 39 skipped (they need PostgreSQL). `Platform.MyAssignments.Tests`: 84 pass; 10 need Docker for a PostgreSQL container and run only where Docker exists (CI). The adapter tests use the real `DefaultDenyAccessDecision` with the real course role policies and in-memory data; the HTTP tests start the real Development host and replace only the session, the account status and CSRF.
- Next steps: add the resolver for the resource `assignment` so the deadline extension can be allowed in the real host; member 1 registers the database stores.