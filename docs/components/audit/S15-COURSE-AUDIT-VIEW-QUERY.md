# S-15: protected course audit query

Team 12; Bojan Kostić (`Bojan763`). Requirements: AUD-06, AUD-11, SEC-01, OPS-09.

## Status and boundaries

This contribution prepares the S-15 application workflow and its tests against the existing
Access, S-07, S-06 and S-10 contracts. It does **not** claim completed HTTP/production integration.
The S-14 endpoint, the session action integration (#433), and real effective delegation delivery
(#441; also coordinated with #306) remain separate dependencies. PR states must be rechecked
before the joint integration; a passing stub test is not evidence that those dependencies work.

No endpoint, production fake, new project, migration, Membership implementation or Identity change
is introduced here. S-07's `ICourseAuditQueryService` and `CourseAuditQueryResult` are unchanged,
including their independent Result Pattern refactor under #336.

## Public application boundary

Use `ICourseAuditViewQueryService.QueryAsync(CourseAuditQuery, CancellationToken)` for a user view.
It resolves the viewer from the existing trusted Access subject provider on **every call** and
uses the scoped S-10 correlation context. The query's ActorId and CorrelationId are record filters;
they never identify the viewer or supply the correlation of the newly written event.

The internal S-07 query is a normalization/SQL/page stage. S-15 registers it only by its internal
concrete type. It does not publish the unprotected `ICourseAuditQueryService` through DI.
Registering that raw interface before `AddCourseAuditViewQueries()` is rejected as a startup
configuration error. Do not register it afterwards either. This is an explicit S-14 integration
requirement, not a claim that arbitrary trusted server code cannot misconfigure DI.

| Protected result | Page | Intended HTTP mapping in S-14 |
|---|---|---|
| Ok | Present, after a confirmed view record | 200, no-store, allowlisted DTO |
| Unauthenticated | None | 401 |
| Forbidden | None | 403, generic course denial |
| Invalid | None; existing safe filter codes only | 400 |
| Unavailable | None | 503 |

The view-record failure mapping to 503 is the fail-closed local **D5 proposal**. It does not claim
cross-team acceptance. A caller-requested cancellation propagates, as allowed in #336; it is not
converted into a successful view or an Invalid filter result.

## Flow

```mermaid
flowchart LR
  Host["S-14 HTTP adapter: pending"] -.-> View["ICourseAuditViewQueryService / S-15"]
  Subject["Existing Access subject provider + S-10 correlation"] --> View
  View --> Access["IAccessDecision + S-08 policy"]
  Access --> Member["IMembershipReader: current effective rights"]
  View --> Core["Internal S-07 normalization and course query"]
  Core --> Read["Course-scoped SQL / allowlisted DTO"]
  View --> Writer["S-06 ITrustedAuditWriter: audit.events.viewed"]
  Writer --> Release["Recorded only: release the page"]
```

1. Reject absent/unreliable/inactive/malformed server identity. Refuse a missing course.
2. Validate the trusted correlation value, then ask Access for the exact action
   `audit.events.read` and resource `course/{canonical-guid}`. This precedes normalization,
   reads and any possible counting. No new global administrator permission is introduced.
3. Run the existing S-07 validation and bounded read only after Allow. Its SQL course predicate
   remains responsible for filtering before sorting/paging; no global or courseless query is added.
4. Confirm that the returned page belongs to the authorized course and is bounded.
5. Write the view through `ITrustedAuditWriter`, including a successful empty page.
6. Return the page only when the writer confirms Recorded with an event identifier.

Each later call resolves identity and evaluates Access again; S-08 reads its membership provider
again. This proves consumption of current effective grants, not the real provider's filtering
algorithm. Permission check and Audit read are not an atomic cross-module transaction. Revocation
is required to affect the next request, not to retract bytes already delivered by an earlier one.

## View record and failures

The new event has type `audit.events.viewed`, Success, the authorized course and its Course
resource. Its User actor comes from the same trusted subject that was authorized. Time and event
ID remain the writer's responsibility. Correlation comes from S-10, not a client filter.

Details are restricted to the existing catalog keys:

- filterFrom / filterTo: normalized UTC bounds, invariant format;
- resultCount: returned items after S-07 look-ahead trimming, including zero;
- filterType / filterOutcome: only successful catalog/enum filter values, when set.

No event contents, raw invalid filters, actor filter or correlation filter are copied into the
record. Subject/authorization failures release no page. Invalid queries cause no storage read or
successful-view record. Read failure or rejected/unavailable/failed view recording returns
Unavailable without a page. Logs contain only a fixed internal stage (event 6315), not rejected
values, account/course identifiers or exception text. Logging failure cannot release a page.

Cancellation is checked at entry and after each dependency, including Access, which may otherwise
turn cancellation into Deny. Cancellation during/after recording releases no page to the caller;
a record already persisted is not rolled back. A recorded view is not proof of successful network
delivery. There is one writer attempt per successful query invocation, not a global exactly-once
guarantee across client retries.

## DI and S-14 handoff

`AddCourseAuditViewQueries()` is endpoint-free. The protected service, HTTP context adapter, S-07
core and SQL reader are scoped. The existing singleton S-08 policy/Access engine is not given a
scoped dependency. The clock and stateless normalizer use singleton registrations. Production
needs the existing Access decision/subject pipeline, Audit persistence/writer and S-10 context.
No test reader/context/store is installed by this extension.

Required changes **in the future S-14 integration**, reviewed with its owner:

1. In `AddCourseAuditView()`, call `services.AddCourseAuditViewQueries()` instead of publishing
   `ICourseAuditQueryService` and duplicating its raw S-07 registrations.
2. In the handler, resolve `ICourseAuditViewQueryService`, await its QueryAsync once and map the
   protected result table above. Keep route Access metadata and no-store/DTO response handling.
3. Remove the handler's separate `CourseAuditViewRecorder.RecordAsync` call. S-15 already records
   the successful view before returning; leaving both would write it twice.
4. Preserve authorization before rejecting repeated/raw filter errors. The existing early S-14
   authorization can remain for that purpose; it does not replace S-15's direct-service check.
   Do not return 400 to an outsider before authorization, and do not run a successful query merely
   to reject its duplicate filters afterwards. Consolidation requires representing those errors
   inside the protected use case first.
5. Integrate the accepted session action source (#433) and actual effective memberships/grants.
   Test a real authenticated teacher and assistant through the actual endpoint and PostgreSQL.

The old #182 composition would still expose the raw interface if merged unchanged. The handoff
above and a combined composition/HTTP test are mandatory before claiming the joint S-14/S-15
flow complete. No files from #182, #433 or #441 are copied into this contribution.

## Test evidence and remaining checks

`Platform.Audit.Tests/CourseViewQueries` contains direct-service tests and in-process integration
using the real Access engine/S-08 policy, S-07 normalizer/query core and S-06 writer. Test doubles
stand in for current membership/delegation data, server context and storage. They cover freshness,
K/L isolation, exact delegated action, account state, safe record content, read/record failures,
strict DI, cancellation and withholding results while the writer is still pending.

`HttpCourseAuditViewContextProviderTests` exercises the real S-15 server adapter with controlled
Access results. It verifies that arbitrary claims, headers and query filters do not replace the
existing trusted subject provider or S-10 correlation. This is not real session authentication.

Run from the repository root:

```powershell
dotnet build backend/SecurityLab.slnx --configuration Release
dotnet test backend/Platform.Audit.Tests/Platform.Audit.Tests.csproj --configuration Release --filter "FullyQualifiedName~CourseViewQueries"
dotnet test backend/SecurityLab.slnx --configuration Release
```

The existing PostgreSQL suites additionally need the isolated database runner and its configured
environment. A skipped database test is not a pass. Actual commands, base SHA, SDK, counts and local
limitations belong in the PR verification section; CI is pending until the author pushes a PR.
