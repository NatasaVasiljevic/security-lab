# S-14: course audit endpoint

**Team:** 12, Audit component

**Student:** Aleksa Mandarić (`VelikiVojvoda`), member 9

**Story:** S-14

**Requirements:** AUD-06; related SEC-01, SEC-03, SEC-04, SEC-05, AUD-03, AUD-04, OPS-06, OPS-07,
OPS-08, ACC-03/ACC-07 (with S-15). IDs as in the project specification (Section 4.11 and Section 7).

**Status:** endpoint implemented, mapped in `Platform.Api` and tested with test-only subjects and
memberships. **It is not a finished production integration.** The session subject provider does not
yet cover `audit.events.read`, so every real caller is anonymous and gets 401. Teachers and assistants
cannot yet be assigned (ACC-03), and delegations are not yet read (ACC-07). The endpoint fails closed:
no event leaves the server until those dependencies are delivered (see
[Dependencies](#dependencies-and-open-points)).

## Route contract

`GET /api/courses/{courseId:guid}/audit-events?type=&outcome=&actorId=&from=&to=&correlationId=&page=&pageSize=`

| Result | HTTP | Body |
|-|-|-|
| No authenticated subject (or no valid session outside Development) | 401 | Access problem details, no event data |
| No current right for the course (or the check failed) | 403 | Access problem details; identical for an existing and an unknown course |
| Malformed `courseId` | 404 | The `guid` route constraint never reaches the handler or the membership reader |
| Refused filter (S-07 `Invalid`, or a filter given twice) | 400 | `errors: [{ field, code }]`, never the refused value; a name that is not an identifier becomes `filter` / `Invalid` |
| Request limit of the account used up (SEC-04) | 429 | `Retry-After` in seconds; no event data, no account or limit details |
| Storage failure (S-07 `Unavailable` or an exception) | 503 | No partial data, no exception text |
| `audit.events.viewed` not recorded | 503 | Sent **before** any event (D5, provisional) |
| Success | 200 | S-07 `CourseAuditPage`, `Cache-Control: no-store` |

Every error is `application/problem+json` with `Cache-Control: no-store` and `correlationId`.

Result pattern (#323, #336): the S-14 code throws no exception for an expected case. A refusal, a missing
account or an out-of-range value gives a status or a fixed value instead. Two throws remain on purpose,
both allowed by #336 because they stop a wrong startup: `MapCourseAuditEndpoints()` without
`AddCourseAuditView()`, and an invalid `Audit:CourseView:RateLimit` (`ValidateOnStart` reports it first).
Limits, parsing and sorting are S-07's (`CourseAuditQueryLimits`, DECISIONS.md "D5 query limits");
S-14 does not duplicate them. A `+` in a time offset must be sent as `%2B`.

Success body (enums as lower-case names, the same spelling as the `outcome` filter):

```json
{
  "courseId": "…", "from": "…Z", "to": "…Z", "page": 1, "pageSize": 50, "hasNextPage": false,
  "items": [
    { "id": "…", "occurredAt": "…", "eventType": "access.denied", "outcome": "denied",
      "actorKind": "anonymous", "actorId": null, "resourceType": "Course", "resourceId": "…",
      "correlationId": "…" }
  ]
}
```

No `details`, no schema version and no total count. Field visibility can change only through D4.

## Request flow

The handler (`Platform.Audit/Endpoints/CourseAuditEndpointHandler.cs`) has a fixed order:

1. `AccessControlMiddleware` decides on the route metadata (`audit.events.read`, `course/{courseId}`).
   Anonymous callers stop here with 401.
2. The handler takes the subject from `IAccessSubjectProvider` and the correlation ID from
   `ICorrelationContext` (S-10), and calls `CourseAuditReadAuthorizer` again. A Deny here is 401/403.
   This check comes **before** filter validation, so an outsider learns nothing from a 400.
3. `CourseAuditRateLimiter` counts the request against the authorized account (SEC-04). When the
   limit is used up, the answer is 429 and nothing is read or recorded. See [Request limit](#request-limit-sec-04).
4. The raw filters go to `ICourseAuditQueryService` (S-07) with the route course. A filter given
   twice is refused as `InvalidFormat` before S-07.
5. On `Ok`, `CourseAuditViewRecorder` writes `audit.events.viewed`. Only when it is recorded is the
   page sent; otherwise 503 without data.

The course comes only from the route value; a `courseId` in the query string is ignored. Membership
is read on every decision; nothing is cached, so a revocation applies from the next request (T08).

| Part | File |
|-|-|
| Handler and 200 result | `Platform.Audit/Endpoints/CourseAuditEndpointHandler.cs` |
| Route and Access metadata | `Platform.Audit/Endpoints/CourseAuditEndpointRoute.cs` |
| Error responses | `Platform.Audit/Endpoints/CourseAuditProblemResults.cs` |
| Application-layer check | `Platform.Audit/Application/CourseView/CourseAuditReadAuthorizer.cs` |
| Request limit | `Platform.Audit/Application/CourseView/CourseAuditRateLimiter.cs` |
| View record | `Platform.Audit/Application/CourseView/CourseAuditViewRecorder.cs` |
| DI and mapping | `Platform.Audit/Composition/CourseAuditViewServiceCollectionExtensions.cs` |
| Host wiring | `Platform.Api/Program.cs`: `AddCourseAuditView()` after `AddAuditPersistence(...)`, `MapCourseAuditEndpoints()` after the other maps |

## DI

`AddCourseAuditView()` registers the S-14 parts and, as agreed with the S-07 owner (member 4), the
S-07 query service. S-07 registers nothing itself, because it does no authorization: the query
service is resolvable only in a host that also has the protected endpoint around it.

| Service | Lifetime | Why |
|-|-|-|
| `CourseAuditReadAuthorizer` | singleton | stateless; uses the singleton `IAccessDecision` |
| `CourseAuditViewRecorder` | scoped | uses the scoped `ITrustedAuditWriter` (`AuditDbContext`) |
| `CourseAuditRateLimiter` | singleton | one counter per account for the whole process |
| `CourseAuditQueryNormalizer` | singleton | only `TimeProvider` |
| `ICourseAuditEventReader` → `PostgresCourseAuditEventReader` | scoped | `AuditDbContext` |
| `ICourseAuditQueryService` → `CourseAuditQueryService` | scoped | uses the reader |

`MapCourseAuditEndpoints()` throws at startup when `AddCourseAuditView()` was not called, so the
route can never exist without its authorization. Lifetimes are checked with `ValidateScopes` and
`ValidateOnBuild` (`CourseAuditViewCompositionTests`).

## Request limit (SEC-04)

SEC-04 requires that excessive requests are refused in a controlled way. The page size and the time
range limit the cost of one request; `CourseAuditRateLimiter` limits how many requests one account
can make.

| Property | Value |
|-|-|
| Key | the authorized account, not the course: asking for several courses does not multiply the budget |
| Algorithm | fixed window, no queue (`System.Threading.RateLimiting`) |
| Default | 30 requests per 60 seconds (provisional, D5; not yet measured, OPS-06) |
| Configuration | `Audit:CourseView:RateLimit:PermitLimit` (1..1000) and `:WindowSeconds` (1..3600); a value out of range fails at startup |
| Position | after the authorization check, before the filters: a refused caller always gets the same 401/403 and cannot use up a teacher's budget; refused filters count too |
| Answer | 429 problem+json with `Retry-After`, `Cache-Control: no-store` and `correlationId`; no query, no `audit.events.viewed` |
| Log | 6303 (Warning) `audit.course_view.rate_limited correlationId={id}`, without the account ID |

The Identity rate limiter (IDN-05) is not used here, for two reasons. It runs after
`AccessControlMiddleware` without knowing the subject, and it partitions by IP address, while
teachers in one lab often share an address. The counters are kept in memory, so with several API
instances each one counts on its own.

## `audit.events.viewed`

| Field | Value |
|-|-|
| Actor | `User` = the authorized account |
| Course, resource | the route course; `Course/{courseId}` |
| Outcome | `Success` |
| Details | `filterFrom`, `filterTo` (normalized UTC range), `resultCount`; `filterType` and `filterOutcome` only when set |

The `actorId` and `correlationId` filters are not recorded: the catalog schema of
`audit.events.viewed` has no keys for them, and adding keys is a contract change.
No event content is recorded. The recorder never calls `IAccessDecision`, so recording a view cannot
start another decision or an `access.denied` record (no recursion with S-13).

Alarms (level Error, fixed fields only, never filter values, events or exception text):

| Event id | Message |
|-|-|
| 6301 | `audit.events.viewed.failure reason={invalid_summary\|rejected\|unavailable\|failed} code={rejection code or exception type} correlationId={id or "invalid"}` |
| 6302 | `audit.course_view.unavailable code={Unavailable or exception type} correlationId={id}` |

Event 6303 (request limit, level Warning) is described under [Request limit](#request-limit-sec-04).

## Rights matrix and evidence

Host tests run through the real `Platform.Api` (Program.cs composition, session middleware active)
with a test-only subject and test-only memberships (`CourseAuditEndpointHostFactory`).

| Subject / context | Result | Test |
|-|-|-|
| Anonymous | 401, no query | `CourseAuditEndpointHostTests.Anonymous_Gets401_WithoutEventsOrQuery`, `CourseAuditViewCompositionTests.RealApiHost_MapsTheEndpointOnce_AndAnAnonymousCallerGets401` |
| No valid session (outside Development) | 401 | `WithoutTestSession_TheSessionCheckStillApplies` |
| Teacher in K, request for K | 200, one `audit.events.viewed` | `TeacherOfK_Gets200_WithTheAllowlistedPage_AndExactlyOneViewRecord`, `CourseAuditEndpointPostgresTests.TeacherOfK_SeesOnlyKInStableOrder_AndTheViewIsStoredOnce` |
| Teacher in K, request for L (T07) | 403, same body as for an unknown course, no query, no record | `TeacherOfK_Gets403_ForL_LooksLikeAnUnknownCourse_AndNothingIsReadOrRecorded`, `CourseAuditEndpointPostgresTests.TeacherOfK_Gets403ForL_AndNoViewOfLIsStored` |
| Teacher in K, student in L | 403 for L | `CourseAuditReadAuthorizerTests.TeacherInK_StudentInL_CannotReadL` |
| Student in K, blocked teacher | 403 | `StudentAndBlockedTeacher_Get403` |
| Assistant in K | 200 only with the exact delegated `audit.events.read` | `Assistant_NeedsTheExactDelegation` (3 cases) |
| Revoked membership (T08) | 403 from the next request | `RevokedMembership_AppliesFromTheNextRequest` |
| Administrator without teacher membership in K | 403 | `CourseAuditReadAuthorizerTests.Administrator_WithoutTeacherMembershipInK_IsForbidden` |
| Non-account subject (for example `dev-user`) | 403 | `AllowForANonAccountSubject_IsStillForbidden` |
| Outsider with invalid filters | 403, not 400 | `CallerWithoutTheRight_Gets403_EvenWithInvalidFilters` |

| Behaviour | Test |
|-|-|
| T11: 14 refused filters (page, size, offset, range, date-only, type, outcome, actor, correlation, repeated filter) → 400 with exactly the expected `field:code` | `InvalidFilter_Gets400_WithFieldAndCode_BeforeAnyDatabaseCall` |
| T11: boundary values (size 1 and 100, last allowed page, a 31-day range, `%2B` offset) pass validation | `BoundaryValues_PassValidation_AndReachStorage` |
| Script and SQL fragments in filters are not in the response or the log | `HostileFilterValues_AreNeverEchoed_InTheResponseOrTheLog` |
| Storage down → 503 without data or connection details | `StorageDown_Gets503_WithoutDataOrInternalDetails`, `QueryServiceThatThrows_Gets503` |
| View record fails or throws → 503 and no event in the body | `ViewRecordUnavailable_Gets503_AndNoEventIsSent`, `ViewRecordWriterThrows_Gets503_AndNoEventIsSent` |
| SEC-04: over the limit → 429 with `Retry-After`, no query, no view record, no account ID in the body or log | `CourseAuditRateLimitHostTests.OverTheLimit_Gets429_WithRetryAfter_AndNoQueryNoViewRecordNoData` |
| SEC-04: the limit is per account; another course does not add budget | `TheLimit_IsPerAccount_AndNotMultipliedByAskingForAnotherCourse` |
| SEC-04: refused callers always get 403 and do not use up a teacher's limit | `RefusedCallers_AlwaysGetTheSameDenial_AndDoNotUseUpTheTeachersLimit` |
| SEC-04: requests with refused filters count | `RequestsWithRefusedFilters_CountTowardsTheLimit` |
| SEC-04: limiter bounds, parallel use, configuration and startup validation | `CourseAuditRateLimiterTests` |
| Only K's rows, ordered by time descending, against PostgreSQL | `CourseAuditEndpointPostgresTests.TeacherOfK_SeesOnlyKInStableOrder_AndTheViewIsStoredOnce` |
| Stable order for equal times (`Id DESC`), page bounds, SQL course filter | S-07: `PostgresCourseAuditQueryTests` |

Other unit evidence: `CourseAuditReadAuthorizerTests`, `CourseAuditViewRecorderTests`,
`CourseAuditProblemResultsTests`, `CourseAuditRouteTests`, `CourseAuditViewCompositionTests`,
`CourseAuditViewPostgresTests`. All identities and courses in tests are synthetic.

## Component architecture

Solid lines exist on this branch; dashed lines are owed by other teams.

```mermaid
flowchart LR
    Client["Client"] --> MW["AccessControlMiddleware<br/>(audit.events.read, course/{courseId})"]
    MW --> Decision["IAccessDecision (Access, singleton)"]
    Decision --> Policy["CourseAuditReadPolicy (S-08)"]
    Policy --> Members["IMembershipReader"]
    Members -.-> RealMembers["ACC-02 StoreMembershipReader / ACC-07 delegations (not on main)"]
    MW --> Handler["CourseAuditEndpointHandler (S-14)"]
    Subject["IAccessSubjectProvider"] -.-> RealSubject["Session-based subject (no owner yet)"]
    Handler --> Subject
    Handler --> Authz["CourseAuditReadAuthorizer"]
    Authz --> Decision
    Handler --> Limit["CourseAuditRateLimiter (per account)"]
    Handler --> Query["ICourseAuditQueryService (S-07)"]
    Query --> DB[("audit.events")]
    Handler --> Recorder["CourseAuditViewRecorder"]
    Recorder --> Writer["ITrustedAuditWriter (scoped)"]
    Writer --> DB
    Handler --> Results["200 page / CourseAuditProblemResults"]
```

## Data flow and trust boundaries (input for S-18, member 7)

```mermaid
flowchart LR
    C["Client: untrusted route, query string, cookies"]
    subgraph TB1["TB1: server-side authorization"]
        A1["Middleware decision on route course"]
        A2["Handler decision on route course"]
    end
    subgraph TB2["TB2: Audit data"]
        Q["Course query: course_id = route course (S-07)"]
        V["audit.events.viewed insert"]
    end
    C -->|"courseId from route only"| A1
    A1 -->|"Allow"| A2
    A2 -->|"Allow + viewer account, raw filters, within the account limit"| Q
    A2 -.->|"limit used up: 429, no data"| C
    Q -->|"page of allowlisted DTOs"| V
    V -->|"Recorded: 200 with page"| C
    V -.->|"not recorded: 503, no data"| C
    Q -.->|"Invalid: 400 field/code; Unavailable: 503"| C
    A1 -.->|"Deny: 401/403, no data"| C
    A2 -.->|"Deny: 401/403, no data"| C
```

The order is fixed: authorize, read, record the view, then send. A failed view record means no data
leaves the server.

## Dependencies and open points

| Dependency | Owner | Status |
|-|-|-|
| S-07 query contract and SQL | member 4 | done: [PR #98](https://github.com/owlCoder/security-lab/pull/98) merged |
| Session subject for `audit.events.read` | Team 2 (`IdentitySessionSubjectProvider`, list `IdentityAccessActions.SessionBound`) | open: the session subject covers only the actions in that list, and `audit.events.read` is not one of them. Every real caller is therefore anonymous → 401. Planned: a small separate pull request adds the action, with Team 2 as reviewer |
| Real membership provider (ACC-02) | Team 10 | done: [PR #172](https://github.com/owlCoder/security-lab/pull/172) merged; `StoreMembershipReader` is used outside Development |
| Teacher and assistant assignment (ACC-03, level J) | no team: ACC-03 is not assigned in the team registration sheet | open, asked through the assistant. Until then no API assigns a teacher or an assistant to a course |
| Current delegations in `DelegatedActions` (ACC-07) | Team 10 | open: the ACC-02 reader returns an empty set, so assistants get 403. [PR #284](https://github.com/owlCoder/security-lab/pull/284) (into `feature/ACC-07-delegation`) fills it with actions that are valid at server time; no pull request from that branch into `main` yet |
| S-15 (consistency between the check and the read, T08 with real data; measured with S-14) | member 5 | open; split and order agreed separately |
| D4: global view, events without a course, visible fields | members 5, 7, 9 with the assistant | provisional: only the course view, no automatic admin access, DTO without `details` |
| D5: query and request limits, failure of `audit.events.viewed` | members 4, 5, 6 | provisional: S-07 limits; 30 requests per 60 s per account; 503 before data |
| OPS-06: limits set by measurement under a documented load profile | members 4, 5, 6 (D5) or S-17 | open: no measurement yet. The index `(course_id, occurred_at, id)` supports the query |
| Exact 401/403 for an inactive account or revoked session | Identity | provisional: no session → 401 (session middleware); inactive account → 403 (`AccountNotActive`) |

In Development, `SessionCheckMiddleware` skips the session check for requests under `/api/courses`
that carry no session cookie (a Team 21 test-header exception); a request with a cookie is checked as
usual. Such a caller still has no Access subject for `audit.events.read` and gets 401. A non-account
subject (for example `dev-user`) is refused by the authorizer. Outside Development the session check
always runs.

In Development the Access check does not read the Team 10 membership store (`StoreMembershipReader`
is registered only outside Development), so the Development teacher seed does not open this endpoint
either. A demonstration with real data needs ACC-03 or an agreed test-data procedure (S-19).

The ACC-02 namespace `Platform.Membership` hides the short `Membership(...)` test helper, so the
S-14 tests call `AuditAuthorizationExamples.Membership(...)`.
