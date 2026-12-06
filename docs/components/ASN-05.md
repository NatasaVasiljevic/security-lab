# Project component: ASN-05, assignment for a specific group (Team 13)

**Team:** 13

**Specification requirements:** ASN-05 (P) — assignment for a specific group; acceptance criterion: another group does not see a private assignment. A student from another group must neither see it in the list nor open or start it through a direct call. Related: ASN-16 and ACC-17 (membership checked on the server), ACC-05 (deny by default), SEC-01 (server-side authorization).

The work is split between team members. Each section below describes one part.

## Running and demo

Run the commands from the repository root. The tests and the demo script need no database and no Docker. Stop a running API first, because it locks the DLLs that the build writes.

| What | Command |
| --- | --- |
| Demo of the acceptance criterion in seven groups of tests, ends with `ASN-05 demo PASS` | `./scripts/asn05-demo.ps1` |
| All tests in `Platform.Tests/Assignments` | `dotnet test backend/Platform.Tests --filter "FullyQualifiedName~Platform.Tests.Assignments"` |

If Windows PowerShell blocks the script: `powershell -ExecutionPolicy Bypass -File scripts/asn05-demo.ps1`.

In the running application there is no page for assignments, and the Development assignment store starts empty. After a login at `http://localhost:5173/login` (see the root `README.md`), `/api/assignments?courseId=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa` answers `[]`; without a session it answers `401`. This shows that the route requires a session, not that another group is refused: that is shown by the tests.

## Exceptions (#323)

The team rule is the Result pattern: an expected failure is returned as a value. This is how the ASN-05 code stands against it.

Returned as values: `AssignmentGroupPolicy` (decision with a reason code), `InMemoryGroupMembership.Add` and `Remove` (`GroupMembershipResult`), `AssignmentLookupService` (`null`) and `VisibleAssignmentsService` (a hidden assignment is left out).

`catch` blocks that turn a failure of a dependency into a safe answer:

| Place | Effect |
| --- | --- |
| `AssignmentLookupService`, `VisibleAssignmentsService`, `StartAttemptService.IsInAssignmentGroupAsync` | A failed enrollment or membership check denies access. Cancellation is not caught. |
| `LoggingAssignmentVisibilityLog`, `AuditAssignmentVisibilityLog` | A failed log or audit write never changes what the student sees. The audit adapter passes cancellation on. |
| `AssignmentsModule` (both routes) | An unavailable assignment store becomes `503`. |

`throw` that only passes cancellation on, or reports a wiring error: `ThrowIfCancellationRequested()` in the in-memory stores and the log adapter, and the null-logger guard in the `LoggingAssignmentVisibilityLog` constructor.

Known deviations from the rule, not changed before the deadline:

| Place | What it throws | Handled by |
| --- | --- | --- |
| `StartAttemptService.StartAttemptAsync` | `KeyNotFoundException`, `UnauthorizedAccessException`, `InvalidOperationException` for missing, denied, unavailable and over the limit | `AssignmentAttemptsController` maps them; missing and denied get the same `403` |
| `Assignment` constructor | `ArgumentException`, `ArgumentOutOfRangeException` for invalid values | No route creates assignments |
| `UnavailableAssignmentRepository` | `AssignmentStorageUnavailableException` | The routes map it to `503` |
| `InMemoryAssignmentRepository` | `InvalidOperationException` on a duplicate or missing ID, argument guards | Development and tests only |

Changing these to results changes public contracts used by other components and their tests. The audit and deadline code under `Modules/Assignments/Commands` belongs to ASN-04 and ASN-06 and is not covered here.

## Contribution

Taken from the git history of `main`.

| Student | PR | Change |
| --- | --- | --- |
| Igor Ivanović | #133 | Explicit assignment scope and group validation, with tests |
| Igor Ivanović | #157 | Group check when starting an attempt |
| Igor Ivanović | #121 | Documentation of scope and the start-attempt group check |
| Đorđe Marković | #133 | `AssignmentGroupPolicy` |
| Đorđe Marković | #157 | `IGroupMembership` and `InMemoryGroupMembership` |
| Đorđe Marković | #268 | Removal of a membership, tests and documentation |
| Đorđe Marković | #382 | Opening one assignment by ID (`AssignmentLookupService`), membership contract, tests and documentation |
| Đorđe Marković | #478 | Documentation for opening by ID |
| Đorđe Marković | #480 | Result pattern for membership changes |
| Đorđe Marković | #491 | Outside Development, group membership comes from ACC-06 (`AssignmentGroupMembershipAdapter`, written by Team 21) |
| Đorđe Marković | #537 | Demo script |
| Andrija Gradištanac | #162 | List of visible assignments with the visibility log and tests |
| Andrija Gradištanac | #407 | `GET /api/assignments` and the log adapter |
| Andrija Gradištanac | #411 | `GET /api/assignments/{id}` and central audit of hidden assignments |

## Use of AI tools (course rule 10.1)

| Student | Statement |
| --- | --- |
| Đorđe Marković | I used Claude Code as help with writing code, tests, documentation and the demo script. I reviewed and tested the changes and I am responsible for explaining them. |
| Igor Ivanović | To be filled in by the student. |
| Andrija Gradištanac | To be filled in by the student. |

## Start-attempt route (state on 6 December)

`POST /api/assignments/{id}/attempts` was added by ASN-04 (#482) and calls `StartAttemptService`, so the group check applies to a direct start call. A student of another group and an unknown ID get the same `403`, and no attempt is created: `Start_GroupAssignment_AnotherGroupGetsSame403AsMissing_MemberStarts` in `AssignmentCommandsHttpTests`.

In the running application nobody can start an attempt yet: the registered `IStartAttemptAuthorization` is `DenyAllStartAttemptAuthorization` and the registered `IAttemptStore` is `UnavailableAttemptStore`, until their owners provide real adapters. The test replaces both with fakes and uses the real group check.

## Igor Ivanović — assignment scope and group check when starting an attempt

**Student:** Igor Ivanović / PR 70/2018

### Responsibilities and boundaries

- Processes and user scenarios: a teacher creates an assignment for a whole course or for one group on the course. A student starts an attempt on an assignment. For a group assignment, only a member of that group may start it; a student of another group gets the same denial as any unauthorized caller, even when they know the assignment ID.
- What this part does:
  - `Assignment.Scope` (`Course` / `Group`) and `Assignment.GroupId`. The domain rejects a `Group` assignment without a `GroupId` (null, empty or whitespace), a `Course` assignment with a `GroupId`, and `Unspecified` or unknown scope values.
  - `StartAttemptService.StartAttemptAsync`: a group check (`IsInAssignmentGroupAsync`) using `IGroupMembership` and `AssignmentGroupPolicy`, after the course check and before availability and the attempt limit.
- What this part does NOT do: it does not change `AssignmentGroupPolicy`, `IGroupMembership` or `InMemoryGroupMembership` (Đorđe), does not filter the list (Andrija), and does not register anything in DI or add an API route (the route was added later by ASN-04, see "Start-attempt route").
- Contracts with other modules:
  - `IStartAttemptAuthorization`: must confirm an active student of the course. The running API registers `DenyAllStartAttemptAuthorization` until a real adapter exists.
  - `IGroupMembership` and `AssignmentGroupPolicy` (ASN-05, Đorđe): used as they are.
  - `IAssignmentRepository`, `IAttemptStore` (existing, Team 15): not changed.
- Implementation status: implemented and covered by NUnit tests; registered and routed by ASN-04 (#482).

### Order of checks

1. Load the assignment by ID; a missing one gives `Assignment not found.` (existing behaviour, unchanged).
2. `IStartAttemptAuthorization.CanStartAsync`: active student of the stored `CourseId`, otherwise `Access denied.`
3. Group check (ASN-05): for a `Group` assignment, `IGroupMembership.IsGroupMemberAsync(studentId, CourseId, GroupId)` with the values from the stored assignment, then `AssignmentGroupPolicy.DecideVisibility`. A denial gives the same `Access denied.` A `Course` assignment does not call the membership check.
4. Availability (`Assignment is not available.`).
5. Attempt limit and creation (`IAttemptStore.TryStartAsync`).

The group check comes before availability, so a student of another group does not even learn whether the assignment has expired. An error in the membership check denies access (fail closed); cancellation is passed on.

### Component architecture

```mermaid
flowchart LR
  API["Start attempt endpoint<br/>(ASN-04)"]

  subgraph Assignments["Platform.Assignments"]
    S["StartAttemptService<br/>StartAttemptAsync"]
    G["Group check (ASN-05)<br/>IsInAssignmentGroupAsync<br/>(Igor)"]
    A["Assignment<br/>CourseId, Scope, GroupId<br/>(Igor)"]
    REPO[["IAssignmentRepository"]]
    AU[["IStartAttemptAuthorization"]]
    GM[["IGroupMembership<br/>(Đorđe)"]]
    P["AssignmentGroupPolicy<br/>(Đorđe)"]
    AS[["IAttemptStore"]]
  end

  ACC["Authorization adapter<br/>(active student of the course,<br/>deny all until provided)"]

  API -->|"assignmentId, studentId, requestId"| S
  S --> REPO --> A
  S -->|"1. course"| AU --> ACC
  S -->|"2. group"| G
  G -->|"Group scope only"| GM
  G --> P
  S -->|"3. availability, limit"| AS

  classDef igor stroke:#2f6fb3,stroke-width:2px
  class G,A igor
```

The blue outline marks this part. The list (Andrija) uses the same policy, so a guessed assignment ID cannot bypass list filtering.

### Data flow diagram: starting an attempt on a group assignment

```mermaid
flowchart LR
  ST(["Student"])

  subgraph TB["Trust boundary: client → server"]
    direction LR
    P1["P1 Load assignment<br/>by assignmentId"]
    P2["P2 Course check<br/>IStartAttemptAuthorization"]
    P3["P3 Group check (ASN-05)<br/>IGroupMembership + AssignmentGroupPolicy"]
    P4["P4 Availability"]
    P5["P5 Limit and create attempt"]
  end

  D1[("D1 Assignments<br/>CourseId, Scope, GroupId")]
  D2[("D2 Course enrollment")]
  D3[("D3 Group membership")]
  D4[("D4 Attempts")]

  ST -->|"assignmentId, requestId"| P1
  P1 -->|"id"| D1
  D1 -->|"assignment or nothing"| P1
  P1 -->|"Assignment not found"| ST
  P1 -->|"CourseId from D1"| P2
  P2 -->|"(studentId, CourseId)"| D2
  P2 -->|"Access denied"| ST
  P2 -->|"active student"| P3
  P3 -->|"(studentId, CourseId, GroupId from D1)"| D3
  D3 -->|"yes / no"| P3
  P3 -->|"Access denied (same as P2)"| ST
  P3 -->|"member, or course assignment"| P4
  P4 -->|"Assignment is not available"| ST
  P4 --> P5
  P5 -->|"new attempt"| D4
  P5 -->|"attemptId / Maximum number of attempts reached"| ST
```

Assumptions at the boundary: `studentId` must come from the server session, never from the request (`AssignmentAttemptsController` takes it from the session). `CourseId` and `GroupId` always come from D1, never from the client; otherwise a student could send their own group and start another group's assignment (IDOR). D2 and D3 are fakes or in-memory implementations until the membership owners provide real adapters.

### Security requirements

- Server-side access checks: course check, then group check, before anything about the assignment's state is revealed.
- Deny by default: another group, no group, the same group ID on another course, a failed course check or a failed membership check all deny.
- Sensitive data: the same `Access denied.` for every reason; the policy reason code is never returned to the client.
- Input validation: the domain rejects invalid scope and `GroupId` combinations, so an inconsistent assignment cannot be created.

### Tests

`backend/Platform.Tests/Assignments/StartAttemptServiceTests.cs` and `AssignmentTests.cs`.

| Requirement ID | Precondition | Action | Expected | Evidence (test) |
| --- | --- | --- | --- | --- |
| ASN-05 | member of `group-a`, assignment for `group-a` | start attempt | attempt created | `StartAttempt_GroupAssignment_WhenStudentIsGroupMember_Succeeds` |
| ASN-05, SEC-01 | member of `group-b`, assignment for `group-a` | start attempt | `Access denied.`, no attempt | `StartAttempt_GroupAssignment_WhenStudentIsInAnotherGroup_IsDeniedWithoutAttempt` |
| ASN-05 | enrolled student in no group | start attempt | `Access denied.` | `StartAttempt_GroupAssignment_WhenStudentIsInNoGroup_IsDenied` |
| ASN-05 | same group ID, but on another course | start attempt | `Access denied.` | `StartAttempt_GroupAssignment_WhenGroupMatchesOnAnotherCourse_IsDenied` |
| ASN-05, ASN-16 | group member who fails the course check | start attempt | `Access denied.` | `StartAttempt_GroupAssignment_WhenCourseAuthorizationFails_IsDeniedEvenForGroupMember` |
| ASN-05, ACC-05 | membership check throws | start attempt | `Access denied.` | `StartAttempt_GroupAssignment_WhenMembershipCheckFails_IsDenied` |
| ASN-05 | non-member, expired assignment | start attempt | `Access denied.`, not "not available" | `StartAttempt_GroupAssignment_WhenNotMemberAndExpired_DeniesBeforeRevealingAvailability` |
| ASN-05 | course assignment | start attempt | attempt created; membership not asked | `StartAttempt_CourseAssignment_DoesNotRequireGroupMembership` |
| ASN-05 | — | create assignment with invalid scope / `GroupId` | `ArgumentException` | `Create_WithGroupScopeAndMissingGroupId_Throws`, `Create_WithCourseScopeAndNonNullGroupId_Throws`, `Create_WithInvalidScope_Throws` |

```powershell
dotnet test backend/Platform.Tests --filter "FullyQualifiedName~StartAttemptServiceTests|FullyQualifiedName~AssignmentTests"
```

Control check: with the group check disabled, 5 of the new negative tests fail.

### Next steps

- Done: DI registration, the route and the HTTP negative test for a student of another group.
- Done: outside Development `IGroupMembership` is the ACC-06 adapter.
- Real `IStartAttemptAuthorization` and `IAttemptStore` adapters (their owners).
- Teacher access to a group assignment is not covered by the policy yet.
- Record the denial reason in the server log / Audit module.

### Files

- `backend/Platform.Assignments/Domain/Models/Assignment.cs`
- `backend/Platform.Assignments/Domain/Enums/AssignmentScope.cs`
- `backend/Platform.Assignments/Application/StartAttemptService.cs`
- `backend/Platform.Tests/Assignments/StartAttemptServiceTests.cs`
- `backend/Platform.Tests/Assignments/AssignmentTests.cs`

## Đorđe Marković – group membership and visibility policy

**Student:** Đorđe Marković / PR 69/2022

### Purpose

This part defines the rule that decides whether an enrolled student may see an assignment:

- A course-scoped assignment is visible to an enrolled student in that course.
- A group-scoped assignment is visible only to an enrolled student who belongs to the assignment's group in that course.
- A missing enrollment, missing group membership, or unsupported assignment scope is denied by default.

The policy receives facts collected by its caller. Those facts must come from server-side assignment, enrollment, and membership data, never from client claims.

### Responsibilities and boundaries

| Component | Responsibility | Owner | Status |
| --- | --- | --- | --- |
| `Assignment` / `AssignmentScope` | Stores whether an assignment applies to a course or a group, and its `GroupId`. | Igor | Implemented |
| `IGroupMembership` | Answers whether a student belongs to a specific group on a specific course. | Đorđe | Implemented |
| `InMemoryGroupMembership` | In-memory membership set for tests and development, keyed by the exact course, group, and student IDs. Supports adding and removing a membership; both return a `GroupMembershipResult` with an error code instead of throwing. | Đorđe | Implemented; not persistent |
| `AssignmentGroupPolicy` | Pure allow/deny decision from scope, enrollment, and membership facts, with a stable reason code. | Đorđe | Implemented and unit-tested |
| Start-attempt check | Applies the policy before a student starts an attempt. | Igor | Implemented |
| Assignment list filtering (`VisibleAssignmentsService`) | Applies the policy before returning the assignment list. | Andrija | Implemented |
| `AssignmentLookupService` | Opens one assignment by ID, only if the student may see it. | Đorđe | Implemented and unit-tested; used by `GET /api/assignments/{id}` |
| Production membership adapter | Supplies real membership data to `IGroupMembership`. | Team 21 (ACC-06) | `AssignmentGroupMembershipAdapter` is on `main` (`backend/Team21.Acc.Api/Groups`) with Team 21 tests and registered by `AddAssignments` outside Development (checked 2026-12-04) |
| DI registration and read routes | `AddAssignments` registers the services; `GET /api/assignments` and `GET /api/assignments/{id}`. | Andrija | Implemented |
| Start-attempt route | Exposes `StartAttemptService` over HTTP. | Assignment HTTP integration | Pending |

This part does not persist groups or memberships. The in-memory implementation is registered only in Development and loses its data when the process stops; elsewhere `AssignmentGroupMembershipAdapter` reads the ACC-06 membership, and a failed read keeps group assignments hidden.

### Contract for membership providers

```csharp
ValueTask<bool> IsGroupMemberAsync(
    string studentId, string courseId, string groupId, CancellationToken cancellationToken = default);
```

- The signature is final for KT2.
- In an integrated system all three identifiers are GUIDs in the lower-case "D" form (`Guid.ToString("D")`). The module compares them as strings, so stored assignments and providers must use the same form. The module does not enforce the format; unit tests use short readable IDs with in-memory fakes.
- `true` only for a current, active membership of the student in exactly that group of exactly that course; `false` otherwise, including missing or unknown identifiers.
- Course enrollment is not part of the answer; the caller checks it separately.
- If membership cannot be read, the provider throws and the caller denies access. Cancellation is passed on.

### Opening one assignment by ID

`AssignmentLookupService.GetVisibleByIdAsync(assignmentId, studentId)`, called by `GET /api/assignments/{id}`, loads the stored assignment, checks enrollment in its `CourseId`, checks membership only for a group assignment, and applies `AssignmentGroupPolicy`. It returns the assignment or `null`.

- A missing assignment, a hidden one, an invalid identifier and a failed check all give `null`; the reason code of a hidden assignment goes only to `IAssignmentVisibilityLog`.
- A failed enrollment or membership check denies access (`null`, code `CheckFailed`). A failing visibility log or assignment repository is not swallowed by the service: the call throws and the assignment is never returned. The log adapters registered in the API handle their own logging and audit failures, so there such a failure does not change the answer.
- It decides visibility only. Availability and the attempt limit are checked when an attempt is started.
- Any future route that returns an assignment or its content to a student must go through this service (or the list service), with `studentId` taken from the server session.

### Decision rules

| Condition | Decision | Code |
| --- | --- | --- |
| Scope is neither `Course` nor `Group` | Deny | `UnsupportedScope` |
| Student is not enrolled in the course | Deny | `NotEnrolled` |
| Scope is `Course` and the student is enrolled | Allow | `CourseStudent` |
| Scope is `Group`, student is enrolled and is a member of that group | Allow | `GroupMember` |
| Scope is `Group`, student is enrolled but is not a member of that group | Deny | `NotGroupMember` |

Enrollment is required even when a group-membership record exists, so a stale membership record cannot grant access to a student who has left the course.

### Architecture and data flow

Everything the client sends is untrusted. The server loads the assignment's `CourseId`, `Scope`, and `GroupId` from storage and checks enrollment and membership itself; only the decision leaves the server.

```mermaid
flowchart LR
  subgraph CLIENT["Client (untrusted)"]
    STUDENT["Student"]
  end

  subgraph SERVER["Server (trusted) - Platform.Assignments"]
    CALLER["Caller<br/>list (Andrija) / start attempt (Igor)<br/>lookup by ID (Đorđe)<br/>routes (Andrija)"]
    A["Assignment<br/>CourseId, Scope, GroupId"]
    E["ICourseEnrollmentCheck"]
    M["IGroupMembership"]
    P["AssignmentGroupPolicy"]
    CALLER -->|"load stored assignment"| A
    CALLER -->|"is enrolled?"| E
    CALLER -->|"member of exact course/group?"| M
    CALLER -->|"scope + facts"| P
    P -->|"allow/deny + reason code"| CALLER
  end

  STORE[("Assignment and membership stores<br/>(in memory in Development;<br/>elsewhere membership from ACC-06,<br/>assignment store pending)")]

  STUDENT -->|"request crosses trust boundary"| CALLER
  CALLER -->|"allowed data or access denial"| STUDENT
  A -.-> STORE
  M -.-> STORE
```

### Data flow: opening one assignment by ID

```mermaid
flowchart LR
  ST(["Student"])

  subgraph TB["Trust boundary: client → server"]
    direction LR
    P1["P1 Access check<br/>assignment.read.visible<br/>student from the session"]
    P2["P2 Load assignment<br/>by ID"]
    P3["P3 Enrollment, membership<br/>and AssignmentGroupPolicy"]
  end

  D1[("D1 Assignments")]
  D2[("D2 Course enrollment")]
  D3[("D3 Group membership")]
  D4[("D4 Server log and Audit")]

  ST -->|"assignment ID, session cookie"| P1
  P1 -->|"401 without a valid session"| ST
  P1 -->|"studentId, assignment ID"| P2
  P2 <-->|"ID / stored assignment"| D1
  P2 -->|"404 if missing or malformed ID"| ST
  P2 -->|"CourseId, Scope, GroupId from D1"| P3
  P3 <-->|"(studentId, CourseId)"| D2
  P3 <-->|"(studentId, CourseId, GroupId)"| D3
  P3 -->|"hidden: reason code"| D4
  P3 -->|"same 404 as a missing one"| ST
  P3 -->|"allowed: assignment without GroupId"| ST
```

### Security considerations

- The caller loads `CourseId`, `Scope`, and `GroupId` from the stored assignment; it never trusts a client-supplied group ID or membership claim.
- Group membership is checked for the exact `(courseId, groupId, studentId)` tuple.
- Enrollment and membership failures deny access. Unsupported scope values also deny access.
- Removing a membership takes effect at the next check; no membership result is cached. `Remove` affects only the exact tuple, returns `membership_not_found` when there is nothing to remove, and returns a specific error code on invalid input, so a mistyped removal does not look successful.
- The reason code is for server-side diagnostics only and the list leaves a hidden assignment out completely. `StartAttemptService` still tells a missing assignment from a denied one inside the server, but the route answers both with the same `403`, so a direct start call does not reveal that an assignment exists.
- The same rule is used for listing, for opening by ID and for starting an attempt, so a guessed assignment ID cannot bypass list filtering.
- Residual risk: a hidden assignment needs more checks than a missing one, including an audit write, so the two `404` answers can differ in response time.
- Known limitation: a denial from `GET /api/assignments/{id}` is audited under the list action `assignment.list.visible` (`AuditAssignmentVisibilityLog`), so the audit record does not distinguish a direct open from the list.

### Tests and verification

| Test class | Covers |
| --- | --- |
| `AssignmentGroupPolicyTests` | Course access, group-member access, non-member denial, non-enrolled denial, unsupported scopes |
| `InMemoryGroupMembershipTests` | Exact course/group/student matching, missing values, invalid input, removal of a membership (access lost at the next check, other memberships kept) |
| `AssignmentLookupServiceTests` | Member and course access; other group, no group and not enrolled denied; missing and hidden assignment answered the same; removed membership; invalid identifiers; failed membership check (denied); failed log (throws); cancellation |

```powershell
dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~AssignmentGroupPolicyTests|FullyQualifiedName~InMemoryGroupMembershipTests|FullyQualifiedName~AssignmentLookupServiceTests"
```

All 41 focused test cases pass.

The HTTP behavior of opening by ID is covered by the `GetById_*` tests in `AssignmentsHttpTests`.

`./scripts/asn05-demo.ps1`, run from the repository root with the API stopped, runs the ASN-05 tests (list, open by ID and start) in seven groups and ends with `ASN-05 demo PASS`. It runs automated tests only, not a live API flow, and needs no database or Docker.

### Files

- `scripts/asn05-demo.ps1`
- `backend/Platform.Assignments/Contracts/IGroupMembership.cs`
- `backend/Platform.Assignments/Infrastructure/InMemoryGroupMembership.cs`
- `backend/Platform.Assignments/Infrastructure/GroupMembershipResult.cs`
- `backend/Platform.Assignments/Application/AssignmentGroupPolicy.cs`
- `backend/Platform.Assignments/Application/AssignmentLookupService.cs`
- `backend/Platform.Tests/Assignments/AssignmentGroupPolicyTests.cs`
- `backend/Platform.Tests/Assignments/InMemoryGroupMembershipTests.cs`
- `backend/Platform.Tests/Assignments/AssignmentGroupMembershipRegistrationTests.cs`
- `backend/Platform.Tests/Assignments/AssignmentLookupServiceTests.cs`

## Andrija — list of assignments visible to a student

**Student:** Andrija Gradištanac / PR 12/2022

### Responsibilities and boundaries

- Processes and user scenarios: a student asks for the list of assignments in their courses. The list contains only the assignments that `AssignmentGroupPolicy` allows for that student. A group assignment of another group is left out completely, so the list reveals nothing about it.
- What this part does:
  - `VisibleAssignmentsService.GetVisibleForStudentAsync(studentId, courseIds)`: loads the assignments of the given courses, decides visibility for each one and returns only the allowed ones, in stored order.
  - `IAssignmentVisibilityLog` (contract): records the reason code of every hidden assignment on the server side.
- What this part does NOT do: it does not check the start of an attempt (Igor, `StartAttemptService`), does not change `AssignmentGroupPolicy`, `IGroupMembership` or `InMemoryGroupMembership`, does not change any existing contract or service of the Assignments module (Team 15), does not decide availability (archived or expired assignments, ASN-04), and does not add the start-attempt route (added later by ASN-04).
- Contracts with other modules:
  - `IAssignmentRepository.GetForCoursesAsync` (existing, Team 15) — assignments of the given courses.
  - `ICourseEnrollmentCheck` (existing, Team 15) — active enrollment, asked once per course within one call.
  - `IGroupMembership` (existing, ASN-05) — asked only for a group assignment of an enrolled student, always with the group stored on the assignment.
  - `AssignmentGroupPolicy.DecideVisibility` (existing, ASN-05) — used as it is; `decision.Allowed` decides.
  - `IAssignmentVisibilityLog` (new) — implemented by the server log and audit adapters.
- Implementation status: service, contract, log adapter, DI registration and the API route `GET /api/assignments` are implemented. The service is covered by 12 NUnit tests with fakes, the adapter by 5, and the route by 17 HTTP tests through the real pipeline. Group membership and the assignment store are in memory only (see Known limitations).

### Order of checks

1. An invalid `studentId` (`PrincipalId.IsValid`) or an empty course list returns an empty list without reading any assignment.
2. `GetForCoursesAsync(courseIds)` loads the assignments. `courseIds` comes from the caller and is not trusted: every assignment is checked against enrollment in its own stored `CourseId`, so a foreign course in the request opens nothing.
3. For each assignment: `isEnrolled` from `ICourseEnrollmentCheck`; `isGroupMember` from `IGroupMembership` only for a `Group` assignment of an enrolled student; then `AssignmentGroupPolicy.DecideVisibility`.
4. Allowed: added to the result. Denied: left out, and `IAssignmentVisibilityLog.RecordHiddenAsync(studentId, assignmentId, code)` records why.
5. Fail closed, consistent with `StartAttemptService`: an error in the enrollment or membership check hides only that assignment (code `CheckFailed`). Cancellation and a failure of the repository itself are passed on, not swallowed.

### Component architecture

```mermaid
flowchart LR
  API["Assignment list endpoint<br/>GET /api/assignments"]

  subgraph Assignments["Platform.Assignments (Team 15 module)"]
    S["VisibleAssignmentsService<br/>GetVisibleForStudentAsync<br/>(new, Andrija)"]
    REPO[["IAssignmentRepository<br/>(existing)"]]
    ENR[["ICourseEnrollmentCheck<br/>(existing)"]]
    GM[["IGroupMembership<br/>(ASN-05)"]]
    P["AssignmentGroupPolicy<br/>DecideVisibility<br/>(ASN-05)"]
    VL[["IAssignmentVisibilityLog<br/>(new, Andrija)"]]
    A["Assignment<br/>CourseId, Scope, GroupId"]
  end

  LOG[("Server log and Audit")]

  API -->|"studentId, courseIds"| S
  S -->|"GetForCoursesAsync"| REPO --> A
  S -->|"isEnrolled, once per course"| ENR
  S -->|"isGroupMember, Group scope only"| GM
  S -->|"Scope + facts"| P
  S -->|"hidden: assignmentId, code"| VL -.-> LOG
  S -->|"allowed assignments only"| API

  classDef andrija stroke:#c2410c,stroke-width:2px
  class S,VL andrija
```

The orange outline marks this part. The same policy is used by `StartAttemptService`, so the list and a direct start call follow one rule.

### Data flow diagram: assignment list

```mermaid
flowchart LR
  ST(["Student"])

  subgraph TB["Trust boundary: client → API (HTTP)"]
    direction LR
    P1["P1 Identity<br/>studentId from the server session"]
    P2["P2 Load assignments<br/>GetForCoursesAsync(courseIds)"]
    P3["P3 Visibility per assignment<br/>enrollment + group + AssignmentGroupPolicy"]
    P4["P4 Build the list<br/>allowed assignments only"]
  end

  D1[("D1 Assignments<br/>CourseId, Scope, GroupId")]
  D2[("D2 Course enrollment")]
  D3[("D3 Group membership")]
  D4[("D4 Server log")]

  ST -->|"list request, courseIds"| P1
  P1 -->|"invalid identity: empty list"| ST
  P1 -->|"studentId, courseIds"| P2
  P2 -->|"courseIds"| D1
  D1 -->|"assignments"| P2
  P2 -->|"assignments"| P3
  P3 -->|"(studentId, CourseId)"| D2
  D2 -->|"yes / no"| P3
  P3 -->|"(studentId, CourseId, GroupId from D1)"| D3
  D3 -->|"yes / no"| P3
  P3 -->|"hidden: assignmentId, reason code"| D4
  P3 -->|"decisions"| P4
  P4 -->|"visible assignments only"| ST
```

Assumptions at the boundary: `studentId` must come from the server session, never from the request body (the route takes it from the session). `courseIds` may come from the client and is not trusted (see Order of checks). `CourseId` and `GroupId` used in the checks always come from D1. D2 and D3 are fakes or in-memory implementations until the membership owners (ACC) provide real adapters.

### Security requirements

- Server-side access checks: every assignment in the list goes through `AssignmentGroupPolicy`; the same rule protects the start of an attempt.
- Deny by default: not enrolled, another group, no group, an unknown scope or a failed check hides the assignment.
- Input validation: invalid `studentId` or empty course list returns an empty list.
- Sensitive data: a hidden assignment is not in the result at all (no placeholder, no count); the reason code is recorded only through `IAssignmentVisibilityLog`.
- Negative scenarios: see the test table.

### Tests

`backend/Platform.Tests/Assignments/VisibleAssignmentsServiceTests.cs` — fake repository, fake enrollment, `InMemoryGroupMembership` and a recording visibility log.

| Requirement ID | Precondition | Action | Expected | Evidence (test) |
| --- | --- | --- | --- | --- |
| ASN-05 | enrolled student, course assignment of that course | get list | assignment is listed | `GetVisible_StudentSeesCourseAssignmentOfOwnCourse` |
| ASN-05 | member of `group-a`, group assignment for `group-a` | get list | assignment is listed | `GetVisible_GroupMemberSeesGroupAssignment` |
| ASN-05 | member of `group-b`; group assignment for `group-a` and course assignment of the same course | get list | only the course assignment | `GetVisible_StudentOfAnotherGroup_SeesCourseAssignmentButNotGroupAssignment` |
| ASN-05 | enrolled student in no group, group assignment | get list | empty | `GetVisible_StudentWithoutGroup_DoesNotSeeGroupAssignment` |
| ASN-05, ASN-16 | student not enrolled | get list | empty; reason `NotEnrolled` | `GetVisible_StudentNotEnrolled_SeesNothing` |
| ASN-05, SEC-01 | two courses (one not enrolled), course and group assignments of several groups | get list | exactly the allowed ones, in stored order; enrollment asked once per course | `GetVisible_MixedList_ReturnsExactlyAllowedAssignmentsInStoredOrder` |
| ASN-05 | invalid `studentId` (empty, spaces, space inside, trailing newline) | get list | empty; repository not called | `GetVisible_WithInvalidStudentId_ReturnsEmptyWithoutReadingAssignments` |
| ASN-05, ACC-05 | membership check throws | get list | only that assignment hidden (`CheckFailed`) | `GetVisible_WhenMembershipCheckFails_HidesOnlyThatAssignment` |
| ASN-05 | student of another group | get list | empty result; reason only in the log | `GetVisible_HiddenAssignment_IsOnlyInServerLog` |

`backend/Platform.Tests/Assignments/LoggingAssignmentVisibilityLogTests.cs` covers the log adapter (values written as structured state, a failing logger does not break the list, cancellation is passed on).

`backend/Platform.Tests/Assignments/AssignmentsHttpTests.cs` runs `GET /api/assignments` through the real HTTP pipeline (session, central ACC-05 middleware, service). Sessions, account status and course membership are replaced by test sources; assignments and group membership are the in-memory Development stores.

| Requirement ID | Precondition | Action | Expected | Evidence (test) |
| --- | --- | --- | --- | --- |
| SEC-01, ACC-05 | no session, or an unknown one | `GET /api/assignments?courseId=...` | `401` | `List_WithoutSession_Returns401`, `List_WithUnknownSession_Returns401` |
| SEC-03 | session of a blocked account | same | `401` | `List_ForBlockedAccountWithSession_Returns401` |
| ASN-05 | member of `group-a` | same | course assignment and the `group-a` assignment, not `group-b` | `List_GroupMember_SeesCourseAndOwnGroupAssignment_ButNotOtherGroups` |
| ASN-05 (acceptance) | member of `group-b` | same | the `group-a` assignment is not in the body, and neither is its ID, `group-a` or a reason code | `List_StudentOfAnotherGroup_DoesNotSeeGroupAssignment_AndNothingAboutIt` |
| ASN-05 | member of `group-b` | same | reason `NotGroupMember` only in the server log | `List_HiddenAssignment_ReasonIsOnlyInServerLog` |
| ASN-16, ACC-17 | not enrolled; teacher; foreign course in the request | same | nothing from that course | `List_NotEnrolledStudent_SeesNothing_EvenWhenAskingForTheCourse`, `List_Teacher_IsNotAStudent_SeesNothing`, `List_ForeignCourseInRequest_OpensNothing` |
| SEC-01 | `studentId` in the query or a header | same | query rejected with `400`; header ignored, the session decides | `List_StudentIdInRequestIsIgnored_SessionDecides` |
| SEC-05 | missing, malformed, empty-GUID, unknown or more than 20 `courseId` values | same | `400 invalid_input` | `List_WithInvalidQuery_Returns400`, `List_WithTooManyCourses_Returns400` |
| SEC-01 | any answer | same | `Cache-Control: no-store`; `GroupId` is never returned | `List_ResponseIsNotCached_AndDoesNotExposeGroupId` |

Run the Assignments tests: `dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~Assignments"`.

### The route

`GET /api/assignments?courseId=<guid>&courseId=<guid>` (1 to 20 course IDs, nothing else accepted).

1. Central ACC-05: action `assignment.list.visible` (Authenticated scope), policy `AssignmentListPolicy` (active account, no resource). `AssignmentSubjectProvider` takes the subject from the server-side session for this action only; everything else goes to the original provider.
2. Query validation: `400 {"code":"invalid_input"}` for anything else. `studentId` is never read from the request.
3. `VisibleAssignmentsService` with `CourseMembershipEnrollmentCheck` (asks the central `IMembershipReader`: active `Student` of exactly that course), `IGroupMembership` and `LoggingAssignmentVisibilityLog`.
4. Response: allowed assignments only (`id`, `courseId`, `publishedLabRevisionId`, `scope`, `availableFromUtc`, `dueAtUtc`, `maxAttempts`, `status`), `no-store`. If the store is unavailable, `503 assignments_unavailable`.

### Direct open by ID: `GET /api/assignments/{id}`

Added so the acceptance criterion also holds for a direct call: a student of another group who knows the assignment ID cannot open it.

- Central ACC-05 action `assignment.read.visible` (Authenticated scope, policy `AssignmentReadPolicy`); subject from the server-side session, as for the list.
- `AssignmentLookupService.GetVisibleByIdAsync` decides visibility with the same `AssignmentGroupPolicy`; the group always comes from the stored assignment.
- A malformed ID, a missing assignment and a hidden one (another group, not enrolled, teacher, foreign course) all return the same `404 {"code":"not_found"}`; no session returns `401`; `no-store`; `GroupId` is never returned. The hidden reason goes to the server log and the Audit exactly as for the list.
- Tests (`AssignmentsHttpTests`): `GetById_GroupMember_OpensOwnGroupAssignment`, `GetById_StudentOfAnotherGroup_GetsSameAnswerAsForMissingAssignment`, `GetById_HiddenAssignment_ReasonIsOnlyInServerLog`, `GetById_CourseAssignment_OpensForEnrolledStudent`, `GetById_NotEnrolledStudentOrTeacher_Gets404`, `GetById_AssignmentOfForeignCourse_Gets404`, `GetById_WithoutValidSession_Returns401`, `GetById_WithMalformedId_Gets404`.
- The start-attempt route is not part of this change (it was added by ASN-04).

### Known limitations

- Group membership (`InMemoryGroupMembership`) and the assignment store (`InMemoryAssignmentRepository`) exist only in Development and are lost on restart. Outside Development, group membership comes from ACC-06 (`AssignmentGroupMembershipAdapter`), while `UnavailableAssignmentRepository` is registered: the list answers `503` until a persistent assignment store is provided (storage owners).
- Course enrollment comes from the central `IMembershipReader`; it needs real memberships in that source.
- `SessionCheckMiddleware` does not cover `/api/assignments`; the route relies on `ISessionManager.ValidateAsync`, which itself refuses sessions of blocked and archived accounts.
- The reason code is written to the server log and to the central Audit as `access.denied` (`AuditAssignmentVisibilityLog`: action `assignment.list.visible`, `policyId=asn05.<code>`, course ID; no student answers or group IDs). One event is written per hidden assignment per list request, so a busy list produces many events; a failed audit write is only a technical warning and never changes the list.

### Next steps

- Done: DI registration (`AddAssignments`), the log adapter, the enrollment adapter on `IMembershipReader`, the route and its HTTP tests.
- Persistent assignment store (storage owners), then replace `UnavailableAssignmentRepository`. Group membership outside Development already comes from ACC-06.
- Done: hidden-assignment reason is written to the Audit module (`AuditAssignmentVisibilityLogTests`, 11 tests incl. the real Audit catalog).
- A frontend list for students.

### Files

- `backend/Platform.Assignments/Application/VisibleAssignmentsService.cs` (new)
- `backend/Platform.Assignments/Contracts/IAssignmentVisibilityLog.cs` (new)
- `backend/Platform.Tests/Assignments/VisibleAssignmentsServiceTests.cs` (new)
- `backend/Platform.Assignments/Infrastructure/LoggingAssignmentVisibilityLog.cs` (new)
- `backend/Platform.Assignments/Infrastructure/InMemoryAssignmentRepository.cs`, `UnavailableAssignmentRepository.cs`, `DenyAllGroupMembership.cs` (new)
- `backend/Platform.Api/Modules/Assignments/AssignmentsModule.cs`, `AssignmentAccess.cs`, `AssignmentContracts.cs` (new)
- `backend/Platform.Api/Program.cs` (three lines: `AddAssignments`, `MapAssignments`, a using) and `Platform.Api.csproj` (project reference)
- `backend/Platform.Tests/Assignments/LoggingAssignmentVisibilityLogTests.cs`, `AssignmentsHttpTests.cs` (new)
- `backend/Platform.Api/Modules/Assignments/AuditAssignmentVisibilityLog.cs`, `backend/Platform.Tests/Assignments/AuditAssignmentVisibilityLogTests.cs` (new)
