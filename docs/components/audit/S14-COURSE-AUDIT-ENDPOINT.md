# S-14: course audit endpoint

**Team:** 12, Audit component

**Student:** Aleksa Mandarić (`VelikiVojvoda`), member 9

**Story:** S-14

**Requirements:** AUD-06; related SEC-01, SEC-03, SEC-04, SEC-05, AUD-03, AUD-04, OPS-06, OPS-07,
OPS-08, ACC-03/ACC-07 (with S-15). IDs as in the project specification (Section 4.11 and Section 7).

## Status and who did what

`GET /api/courses/{courseId:guid}/audit-events` is on `main`. It is one route, built from these parts:

| Part | Where | Delivered by |
|-|-|-|
| Session subject for `audit.events.read` (`IdentityAccessActions.SessionBound`) | `Platform.Api/Security/IdentityAccess` | S-14, [PR #433](https://github.com/owlCoder/security-lab/pull/433) (member 9), merged |
| Protected query: caller, current right, one page, `audit.events.viewed` (S-15) | `Platform.Audit/Application/CourseView/CourseAuditViewQueryService.cs` | S-15, [PR #450](https://github.com/owlCoder/security-lab/pull/450) (member 5), merged |
| HTTP adapter and `MapCourseAuditEvents()` | `Platform.Api/Modules/Audit/CourseAuditEventsEndpoint.cs` | joint candidate in [PR #441](https://github.com/owlCoder/security-lab/pull/441) (ACC-07), merged |
| SEC-04 per-account request limit (429) | `CourseAuditRateLimiter`, `AddCourseAuditRateLimit()`, step in the adapter | S-14, [PR #182](https://github.com/owlCoder/security-lab/pull/182) |
| One session validation per request (`HandlerReadsSession`, review of #441) | `IdentityAccessActions.HandlerReadsSession` | S-14, PR #182 |
| HTTP, session and PostgreSQL tests of the route; this document | `Platform.Audit.Tests/CourseView` | S-14, PR #182 |

PR #182 first had its own handler, authorizer and view recorder. When #441 and #450 brought the same
route to `main`, those parts were removed in the merge of `main` into #182, so the route is mapped once,
the S-07 query is reachable only through S-15, and the view is recorded once. What #182 adds now is
listed in the table above.

Still open for a demonstration with real data: teacher and assistant assignment (ACC-03, no owner),
see [Dependencies](#dependencies-and-open-points).

## Route contract

`GET /api/courses/{courseId:guid}/audit-events?type=&outcome=&actorId=&from=&to=&correlationId=&page=&pageSize=`

| Result | HTTP | Body |
|-|-|-|
| No session or no authenticated subject | 401 | Access problem details, no event data |
| No current right for the course (or the check failed) | 403 | Access problem details; identical for an existing and an unknown course |
| Malformed `courseId` | 404 | The `guid` route constraint; nothing is authorized or read |
| Request limit of the account used up (SEC-04) | 429 | `Retry-After` in seconds; no event data, no account or limit details |
| Refused filter (S-07 `Invalid`, or a filter given twice) | 400 | `errors: [{ field, code }]`, never the refused value |
| Storage failure, `audit.events.viewed` not recorded | 503 | No partial data, no exception text |
| Success | 200 | S-07 `CourseAuditPage`, `Cache-Control: no-store` |

Every error is `application/problem+json` with `Cache-Control: no-store` and `correlationId`; 401 and
403 have the same body as `AccessControlMiddleware`. Limits, parsing and sorting are S-07's
(`CourseAuditQueryLimits`, DECISIONS.md "D5 query limits"). A `+` in a time offset must be sent as `%2B`.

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

1. `AccessControlMiddleware` decides on the route metadata (`audit.events.read`, `course/{courseId}`).
   The subject is the account of the server-side session (#433). Without one: 401; without the right: 403.
   Because `audit.events.read` is in `HandlerReadsSession`, the validated session is kept for the request.
2. The adapter takes the same account and counts the request against it (SEC-04). Over the limit: 429,
   nothing is read or recorded. See [Request limit](#request-limit-sec-04).
3. A filter given twice is refused with 400 (`InvalidFormat`). The caller is already allowed, so this
   never answers an outsider.
4. S-15 resolves the caller again, evaluates `audit.events.read` on the route course again, reads one
   page through S-07, writes `audit.events.viewed`, and only then returns the page. Any failure: 503
   without data.

The course comes only from the route value; a `courseId` in the query string is ignored. Membership
is read on every decision; nothing is cached, so a revocation applies from the next request (T08).

## Request limit (SEC-04)

SEC-04 requires that excessive requests are refused in a controlled way. The page size and the time
range limit the cost of one request; `CourseAuditRateLimiter` limits how many requests one account
can make.

| Property | Value |
|-|-|
| Key | the allowed account, not the course: asking for several courses does not multiply the budget |
| Algorithm | fixed window, no queue (`System.Threading.RateLimiting`) |
| Default | 30 requests per 60 seconds (provisional, D5; not yet measured, OPS-06) |
| Configuration | `Audit:CourseView:RateLimit:PermitLimit` (1..1000) and `:WindowSeconds` (1..3600); a value out of range fails at startup |
| Position | after the Access decision, before the filters and S-15: a refused caller always gets the same 401/403 and cannot use up a teacher's budget; refused filters count too |
| Answer | 429 problem+json with `Retry-After`, `Cache-Control: no-store` and `correlationId`; no query, no `audit.events.viewed` |
| Log | 6303 (Warning) `audit.course_view.rate_limited correlationId={id}`, without the account ID |
| Registration | `AddCourseAuditRateLimit()` in `Program.cs`, next to `AddCourseAuditViewQueries()`; one singleton |

When the account cannot be resolved at this step, no limit is applied and S-15 refuses the caller, so
such a request still reads nothing. The Identity rate limiter (IDN-05) is not used here: it does not know
the subject, and it partitions by IP address, while teachers in one lab often share an address. The
counters are kept in memory, so with several API instances each one counts on its own.

Result pattern (#323, #336): no exception for an expected case. One throw remains on purpose, allowed
by #336 because it stops a wrong startup: an invalid `Audit:CourseView:RateLimit` (`ValidateOnStart`
reports it first).

## Session use

`IdentitySessionSubjectProvider` validates the session cookie for actions in `SessionBound`. For actions
also in `HandlerReadsSession`, it keeps the validated session in the request, so the session check, the
SEC-04 step and S-15 reuse it. One request therefore validates (and touches) the session once, and the
middleware and the handler cannot see two different callers. `audit.events.read` is not in
`IdentityOwned`, so the route keeps the general Access 401, not Identity's `session_invalid`.

## `audit.events.viewed`

Written by S-15 (see [S15-COURSE-AUDIT-VIEW-QUERY.md](S15-COURSE-AUDIT-VIEW-QUERY.md)): actor `User`,
the route course, `Success`, details `filterFrom`, `filterTo`, `resultCount`, and `filterType` /
`filterOutcome` when set. No event content. Writing it never calls the Access decision, so it cannot
start another decision or an `access.denied` record (no recursion with S-13).

## Rights matrix and evidence

Host tests run through the real `Platform.Api` (Program.cs composition, session middleware, Access,
S-08 policy, S-15, S-07 normalizer) with a test-only subject and test-only memberships
(`CourseAuditRouteHostFactory`). `CourseAuditSessionReuseTests` keeps the real session subject.

| Subject / context | Result | Test |
|-|-|-|
| Anonymous | 401, nothing read | `CourseAuditRouteHostTests.Anonymous_Gets401_WithoutEventsOrRead`; `CourseAuditSessionReuseTests.TheLimit_FollowsTheSessionAccount` |
| No valid session | 401 | `WithoutTestSession_TheSessionCheckStillApplies`; `CourseAuditSessionSubjectTests` (#433) |
| Teacher in K, request for K | 200, one `audit.events.viewed` | `TeacherOfK_Gets200_WithTheAllowlistedPage_AndExactlyOneViewRecord`, `CourseAuditRoutePostgresTests.TeacherOfK_SeesOnlyKInStableOrder_AndTheViewIsStoredOnce` |
| Teacher in K, request for L (T07) | 403, same body as for an unknown course, nothing read or recorded | `TeacherOfK_Gets403_ForL_LooksLikeAnUnknownCourse_AndNothingIsReadOrRecorded`, `CourseAuditRoutePostgresTests.TeacherOfK_Gets403ForL_AndNoViewOfLIsStored` |
| Teacher in K adds `?courseId=K` to a request for L | 403 | `QueryStringCourse_IsIgnored_OnlyTheRouteCourseIsAuthorized` |
| Student in K, blocked teacher | 403 | `StudentAndBlockedTeacher_Get403` |
| Assistant in K | 200 only with the exact delegated `audit.events.read` | `Assistant_NeedsTheExactDelegation` (3 cases); real store: `DelegatedAuditReadHttpTests` (ACC-07) |
| Revoked membership (T08) | 403 from the next request | `RevokedMembership_AppliesFromTheNextRequest` |
| Administrator without teacher membership in K | 403 | S-15: `HostAdministratorAccountWithoutCourseMembership_HasNoGlobalBypass` |
| Outsider with invalid or repeated filters | 403, not 400 | `CallerWithoutTheRight_Gets403_EvenWithInvalidOrRepeatedFilters` |

| Behaviour | Test |
|-|-|
| The route is mapped once, with `audit.events.read` on the route course | `Route_DeclaresAuditReadOnTheRouteCourse_AndIsMappedOnce` |
| Malformed course ID is not routed; no membership is read | `MalformedCourseId_IsNotRouted_AndNoMembershipIsRead` (2 cases) |
| T11: 14 refused filters → 400 with exactly the expected `field:code`, nothing read or recorded | `InvalidFilter_Gets400_WithFieldAndCode_AndNothingIsReadOrRecorded` |
| T11: boundary values (size 1 and 100, last allowed page, a 31-day range, `%2B` offset) reach the reader | `BoundaryValues_PassValidation_AndReachTheReader` |
| Script and SQL fragments in filters are not in the response or the log | `HostileFilterValues_AreNeverEchoed_InTheResponseOrTheLog` |
| Storage down → 503 without data or connection details, no view record | `StorageDown_Gets503_WithoutDataOrInternalDetails` |
| View record fails or throws → 503 and no event in the body or secret in the log | `ViewRecordUnavailable_Gets503_AndNoEventIsSent`, `ViewRecordWriterThrows_Gets503_AndNoEventIsSent` |
| SEC-04: over the limit → 429 with `Retry-After`, nothing read, no view record, no account ID in the body or log | `CourseAuditRateLimitHostTests.OverTheLimit_Gets429_WithRetryAfter_AndNoReadNoViewRecordNoData` |
| SEC-04: the limit is per account; another course does not add budget | `TheLimit_IsPerAccount_AndNotMultipliedByAskingForAnotherCourse` |
| SEC-04: refused callers always get 403 and do not use up a teacher's limit | `RefusedCallers_AlwaysGetTheSameDenial_AndDoNotUseUpTheTeachersLimit` |
| SEC-04: requests with refused filters count | `RequestsWithRefusedFilters_CountTowardsTheLimit` |
| SEC-04: the limit follows the account of the real session | `CourseAuditSessionReuseTests.TheLimit_FollowsTheSessionAccount` |
| SEC-04: limiter bounds, parallel use, configuration and startup validation | `CourseAuditRateLimiterTests` |
| One session validation per request; the view is recorded for the session account | `CourseAuditSessionReuseTests.OneRequest_ValidatesTheSessionOnce_AndTheViewIsRecordedForThatAccount` (fails with 2 validations without the `HandlerReadsSession` entry) |
| Stable order for equal times (`Id DESC`), page bounds, SQL course filter | S-07: `PostgresCourseAuditQueryTests` |
| Freshness, delegation, account state, read/record failures at the service | S-15: `Platform.Audit.Tests/CourseViewQueries` |

All identities and courses in tests are synthetic.

## Component architecture

```mermaid
flowchart LR
    Client["Client"] --> MW["AccessControlMiddleware<br/>(audit.events.read, course/{courseId})"]
    MW --> Subject["IdentitySessionSubjectProvider<br/>(session cookie, #433)"]
    MW --> Decision["IAccessDecision (Access, singleton)"]
    Decision --> Policy["CourseAuditReadPolicy (S-08)"]
    Policy --> Members["IMembershipReader<br/>(ACC-02 store / Development seed)"]
    MW --> Adapter["CourseAuditEventsEndpoint<br/>(Platform.Api)"]
    Adapter --> Limit["CourseAuditRateLimiter<br/>(SEC-04, per account)"]
    Adapter --> S15["ICourseAuditViewQueryService (S-15)"]
    S15 --> Subject
    S15 --> Decision
    S15 --> Query["S-07 normalizer and reader"]
    Query --> DB[("audit.events")]
    S15 --> Writer["ITrustedAuditWriter"]
    Writer --> DB
```

## Data flow and trust boundaries (input for S-18, member 7)

```mermaid
flowchart LR
    C["Client: untrusted route, query string, cookies"]
    subgraph TB1["TB1: server-side authorization"]
        A1["Middleware decision on route course"]
        L["SEC-04 limit for the allowed account"]
        A2["S-15 decision on route course"]
    end
    subgraph TB2["TB2: Audit data"]
        Q["Course query: course_id = route course (S-07)"]
        V["audit.events.viewed insert"]
    end
    C -->|"courseId from route only, session cookie"| A1
    A1 -->|"Allow"| L
    L -->|"within limit, raw filters"| A2
    A2 -->|"Allow + viewer account"| Q
    Q -->|"page of allowlisted DTOs"| V
    V -->|"Recorded: 200 with page"| C
    V -.->|"not recorded: 503, no data"| C
    Q -.->|"Invalid: 400 field/code; Unavailable: 503"| C
    L -.->|"limit used up: 429, no data"| C
    A1 -.->|"Deny: 401/403, no data"| C
    A2 -.->|"Deny: 401/403, no data"| C
```

The order is fixed: authorize, limit, authorize again, read, record the view, then send. A failed view
record means no data leaves the server.

## Demonstration (Development)

The Development host reads course roles from the LAB demo membership (`DevelopmentLaboratoryMembershipReader`
over `InMemoryCourseMembership`, filled in `Program.cs`). On course `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa`
the account `teacher@example.com` (`4444…`) is a teacher, so after signing in (with MFA) it gets 200;
`student@example.com` and accounts that are not on the course get 403; without a session the answer is 401.
The same seed also makes the account `1111…` a teacher of that course; that is its course role, not a
global administrator view (D4). This reader knows no delegations, so the assistant case is shown with the
ACC-07 HTTP test (`DelegatedAuditReadHttpTests`) instead. The password comes from `Seed__DevelopmentPassword`
in `.env` and is not written down here.

## Dependencies and open points

| Dependency | Owner | Status |
|-|-|-|
| S-07 query contract and SQL | member 4 | done: [PR #98](https://github.com/owlCoder/security-lab/pull/98) merged |
| S-15 protected query and `audit.events.viewed` | member 5 | done: [PR #450](https://github.com/owlCoder/security-lab/pull/450) merged |
| Session subject for `audit.events.read` | member 9 with Team 2 | done: [PR #433](https://github.com/owlCoder/security-lab/pull/433) merged |
| Real membership provider (ACC-02) and delegations (ACC-07) | Team 10 | done: [PR #172](https://github.com/owlCoder/security-lab/pull/172), [PR #441](https://github.com/owlCoder/security-lab/pull/441) merged; used outside Development |
| Teacher and assistant assignment (ACC-03, level J) | no team | open; until then teachers come from Development seeds only |
| D4: global view, events without a course, visible fields | members 5, 7, 9 with the assistant | provisional: only the course view, no automatic admin access, DTO without `details` |
| D5: query and request limits, failure of `audit.events.viewed` | members 4, 5, 6 | provisional: S-07 limits; 30 requests per 60 s per account; 503 before data |
| OPS-06: limits set by measurement under a documented load profile | members 4, 5, 6 (D5) or S-17 | open: no measurement yet. The index `(course_id, occurred_at, id)` supports the query |

The ACC-02 namespace `Platform.Membership` hides the short `Membership(...)` test helper, so the
S-14 tests call `AuditAuthorizationExamples.Membership(...)`.
