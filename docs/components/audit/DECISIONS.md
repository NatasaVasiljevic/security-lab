# Audit module: decisions and KT1 scope

**Status:** maintained by the Audit component (AUD-01, AUD-06), story S-03. A decision is
**accepted** only when its owner's confirmation is linked (pull request, review comment or
written answer). Until then it is **open** and the temporary rule applies.

## Decisions already taken in code

These were decided inside the Audit component and are visible in merged or proposed code.
They can still change through review.

| # | Decision | Reason | Where |
|-|-|-|-|
| A1 | The contract lives in `Platform.Audit/Contracts`; there is no separate contracts project. Only contract types and `AddAudit()` are public, everything else is `internal`. | `internal` gives the same protection without changing the skeleton from S-01. | PR #42 |
| A2 | `IAuditWriter.WriteAsync` returns `AuditWriteResult` (`Recorded`, `Rejected` with a stable code, `Unavailable`) instead of throwing for expected failures. | No silent success; same style as `Platform.Access` (records and enums). | PR #42, CONTRACTS.md |
| A3 | The draft has no actor, time or correlation ID. A separate `ITrustedAuditWriter` exists for server adapters. | The client cannot forge who, when or which request (AUD-01, SEC-01). | PR #42 |
| A4 | Details are an allowlist per event type, string values only, at most 20 keys and 2048 bytes; secret-like key names are rejected as an extra check. | The system cannot reliably detect every secret in free text, so free text is not accepted (AUD-03). | PR #42 |
| A5 | The catalog and draft validation belong to S-02; the writer (S-06) calls `AuditDraftValidator` before storing. | Avoids two validators for the same rules. Proposed in PR #42; member 3 to confirm. | PR #42 |
| A6 | `AuditEvent` is an immutable domain record with its own invariants, independent of the validator. A retry with the same `EventId` and content is not a conflict; the time is not compared. | Defence in depth (ADM-07); supports idempotent retries. | S-03 |
| A7 | Exception to A1: `IAuditContextProvider` is a public application integration port so the composition host can supply trusted server identity and correlation state without making the writer implementation public. `Platform.Identity.Tests` is a test-only friend assembly so its PostgreSQL integration test can exercise internal Audit persistence; production consumers still use only public contracts and composition entry points. | Keeps the runtime boundary explicit while avoiding public persistence types solely for cross-module integration testing. | PR #113 (merged 2026-11-14); confirmation of the module owner is not linked |
| A8 | Expected errors inside the module are returned as results, not thrown (#323, #336). `AuditEvent.Create` returns an internal `AuditEventResult`; the store returns `AuditAppendStatus` or `AuditEventReadResult`. Cancellation still propagates. Audit does not use `AuditMappingResult<T>` because it is in `Platform.Identity`, which already references `Platform.Audit`. Public contracts, the catalog and the schema do not change. | The course rule against exceptions for expected errors, without a circular dependency. | PR #341, PR #347 (merged); PR #354, PR #361 and PR #427 (merged on 2026-12-03, after `698f6440`); the course query part had no pull request on 2026-12-03 |
| A9 | Reading a stored row checks its structure and domain rules, not the current catalog or schema version. The current catalog and version are checked only for new records. | History cannot be changed, so valid older records must stay readable after a catalog change. | PR #347, [STORAGE-RESULTS.md](STORAGE-RESULTS.md) |
| A10 | For KT2, AUD-06 is delivered as a server-side API: `GET /api/courses/{courseId}/audit-events`. The team plan (v2.2, chapter 14) also lists a frontend table with filters and paging for members 4 and 5; that view is the next step and uses the same route without a contract change. Decided by members 4 and 5 on 2026-12-06. | The security requirements of AUD-06 are on the server: Access decides `audit.events.read` on the course before the query, one course per query, bounded filters, a DTO without `details`, and the page is sent only after `audit.events.viewed` is recorded. Each of these has a test. A frontend view would only display what this route returns. | `CourseAuditRouteHostTests`, `CourseAuditViewQueryServiceTests`, `CourseAuditQueryNormalizerTests`; the whole flow in `scripts/audit/demo-audit-live.ps1` (29 checks, [RELEASE-CHECK.md](RELEASE-CHECK.md)); member 5 confirms in the review of PR #599 |

## Open decisions from the team plan (v2.2)

| # | Question | Owner | Target | Temporary rule |
|-|-|-|-|-|
| D1 | Identity and membership sources; owners of AUD-02..05; does Identity switch to the Audit contract or keep its own `IAuditWriter` behind an adapter? | Member 9 | 03.11 | Identity part settled in code: Identity uses the Audit contract through `IdentityAuditProducer` (PR #113, MFA in PR #196) and its own `IAuditWriter` is removed. Membership sources and owners of AUD-02..05 remain open. Proposal: [INTEGRATION.md](INTEGRATION.md) S11-07, S11-08, S11-10. |
| D2 | Access DI lifetimes, explicit replacement of `NullAccessAuditWriter`, behaviour when the audit write fails. | Members 1, 5, 9 with Team 3 | 03.11 | Implemented by Team 3: one central access audit writer in the host (PR #197, merged 2026-11-20; see [D2: central access audit](#d2-central-access-audit-team-3)). **Accepted** on 2026-12-02: member 1 checked it on `main` and confirmed it ([comment on PR #383](https://github.com/owlCoder/security-lab/pull/383#issuecomment-7360374261)). Earlier proposal: [INTEGRATION.md](INTEGRATION.md) S11-01 to S11-05. |
| D3 | Shared transaction or transactional outbox for privileged changes; meaning of each outcome per producer. | Members 2, 3, 9 with producers | per producer | IDN-03 uses one PostgreSQL transaction for status, session revocation and Audit (PR #148, S-16 proof). On `main` at `698f6440`, unlock (IDN-05), MFA enabled and verified (IDN-06), revision review (REV-05) and course enrollment (ACC-02) also use `ITransactionalAuditWriter`, and administration (ADM-08) uses an outbox with an operator relay. Other privileged producers still require their own agreed transaction or outbox, and production grants for each producer are not verified; see [INTEGRATION.md](INTEGRATION.md) S11-06. |
| D4 | Global or administrator view of events; events without a course; which fields a teacher sees. | Members 5, 7, 9 with the assistant | before S-14 | Only the course view; no automatic global access. |
| D5 | Query limits and behaviour when writing `audit.events.viewed` fails. | Members 4, 5, 6 | before S-14 | Implemented: the S-07 limits (see [Query limits](#d5-query-limits-proposal-s-07)) apply on the AUD-06 route, and the route answers 503 without data when the `audit.events.viewed` record is not stored (S-15, PR #450; tests `ViewRecordFails_Gets503_AndNoEventIsSent` and `Query_WithoutConfirmedRecordedEvent_WithholdsThePage`). Member 4 proposed the query limits and accepted the SEC-04 limit of 30 requests per 60 s per account as a temporary value in the [review of PR #182](https://github.com/owlCoder/security-lab/pull/182#pullrequestreview-6193907399). Members 5 and 6 confirm in the review of the pull request that records this. |
| D6 | Audit volume of Deny decisions and load on the database. | Member 9 with Team 3 | before S-13 | No silent sampling of mandatory records; measure and alarm on loss. Proposal: [INTEGRATION.md](INTEGRATION.md) S11-04, S11-07. PR #197 (merged) removed Access aggregation: every Deny is written as its own record and a lost record raises `access.audit.lost` (see [D2](#d2-central-access-audit-team-3)). Still **open**: the volume is not measured, there is no limit, and member 9 confirmation is not linked. |
| D7 | KT1 and KT2 dates and team capacity. | Member 1 | 03.11 | 09–10.11 is a working assumption. Everyone re-estimates the stories. |
| D8 | Retention, restore and extra integrity protection. | Members 2, 7, 9 with ADM owners | KT2 | No public delete; stronger protection only with a justified design. Done: a trigger rejects UPDATE and DELETE (PR #203), and a test checks backup and restore of the Identity and Audit schemas (PR #269, [T13-BACKUP-RESTORE.md](T13-BACKUP-RESTORE.md)). Still open: retention, archive, RPO/RTO and full platform restore. |

## New questions found while working

| # | Question | Found in | Owner | Temporary rule |
|-|-|-|-|-|
| D9 | IDN-01 account registration (PR #40) creates accounts without an audit record, although it is a privileged action (spec 2.1). Add an `account.created` event type to the catalog? | `Platform.Identity` | Member 9 with Team 1 | Resolved in code after `698f6440`: PR #372 (merged 2026-12-01) adds `account.created` with a schema and tests, and the account and its record share one transaction. `CONTRACTS.md` notes that Team 12 confirmation of the contract is still pending. |
| D10 | Originally, three interfaces named `IIdentityContext` existed (`Platform.Api.Services.Identity`, `Platform.Identity.Contracts`, and the reference contract in the spec). Which one gives the current caller for the audit actor? | `Platform.Api`, `Platform.Identity` | Members 3 and 9 with Identity teams | Resolved in code for Audit (PR #113): `ServerAuditContextProvider` uses the session-based interface, now `Platform.Identity.Interfaces.Sessions.IIdentityContext`. The Laboratories module still has its own `IIdentityContext`, which Audit does not use. In Development, a LAB-03 denial with `X-Test-User` and no Identity session therefore has an `Anonymous` actor. The confirmation of the Identity teams is not linked. |
| D11 | `Platform.Identity.Tests` was not in `SecurityLab.slnx`, so its tests did not run locally or in CI. | `backend/SecurityLab.slnx` | Identity team; member 1 for CI | Resolved: the project is in `SecurityLab.slnx` (checked at `698f6440`). |
| D12 | `ChangeAccountStatus` wrote a free-text administrator reason into its audit detail, which conflicts with AUD-03. Proposed: a reason code. | `Platform.Identity` (originally `Platform.Api`) | Member 9 with Team 2 | Resolved in code (PR #148): the free text is not recorded; a refusal carries a reason code. The related question in CONTRACTS.md is tracked there. |
| D13 | `DefaultDenyAccessDecision` called the audit writer outside any `try`/`catch`, so a writer exception replaced the computed decision. | `Platform.Access` | Member 9 with Team 3 | Resolved in PR #197 (merged): the engine keeps the decision when the write fails and raises `access.audit.lost`. |
| D14 | Resolved in current code: Access returns `PolicyDenied` when a policy returns false and `PolicyError` on evaluation failure. | `Platform.Access` and REV-05 audit adapter | Member 9 with Team 3 | REV-05 preserves `policy_denied` separately; Audit accepts both codes. The revoked-grant HTTP test checks the stored reason (2026-11-06). |
| D15 | `SubjectRef.Id` is a free string, while the audit actor ID is an account GUID. | `Platform.Access` | Member 9 with Team 3 | The forwarder records nothing for a non-GUID subject and raises an alarm (S11-05). Done this way in PR #197 (`CentralAccessAuditWriter`, status `invalid_subject_id`). |

## D2: central access audit (Team 3)

Team 3 implemented D2 in [PR #197](https://github.com/owlCoder/security-lab/pull/197), merged on
2026-11-20 (`91062218`). [PR #329](https://github.com/owlCoder/security-lab/pull/329) later moved
Access to the Result pattern. Member 4 described the Audit team's position in
[a comment on PR #197](https://github.com/owlCoder/security-lab/pull/197#issuecomment-6915959617).
On 2026-12-02 member 1 confirmed D2 in
[a comment on PR #383](https://github.com/owlCoder/security-lab/pull/383#issuecomment-7360374261):
on `main`, `CentralAccessAuditWriter` is registered once before `AddAccessControl()`, writes only
denials, and a lost record raises event 6102, as the threat model requires. D2 is accepted. D6
stays open until member 9 confirms it and the volume is measured.

| Area | What Team 3 did |
|-|-|
| Where `access.denied` is written | `CentralAccessAuditWriter` and `AccessDeniedAuditMapper` in `Platform.Api/Security/AccessAudit`, registered once by `AddCentralAccessAudit()` before `AddAccessControl()`. The host owns it, so `Platform.Access` keeps no reference to `Platform.Audit`. |
| What is written | Only Deny decisions, as `access.denied` through `ITrustedAuditWriter`, in a new DI scope per write (singleton writer, scoped Audit writer). Allow decisions are not written. Denials made by the middleware itself (missing or legacy metadata, subject failure) are written with reason `policy_error`. A `course` resource with a GUID sets `CourseId`, so the course view (AUD-06) shows the denial. |
| Correlation | `AccessControlMiddleware` uses `HttpContext.TraceIdentifier`, which the S-10 middleware sets to a server-generated correlation ID (also returned in `X-Correlation-ID`). The record takes the ID from the decision (`CreateContext(request, decision)`), so the decision log and the record match. |
| Subject that is not an account GUID | No record and an alarm with status `invalid_subject_id`; the actor is never invented (D15). |
| Audit write failure | A result other than `Recorded`, a timeout or an exception is logged with `LogError` and event ID 6102 `access.audit.lost`, with only the event type, status and correlation ID. The decision is not changed. |
| Old audit chain | The `Resilient`/`Filtering`/`Aggregating`/`Logger` chain is removed; without the central writer, `AddAccessControl()` falls back to a logging writer. `Platform.Api` is the only host that calls `AddAccessControl()`, and a host test checks that it resolves `CentralAccessAuditWriter`, so the fallback is used only by tests. |
| Composition rules | Every action and policy is registered before `AddAccessControl()`; registering later is a startup error. `[DelegatedAuthorization]` and `DelegatesToLegacyAuthorization()` are obsolete and the middleware denies such endpoints (403). |

What replaces the removed Access audit chain:

| Removed from Access | After #197 | Tests |
|-|-|-|
| `AuditValueSanitizer`, `AuditIdentifier`, `AccessAuditRecordFactory` | Audit rejects instead of rewriting: an allowlist per event type, details without control characters and in a strict format, secret-like keys rejected, and the rejected value is never echoed. The mapper leaves out an invalid `action`, `policyId` or `policyVersion`. | `AuditDraftValidatorTests`, `AuditWriterTests`, `PlatformApi_AuditOmitsCrLfAndLogsOnlySafeFailureFields` |
| `FilteringAccessAuditWriter` | `CentralAccessAuditWriter` writes only Deny. | `Allow_IsNotWritten` |
| `AggregatingAccessAuditSink` | Removed on purpose: every Deny is its own record, nothing is merged or sampled (D6). | `ManyIdenticalDenials_AreEachStoredAsOwnRecord_AndNoneIsLostWhenTheHostStops` (100 identical denials, 100 records) |
| `AccessAuditFlushService` | Nothing to flush: the write is awaited inside the request, and `Recorded` is returned only after the INSERT. Stopping the host right after a burst of denials loses no record. | `EachDenial_IsStoredBeforeItsResponseIsReturned` and the test above |
| `ResilientAccessAuditWriter` | The caller bounds the write with `AccessDecisionOptions.AuditTimeout` in the engine and in the middleware. When Audit is down, every denial is still a 403 and raises one alarm. | `ACC05_Audit_writer_timeout_does_not_delay_403`, `AuditStoreDown_EveryDenialIsStill403_AndRaisesExactlyOneLostAlarm` |

Consequences for the Audit component:

- **S-13.** The S-13 forwarder ([PR #151](https://github.com/owlCoder/security-lab/pull/151)) and the central
  writer do the same job. Both registered together would store every Deny twice, so #151 was closed
  without merging and the central writer covers S-13.
- **Audit tests.** The Audit tests register `AddAudit()` before `AddAccessControl()`, and the Testing probe
  endpoints declare `RequireAccess("audit.events.read")` on a synthetic probe course instead of
  `[DelegatedAuthorization]`.

Resolved in #197: the course of the denied resource (`047fe2d`), the non-GUID subject (D15) and
the alarm on lost records (`3b3c6d8`). State of the two points that had to be agreed with Team 3:

| Point | Our contract | State on `main` at `698f6440` | Owner |
|-|-|-|-|
| Timeout of the audit write | A denial is written with its own short timeout and is not cancelled when the client disconnects ([INTEGRATION.md](INTEGRATION.md) S11-04, point 5). | Resolved in code: the engine and the middleware both use `AccessAudit.WriteAsync`. Its timeout (`AuditTimeout`) is not linked to the request, and when it expires, cancellation of the write is requested. Tests: `ACC05_AuditTimeoutCancelsWriterOperationAndPreservesDenial`, `ACC05_Audit_writer_timeout_does_not_delay_403`, `ACC05_RequestAbortedDoesNotCancelAuditBeforeIndependentTimeout`. | Team 3, member 9 |
| Volume (D6) | Measure before any filtering. | Open: every Deny is written; tested with 100 identical denials, but production volume is not measured and there is no limit. | Team 3, member 9 |

## D5 query limits (proposal, S-07)

Implemented in `CourseAuditQueryNormalizer` and `CourseAuditQueryLimits`. Proposed by member 4;
members 5 and 6 to confirm (see D5 above). Every refused value is a 400 in S-14 with a field name and a stable
code (`Required`, `InvalidFormat`, `UnknownValue`, `OutOfRange`); the value itself is never returned.

| Filter | Rule |
|-|-|
| `courseId` | From the route, mandatory, not empty. The SQL always has `course_id = @course`. There is no global mode. |
| `page`, `pageSize` | Decimal digits only (at most 6). Defaults 1 and 50; `page >= 1`; `pageSize` 1 to 100; `(page - 1) * pageSize <= 10 000` (T11). |
| `type` | Exact event type from `AuditEventCatalog`, case-sensitive. |
| `outcome` | `success`, `denied` or `failure` (lower case, as in `audit.events.viewed`). |
| `actorId` | GUID in `D` format, not empty. |
| `correlationId` | `[A-Za-z0-9._-]{1,64}`, the same rule as the audit contract. |
| `from`, `to` | ISO 8601 date and time with `Z` or `+hh:mm`/`-hh:mm` (no date-only or local time), at most 40 characters, converted to UTC. `from` inclusive, `to` exclusive, `from < to`, range at most 31 days. |
| no date | Last 7 days up to the current server time. |
| only `from` | `[from, from + 7 days)`. |
| only `to` | `[to - 7 days, to)`. |

Sorting is `occurred_at DESC, id DESC` (index `ix_audit_events_course_time_id`). Instead of a
`COUNT`, the query reads `pageSize + 1` rows and returns `hasNextPage`; there is no total count.
`hasNextPage` is false on the last page the offset limit allows, so it never points to a refused page.
Offset pages are not a snapshot: new events can shift later pages. A cursor stays a KT2 option.
The DTO is an allowlist (id, time, type, outcome, actor kind and id, resource, correlation ID);
`details` is not selected from the database until D4 decides field visibility.
A storage failure gives `Unavailable` (503) without exception text.

In S-14 a `+` in a query-string offset must be sent as `%2B`, otherwise it arrives as a space
and the time is refused.

## KT1 scope

This section is a historical record of KT1. The KT2 state is in
[AUD-01-AUD-06.md](../AUD-01-AUD-06.md).

The official KT1 minimum comes from `docs/CHECKPOINT_1.md`: started code and behaviour,
individual contribution, component architecture, DFD with trust boundaries, a short
demonstration and a plan for the remaining work. Documentation alone is not enough.

### Minimum for KT1

| Item | Stories | State on 09.11 |
|-|-|-|
| Audit module skeleton, solution and CI that fails on zero tests | S-01 | Done (PR #35) |
| Audit contract, event catalog, draft validation and T03 tests | S-02 | Done (PR #42) |
| Domain record, decisions and KT1 scope | S-03 | Done (PR #51) |
| Threat model, security matrix and DFD of the Audit component | S-04, S-18 | Done for S-04 (PR #76); the DFD predates later merges and is updated in S-18 |
| A verifiable write of an event, at least in memory and clearly marked as such | S-06, S-12 | Writer done (PR #72), PostgreSQL storage (PR #73); IDN-03 status change writes through `ITransactionalAuditWriter` (PR #148); S-12 PR #113 open |
| Individual evidence for each of the 10 members | S-20, S-21 | S-20 in [AUD-01-AUD-06.md](../AUD-01-AUD-06.md); S-21 done on 2026-12-04 in [RELEASE-CHECK.md](RELEASE-CHECK.md) |

If the AUD-06 endpoint is shown as working, server-side authorization and course isolation are
mandatory. An unfinished endpoint stays unreachable, and every stub is labelled as a stub.

### Extended internal goal for KT1

PostgreSQL storage with migration and restricted runtime rights (S-05, S-16), the Access adapter
(S-13), the course query API with test memberships (S-07, S-14, S-15), correlation context (S-10)
and integration tests against PostgreSQL (S-09). These are team goals, not an official KT1
condition. Unfinished items move to the KT2 backlog with a new date.

## Story estimates

The plan's 113 story points are the historical estimate from v2.1. Every member re-estimates
their own stories at the team sync; the new value is entered in Tapiz and here.

S-18 moved from member 7 to member 1 (done in PR #247). S-21 was to move from member 1 to member 7,
but stayed with member 1 (done in PR #497). S-14 moved from member 4 to member 9, who built it
(PR #433, PR #182), with the agreement of member 4 in the
[review of PR #182](https://github.com/owlCoder/security-lab/pull/182#pullrequestreview-6193907399).
The plan estimates did not change.

| Story | Owner | Plan SP | New SP | Card in Tapiz |
|-|-|-|-|-|
| S-01 | 1 | 5 | done | |
| S-02 | 8 | 5 | done | |
| S-03 | 8 | 3 | | |
| S-04 | 7 | 5 | | |
| S-05 | 2 | 5 | | |
| S-06 | 3 | 5 | | |
| S-07 | 4 | 5 | 5 | S-07 CourseAuditQuery |
| S-08 | 5 | 5 | | |
| S-09 | 6 | 5 | | |
| S-10 | 10 | 5 | | |
| S-11 | 9 | 3 | | |
| S-12 | 3 | 8 | | |
| S-13 | 9 | 8 | | |
| S-14 | 9 | 8 | | |
| S-15 | 5 | 5 | | |
| S-16 | 2 | 5 | | |
| S-17 | 6 | 5 | | |
| S-18 | 1 | 8 | | |
| S-19 | 10 | 5 | | |
| S-20 | 8 | 5 | | |
| S-21 | 1 | 5 | | |

## Change history

| Date | Change |
|-|-|
| 2026-11-03 | Initial register, KT1 scope and estimate table (S-03) |
| 2026-11-03 | Links to the S-11 proposals; new questions D13 to D15 (S-11) |
| 2026-11-05 | D5 query limits proposal and S-07 course query (S-07) |
| 2026-11-09 | KT1 minimum state updated; link to the component document (S-20) |
| 2026-11-12 | D2: Team 3 central access audit (proposed, not merged); Audit tests aligned with the ACC-05 composition rules (S-11) |
| 2026-11-17 | D2 updated to PR #197 (`8d73858`): what replaces the removed Access audit chain, with tests; D13 and D15 done in #197; open point on the audit write timeout (AUD-01) |
| 2026-12-03 | D2 accepted with the confirmation of member 1 (comment on PR #383); D9 resolved in code by PR #372; A8 updated for PR #354, #361 and #427 (S-20) |
| 2026-12-01 | KT2 update (S-20): #197 is merged and the timeout point is resolved in code, but D2 and D6 stay open without linked confirmations; D3 and D8 updated; D10 to D12 resolved in code; new A8 (Result pattern) and A9 (reading older records); S-18 moved to member 1 and S-21 to member 7 |
| 2026-12-04 | S-21 stayed with member 1 and is done (PR #497); S-14 moved from member 4 to member 9 (review of PR #182); KT1 minimum and story estimates updated (S-20) |
| 2026-12-06 | D5 implemented on the AUD-06 route (S-07 limits, 503 when `audit.events.viewed` is not stored, PR #450 and PR #182); member 4 accepted the SEC-04 limit in the review of PR #182, members 5 and 6 still to confirm (member 4) |
| 2026-12-06 | A10: AUD-06 delivered as a server-side API for KT2; the frontend view from the plan is the next step (members 4 and 5) |
