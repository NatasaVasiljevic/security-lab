# Audit module: agreements with other teams (S-11)

**Story:** S-11, owner member 9, review member 10, extra reviewer member 1.
**Requirements:** AUD-01, AUD-06, with AUD-03, AUD-04, ACC-05, ACC-08, IDN-02, IDN-03, IDN-05.
**Status:** checked against `main` at `c9c47dba` (2026-12-06). Most agreements are done in code;
S11-10 is still a proposal. A row counts as accepted or done only when the
[status table](#status-of-each-agreement) links a confirmation from the owner (a reviewed pull
request, a review comment or a written answer). Until then the temporary rule applies. The
proposals and findings below keep their original text as the history of each agreement.

This file collects what the Audit component needs from other teams before S-12, S-13, S-14 and
S-16 start, what we propose, and what we found in the code. It feeds the open decisions D1, D2,
D3 and D6 in [DECISIONS.md](DECISIONS.md) and the contract in [CONTRACTS.md](CONTRACTS.md).

## Counterparts

| Counterpart | Requirements | What we need from them | Contact in Team 12 |
|-|-|-|-|
| Team 3, Access | ACC-05, ACC-08 | DI lifetimes, a public way to register an action and its policy, behaviour when the audit writer fails, mapping of denial reasons | Members 9, 1 and 5 |
| Team 1, Identity login | IDN-02 | Where `auth.login` and `auth.logout` are written, which actor is used, behaviour when the audit write fails | Members 9 and 3 |
| Team 2, Identity account status | IDN-03 | Moving `account.status.change` to the shared contract, reason codes instead of free text, transaction | Members 9, 3 and 2 |
| IDN-05 owner (rate limiting) | IDN-05 | Whether and how often `auth.login.throttled` is written | Member 9 |
| IDN-05 owners (#270) | IDN-05, SEC-04 | Contract agreed (#278; accepted in #301, status row S11-12). Done in #270: the MFA HTTP limiter calls `MfaThrottledAsync` (PR #349), and the unlock clears the MFA lockout with `lockoutKind` (PR #547) | Member 9 |
| Team 21, courses and groups | ACC-01, ACC-06 | Catalog entries for course and group changes, mapping of service denials (S11-14, #321) | Members 4, 2 and 3 |
| Membership and delegation owner | ACC-03, ACC-07 | Who owns them; a reader for current membership and delegation (AUD-06); producing `course.*` events | Members 9 and 5 |
| Owners of AUD-02..05, AUD-07 and ADM-01, ADM-05, ADM-07 | AUD, ADM | Who owns them; correlation (AUD-04); retention and archive | Members 9, 10, 2 and 7 |
| Course assistant | | Events without a course, administrator view, KT1/KT2 dates | Member 1 (dates), member 9 (scope) |

The owner of ACC-03 and ACC-07 and the owners of AUD-02..05, AUD-07 and ADM-01/05/07 are not
listed in [PROJECT_COMPONENTS.md](../../PROJECT_COMPONENTS.md). Finding them is the first step of
agreements S11-07 and S11-08.

## What the code shows today

Checked on `main`, commit `0a4f3d1`. These are facts that the proposals below depend on.

| # | Finding | Where | Why it matters |
|-|-|-|-|
| F1 | `AddAccessControl()` registers `IAccessDecision` and `IAccessAuditWriter` as singletons. | `Platform.Access/Composition/AccessServiceCollectionExtensions.cs` | A writer that uses a scoped `DbContext` cannot be injected into a singleton decision (captive dependency). |
| F2 | `DefaultDenyAccessDecision.DecideAsync` calls `auditWriter.WriteAsync` after the decision and outside any `try`/`catch`. The request's cancellation token is passed to the writer. | `Platform.Access/Application/Services/DefaultDenyAccessDecision.cs` | An exception from the writer replaces the decision with an exception. A cancelled request can drop the audit record of a denial. |
| F3 | `IActionCatalog` and `IAccessPolicyRegistry` only read. `Register` exists only on `InMemoryActionCatalog` and `InMemoryAccessPolicyRegistry`. Identity resolves these concrete classes after `Build()` and calls `Register`. | `Platform.Identity/Composition/IdentityAccessRegistration.cs` (removed: Identity actions are now registered with `AddAccessAction` before the container is built) | Other modules depend on Access infrastructure classes. Registration happens after the container is built, so a duplicate is found only when that code runs. |
| F4 | When a policy returns `false`, the decision is `Deny` with reason `PolicyError`. The same reason is used when the policy throws. | `DefaultDenyAccessDecision.cs` | An `access.denied` record cannot tell a normal refusal from a broken policy. |
| F5 | `SubjectRef.Id` is a `string` (the demo uses `"demo-student"`). `AuditActor.Id` is a `Guid?`. | `Platform.Access/Domain/Models/SubjectRef.cs`, `Platform.Audit/Contracts/AuditActor.cs` | The forwarder needs a rule for subjects whose ID is not an account GUID. |
| F6 | Identity has its own `IAuditWriter` (`void Write(AuditEvent)`), registered as the singleton `LoggerAuditWriter`, which writes to `ILogger`. The caller sets actor, time, outcome as a string and a free-text detail. | `Platform.Api/Services/Identity/IAuditWriter.cs`, `Adapters.cs` | Conflicts with decision A3 (actor and time come from the server, not the caller) and with AUD-03 (no free text). A log line is not a guaranteed audit record. **Resolved:** login and logout moved to `IdentityAuditProducer` (PR #113), MFA moved there too and the old interface, `LoggerAuditWriter` and `AuditEvent` were removed (PR #196). |
| F7 | `ChangeAccountStatus` writes `account.status.change` (catalog: `account.status.changed`) after `accounts.Save`, with detail `Old->New reason=<free text up to 200 characters>`. | `Platform.Api/Services/Identity/ChangeAccountStatus.cs` | Name mismatch, free text, and no transaction between the change and its record. **Resolved:** `ChangeAccountStatus` writes `account.status.changed` through `ITransactionalAuditWriter` in the same PostgreSQL transaction as the status change (and, for a blocked or archived account, the session revocation), with `oldStatus`, `newStatus` and reason codes and without the administrator's free text (PR #148). |
| F8 | `LoginAccount` writes no audit record. `SessionValidationMiddleware` writes `session.validation`, which is not in the catalog. | `LoginAccount.cs`, `Middlewares/SessionValidationMiddleware.cs` | AUD-01 requires a record of login. A new event type needs a catalog change (decision A4). **Resolved:** login is now `LoginService`, which writes `auth.login` through `IdentityAuditProducer` (PR #113). `session.validation` is no longer written (removed in PR #92), so no catalog change is needed. |
| F9 | Correlation IDs come from different places: `HttpContext.TraceIdentifier` in the session middleware, `Guid.NewGuid()` in the Access demo endpoint. | `Program.cs`, `SessionValidationMiddleware.cs` | The same request cannot be followed from the HTTP call to the decision and the audit record (AUD-04). |
| F10 | `Platform.Api` sees two interfaces named `IAccessDecision`: `Platform.Access.Contracts.IAccessDecision` and the one in its Laboratories module. It also has two `IIdentityContext`: Identity (`SessionIdentityContext`) and the Laboratories module (`AnonymousIdentityContext`, `FakeIdentityContext`). **Update (#265):** there were three `IAccessDecision`; the Identity one was renamed to `IAccountAdministrationDecision` (implementation `AdminOnlyAccountAdministrationDecision`), and the Identity `StubIdentityContext` and `AnonymousIdentityContext` were removed. | `Program.cs` aliases the Access interface as `PlatformAccessDecision`; the `IdentityAccessDecision` alias is gone (#265) | The audit actor must come from one agreed identity source (D10). |
| F11 | Team 12 has no row in `PROJECT_COMPONENTS.md`. | `docs/PROJECT_COMPONENTS.md` | Added by this story. |

## Proposals

### S11-01 DI lifetimes (Team 3, members 1 and 5)

- When the audit forwarder (S-13) replaces `NullAccessAuditWriter`, `IAccessDecision` and
  `IAccessAuditWriter` become **scoped together**, in `Platform.Access/Composition`, reviewed by
  Team 3.
- `IActionCatalog` and `IAccessPolicyRegistry` stay singletons. They are filled once before the
  first request and hold no request data.
- A policy that needs membership or the current identity is resolved per request (scoped or
  through a factory), never captured in a singleton.
- Proof: `CompositionScopeTests` and `HostStartupScopeTests` already build the container with
  `ValidateScopes` and `ValidateOnBuild`. S-13 adds a case with the real forwarder.

### S11-02 Replacing `NullAccessAuditWriter` explicitly (Team 3, member 1)

- Order in `Program.cs`: `AddAccessControl()`, then `AddAudit()`, then a host method
  `AddAccessAuditForwarding()` (name is a proposal) that **replaces** the registration with
  `services.Replace(...)`. No reliance on "last registration wins".
- A test checks that exactly one `IAccessAuditWriter` is registered and that it is the forwarder,
  not `NullAccessAuditWriter`, outside the `Test` environment.
- `Platform.Access` keeps no reference to `Platform.Audit`. The forwarder lives in the host or in
  `Platform.Audit/Infrastructure` and implements `IAccessAuditWriter`.

### S11-03 Public registration of actions and policies (Team 3, member 5)

Finding F3. Proposal for Team 3 to choose from:

```csharp
// in Platform.Access.Composition, called before Build()
services.AddAccessAction("audit.events.read", sp => new CourseAuditReadPolicy(...));
```

- Registration happens during composition, once per action. A duplicate action or a missing
  policy fails at startup with a clear message.
- Modules no longer resolve `InMemoryActionCatalog` or `InMemoryAccessPolicyRegistry`. Existing
  Identity registration moves to the new method in the same or a follow-up pull request,
  reviewed by Identity.
- The Audit component registers `audit.events.read` with resource `Course/{courseId}` (S-08).
  We do not create an attempt or other fake resource to pass a policy.

### S11-04 What happens when the audit write fails inside an access decision (Team 3, members 1 and 9)

Finding F2. Proposal:

1. **The forwarder does not throw for expected failures.** It calls `ITrustedAuditWriter`,
   which returns `Unavailable` instead of throwing. On `Unavailable` or `Rejected` it raises a
   technical alarm (log with event type, status and correlation ID only, no details) and returns.
2. **Team 3 adds a guard** around `auditWriter.WriteAsync` in `DefaultDenyAccessDecision`, as
   defence in depth: any exception other than cancellation is caught, an alarm is logged, and the
   already computed decision is returned. Changing `Platform.Access` is their decision.
3. **Deny stays deny.** A failed audit write never changes a `Deny` into an `Allow`, and never
   turns a decision into a 500 that the caller might handle as success.
4. **Allow decisions are not forwarded.** The catalog has only `access.denied`. A privileged
   change that was allowed is recorded by its own producer under S11-06, not by the forwarder.
5. **Cancellation:** the forwarder writes a denial with `CancellationToken.None` and its own short
   timeout, so a client that disconnects does not erase the trace of the denial.

Required tests (S-13, group T10): writer throws, writer returns `Unavailable`, request cancelled
after the decision; in every case the caller receives the computed decision and exactly one
or zero records exist, never two.

### S11-05 Mapping a decision to `access.denied` (Team 3, members 9 and 8)

| Access field | Audit field | Rule |
|-|-|-|
| `Subject = null` | actor `Anonymous` | |
| `Subject.Id` that is an account GUID | actor `User` with that ID | |
| `Subject.Id` that is not a GUID (finding F5) | none | Proposal: Access agrees that `SubjectRef.Id` is the account GUID. Until then the forwarder writes nothing for such subjects and raises an alarm; it does not invent an actor. |
| `Action` | detail `action` | Copied only if it matches the `ActionId` format. Otherwise the detail is left out and an alarm is raised; the raw value is never stored or logged. |
| `DenialReason` | detail `denialReason` | `Unauthenticated` → `unauthenticated`, `AccountNotActive` → `account_not_active`, `UnknownAction` → `unknown_action`, `NoPolicy` → `no_policy`, `PolicyDenied` → `policy_denied`, `PolicyError` → `policy_error`. |
| `PolicyId`, `PolicyVersion` | details `policyId`, `policyVersion` | Only when present and valid. |
| `Resource` of type `Course` | `CourseId` | Only from a trusted resource resolver, never from `Details` or client input. Other resource types: no course. |
| `CorrelationId` | `AuditContext.CorrelationId` | Must be the request's server correlation ID (S11-09). |

REV-05 update (2026-11-06): Access already returns `PolicyDenied` for an expected
policy refusal and `PolicyError` for an evaluation failure. The adapter preserves
that distinction and the Audit value allowlist accepts `policy_denied` as an additive
change. The existing revoked-grant HTTP test checks the persisted value, actor,
server correlation ID and exactly one denial event. Historical records are unchanged.

### S11-06 Transaction or outbox for privileged changes (D3; members 2, 3, 9 with producers)

- **Proposal for KT1 (demo producer, S-12):** variant A, one database transaction. The business
  change and the audit `INSERT` are committed together on the same PostgreSQL connection. If
  either fails, both are rolled back and the producer returns a generic technical error.
- **For KT2:** variant B (transactional outbox) is considered only for a producer that cannot
  share the transaction (another database or an external identity provider).
- **IDN-03 implementation (PR #148):** `ChangeAccountStatus` uses the persistent
  `identity.accounts` row and enlists the status update, session revocation and Audit insert in
  one PostgreSQL transaction through `ITransactionalAuditWriter`.
- **S-16 proof:** `AccountStatusChangeIntegrationTests` forces an unavailable Audit writer and
  verifies the status, session and absence of an Audit row through fresh service scopes. The
  transaction is not committed when mandatory Audit persistence fails.

### S11-07 Identity events (Teams 1 and 2, IDN-05 owner; members 9 and 3)

Proposal: Identity calls the shared contract (`IAuditWriter` for normal requests,
`ITrustedAuditWriter` for login before the session exists) instead of its own `IAuditWriter`. An
adapter that copies free text from the old interface is not acceptable (AUD-03).

PR #113 implements the login/logout producer and event mapping described below. Its login
fail-closed choice (revoke the newly created session and return a generic `503` when mandatory
Audit persistence is unavailable) is pending confirmation from the Team 1 Identity owner.
PR #148 supplies the separate IDN-03 account-status transaction and S-16 rollback proof described
in S11-06; the two changes share the same Audit contracts and composition.

IDN-06 (event types and schemas from #243, MFA flow in #232) adds `auth.mfa.enrollment.started`, `auth.mfa.enabled`
and `auth.mfa.verified`. MFA enabled and MFA verified are written through `ITransactionalAuditWriter`
in the same transaction as the identity change (no record, no commit, `503`); refusals go through
`ITrustedAuditWriter` and stay refusals when the write fails. Every refusal carries a `reasonCode`
from the list in CONTRACTS.md (producer methods): a wrong or replayed code is `Failure`, the attempt
limit is `Denied` with `attempt_limit`. With this, Identity has no audit
path outside the shared contract.

Over HTTP, the `Unauthenticated` and `Forbidden` rows of the two administrator tables below are not
reached. Both routes are Identity routes: `SessionCheckMiddleware` answers a missing or invalid
session with `401 session_invalid`, and the Access middleware refuses a signed-in caller who is not
an administrator before the handler and records `access.denied`. Those refusals are therefore not
found under `account.status.changed` or `account.unlocked`; the rows apply to direct calls of the
services.

`account.status.changed` (IDN-03), from `ChangeAccountStatus`:

| `ChangeStatusOutcome` | Audit outcome | Actor | `reasonCode` |
|-|-|-|-|
| `Success` | Success | `User` (administrator) | none; `oldStatus`, `newStatus`, in the same transaction as the change (PR #148) |
| `Unauthenticated` | Denied | `Anonymous` | `unauthenticated` |
| `Forbidden` | Denied | `User` | `not_administrator` |
| `InvalidStatus` | Failure | `User` | `invalid_status` |
| `NotFound` | Failure | `User` | `account_not_found` |
| `SelfChangeNotAllowed` | Failure | `User` | `self_change` |
| `InvalidTransition` | Failure | `User` | `invalid_transition` |
| `Unavailable` | no record; the change is rolled back | | |

The administrator's free-text reason is not stored (D12). If a reason is required, Team 2 and the
Audit component agree a short list of codes.

`account.unlocked` (IDN-05, administrator unlock, PR #219), from `UnlockAccount`. Every record has
the target account as its resource. A refusal is written in its own short transaction and a failed
write does not change the answer.

| `UnlockAccountOutcome` | Audit outcome | Actor | `reasonCode` |
|-|-|-|-|
| `Success` | Success | `User` (administrator) | none; `lockoutEnd` and `lockoutKind` from `IdentityAuditProducer.CreateAccountUnlockedDraft`, in the same transaction as clearing the lockout |
| `Unauthenticated` | Denied | `Anonymous` | `unauthenticated` |
| `Forbidden` | Denied | `User` | `not_administrator` |
| `SelfChangeNotAllowed` | Failure | `User` | `self_change` |
| `NotFound` | Failure | `User` | `account_not_found` |
| `NotLocked` | Failure | `User` | `not_locked` |
| `Unavailable` | no record; the unlock is rolled back | | |

`auth.login` (IDN-02), from `LoginService` through `IdentityAuditProducer` (PR #113, finding F8).
A login refused because of the credentials, the lockout or the account status always answers
`InvalidCredentials`; only the audit record tells these cases apart. A database failure inside the
credential check itself (`CredentialVerifier.VerifyAsync`) is not mapped to a login outcome and
leaves no `auth.login` record.

| Case | `LoginOutcome` | Audit outcome | Actor | Resource | `reasonCode` |
|-|-|-|-|-|-|
| Session created | `Success` | Success | `User`, through `ITrustedAuditWriter` after the session is persisted, with `CancellationToken.None` | `Account` | none |
| Missing or too long email or password | `InvalidRequest` | Failure | `Anonymous` | none | `invalid_request` |
| Wrong email or password | `InvalidCredentials` | Failure | `Anonymous` | none | `invalid_credentials` |
| Locked account (IDN-05) | `InvalidCredentials` | Failure | `Anonymous`; the caller is not proven to own the account | `Account` | `account_locked` |
| Valid credentials, blocked or archived account | `InvalidCredentials` | Failure | `User` (open question 3 in CONTRACTS.md) | `Account` | `account_blocked`, `account_archived` |
| Account deactivated between the check and the session | `InvalidCredentials` | Failure | `User` | `Account` | `account_inactive` |
| MFA state cannot be read | `Unavailable` | Failure | `User` | `Account` | `mfa_unavailable` |
| Session not created | `Unavailable` | Failure | `User` | `Account` | `session_unavailable` |
| Success record not `Recorded` | `Unavailable` | no second record; the new session is revoked | | | |

- The typed email is never stored, even hashed. Both outcomes may carry `sourceAddress`
  (IDN-22, catalog field from PR #255; format in CONTRACTS.md).
- `auth.logout`: the actor is captured before the session is closed.
- `auth.login.throttled` (IDN-05): one record per refused request is the default. If the volume
  is too high, the IDN-05 owner and member 9 agree a documented limit; no silent sampling. This
  event carries no details, so the client IP address is not stored with it.
- `auth.mfa.throttled` (#270, agreed: contract in #278, accepted in #301, row S11-12): IDN-05
  owns the HTTP integration. One write attempt per request refused by the MFA HTTP policy,
  without silent sampling. Only `Denied` with `Anonymous` and server correlation is accepted; no
  account, course, IP or details. It is distinct from the per-account MFA attempt-limit event.
  The producer and catalog are on `main`; the HTTP callback is wired in PR #349 (#270). Audit
  failure must preserve the 429, with a short write timeout and its own scope, as for login.
- `account.unlocked.lockoutKind` (#270, agreed: contract in #278, accepted in #301, row S11-12):
  `password`, `mfa` or `both`, Success only. The unlock uses the factory and emits `password`,
  `mfa` or `both` transactionally, from the lockouts it actually cleared. For `both`,
  `lockoutEnd` is the latest cleared end and there is no separate MFA expiry field: login needs
  both factors, so the latest end is when the account would have become usable again, and
  `lockoutKind` already shows that the MFA step was reached.
  The MFA lock is visible only best effort through `auth.mfa.verified` (`Denied`,
  `attempt_limit`): that record is written through `ITrustedAuditWriter` after the lock is stored,
  outside its transaction, carries no expiry, and is also written for attempts refused while the
  lock lasts. A separate field can still be added later as an additive change. MFA clearing
  at unlock is done (#270, PR #547).
- `session.validation` is no longer written (PR #92), so it needs no catalog entry.
- When the audit write of a login fails, the behaviour of authentication is decided by the
  Identity team. The Audit component asks only that the failure is visible (alarm) and that the
  login is never reported as audited when it was not.

### S11-08 Membership and delegation (ACC-03, ACC-07 owner; members 9 and 5)

- First, find the owner. Until then S-08 uses test doubles that are clearly marked as such.
- AUD-06 needs a server-side reader that answers, for the current request, whether an account is
  an active teacher of course K or has a valid delegation of `audit.events.read` in K. No cache
  across requests, so a revoked right applies to the next request.
- The reader returns `Allowed`, `Denied`, `NotFound` or `Unavailable`. `Unavailable` never gives
  access.
- Membership changes produce `course.member.role.changed` and `course.delegation.*` under the
  transaction rule of S11-06. Delegation expiry is written by a background job with a `Service`
  actor.
- Agreed for ACC-02 (Team 10, PR #172, confirmed by @Bojan763): enrolling a student writes
  `course.member.role.changed` with `Success`, a server-side `User` actor (the enrolling teacher
  or administrator), the required `CourseId`, an `Account` resource for the enrolled student and
  details `oldRole=none`, `newRole=student`. The membership row and the audit record are written
  through `ITransactionalAuditWriter` in one PostgreSQL transaction, with the Audit schema in the
  same database. If the record is not `Recorded`, the membership is not committed and the API
  returns 503. Denied enrollments are recorded by the Access module (`access.denied`). Code:
  `Platform.Membership/Application/MembershipAuditEvents.cs`,
  `Platform.Membership/Infrastructure/Persistence/EfMembershipStore.cs`.

### S11-09 Correlation (AUD-04 owner; member 10)

- One server-generated correlation ID per request, kept in a scoped context set by middleware at
  the start of the pipeline. Access requests, audit records and structured logs read it from
  there (finding F9).
- An incoming `X-Correlation-Id` is ignored until its format and length are agreed (open
  question 5 in CONTRACTS.md).
- Before adding a second middleware, member 10 checks with the AUD-04 owner who owns it.

### S11-10 Owners, retention and the course view (AUD/ADM owners and the assistant)

- Ask who owns AUD-02..05, AUD-07, ADM-01, ADM-05 and ADM-07, and whether any of them already
  plans its own audit store. There must be one audit store and one contract.
- Retention, archive and anonymization (D8): no public delete or export until agreed.
- Events without a course and an administrator view (D4): proposal to the assistant is that the
  teacher API shows only events of course K, and that events without a course are not shown
  there.

### S11-14 Course and group events (Team 21, ACC-01 and ACC-06; members 4, 2 and 3)

Agreed in [#321](https://github.com/owlCoder/security-lab/issues/321); status row S11-14.

- **Catalog.** Five new types, schema version 1: `course.created`, `course.archived`,
  `course.group.created`, `course.group.member.added` and `course.group.member.removed`. Each needs
  a `CourseId` that the server has established, and a successful change also needs its resource.
  The two member events need `groupId`. The new resource type `Group` is accepted only by the
  schemas that list it. Team 21 adds the catalog entries, the validator tests and the `CONTRACTS.md`
  rows in its own pull request, and Team 12 reviews it. The entries are on Team 21's branch (#386,
  merged into `feature/acc-integration-member1`), not yet on `main`.
- **Successful changes** go through `ITransactionalAuditWriter` in the business transaction. The
  change is committed only after `IsRecorded`; otherwise it is rolled back and the API answers 503.
- **Denials by the Team 21 service after an Access Allow** (`course.archive`, `group.create`,
  `group.member.add`, `group.member.remove`, `material.read`) write one `access.denied` with that
  `action`. Identifiers that come only from the route or the body are left out. A denial already
  recorded by the central Access module is not written again. If the denial record fails, a
  technical trace is logged and the HTTP answer does not change.
- **Refused `course.create`:** `access.denied` with `action=course.create`, without `CourseId` and
  resource (never a route value or `Guid.Empty`).
- **`material.read`:** confirmed `NotCourseMember`, `NotInGroup` and `CourseArchived` become
  `policy_denied`, and `AccountNotActive` becomes `account_not_active`. `NoRule` (a valid reference
  whose rule is confirmed absent) is `access.denied` without `CourseId`, resource and reason.
  `UnknownAction`, `UnknownCourse` and `UnknownVisibility` are not mapped to `policy_denied`. A
  failure of the Membership source is a technical alarm, not a denial, even when the client gets
  the same 404. `CourseId` comes only from the stored rule.
- **Database.** The business connection must reach the database that has the Audit migration. The
  Team 21 runtime role needs `CONNECT`, `USAGE` on schema `audit` and `SELECT`, `INSERT` on
  `audit.audit_events`, and nothing more. The owners of the shared environment still have to name
  that database and the roles.

## Status of each agreement

A row becomes **Accepted** only with a link. "Sent" means the request was delivered; it is not
acceptance.

| # | Topic | Counterpart | Decision | Status | Confirmation | Temporary rule |
|-|-|-|-|-|-|-|
| S11-01 | DI lifetimes | Team 3 | D2 | Done | Team 3: [PR #197](https://github.com/owlCoder/security-lab/pull/197), merged 2026-11-20; D2 accepted by member 1 ([comment on PR #383](https://github.com/owlCoder/security-lab/pull/383#issuecomment-7360374261)) | `CentralAccessAuditWriter` is registered once in the host before `AddAccessControl()`; see D2 in [DECISIONS.md](DECISIONS.md). |
| S11-02 | Explicit replacement of `NullAccessAuditWriter` | Team 3 | D2 | Done | [PR #197](https://github.com/owlCoder/security-lab/pull/197), as in S11-01 | The host registers `CentralAccessAuditWriter`; it writes Deny decisions as `access.denied` and skips Allow. |
| S11-03 | Public registration of actions and policies | Team 3 | D2 | Done | [PR #197](https://github.com/owlCoder/security-lab/pull/197), as in S11-01 | `audit.events.read` is registered through `AddAccessPolicy`, and the AUD-06 route `GET /api/courses/{courseId}/audit-events` is on `main` (S-14, S-15). |
| S11-04 | Audit failure inside an access decision | Team 3 | D2, D6 | Done for D2; D6 open | [PR #197](https://github.com/owlCoder/security-lab/pull/197), as in S11-01 | A failed write keeps the decision and raises `access.audit.lost` (event 6102), with its own 1 s timeout (D13). The volume of denials is not measured and has no limit (D6). |
| S11-05 | Mapping to `access.denied`, `PolicyDenied` reason | Team 3 | D2 | Done | [PR #197](https://github.com/owlCoder/security-lab/pull/197), as in S11-01 | `AccessDeniedAuditMapper` keeps `policy_denied` apart from `policy_error` (D14); a subject that is not a GUID gets no record, only an alarm (D15). |
| S11-06 | Transaction or outbox | Producers, members 2 and 3 | D3 | Done for the producers listed | Owners' merged pull requests: IDN-03 [PR #148](https://github.com/owlCoder/security-lab/pull/148), ACC-02 [PR #172](https://github.com/owlCoder/security-lab/pull/172), IDN-01 [PR #372](https://github.com/owlCoder/security-lab/pull/372), IDN-06 [PR #498](https://github.com/owlCoder/security-lab/pull/498); REV-05 added `ITransactionalAuditWriter` in [PR #85](https://github.com/owlCoder/security-lab/pull/85); ADM-08 uses an outbox with an operator relay | A new privileged producer needs its own transaction or outbox (D3). Production database grants for each producer are not verified. |
| S11-07 | Identity events | Teams 1, 2, IDN-05 owner | D1, D10, D12 | Done in code | Owners' merged pull requests: IDN-03 [PR #148](https://github.com/owlCoder/security-lab/pull/148), IDN-01 [PR #372](https://github.com/owlCoder/security-lab/pull/372), IDN-11 [PR #424](https://github.com/owlCoder/security-lab/pull/424), IDN-06 [PR #498](https://github.com/owlCoder/security-lab/pull/498); IDN-05 in S11-12 | Login, logout, MFA, status change, unlock, account creation and `session.rotated` write through the shared contract. The four MFA backup code types still have no producer, because the host does not call `AddMfaBackupCodeAudit`. |
| S11-08 | Membership and delegation reader | ACC-02, ACC-07 owner (Team 10) | D1 | Done outside Development | Team 10: ACC-02 [PR #172](https://github.com/owlCoder/security-lab/pull/172), ACC-07 [PR #441](https://github.com/owlCoder/security-lab/pull/441), merged | Outside Development, Access reads current membership and delegation from `StoreMembershipReader` (`Platform.Membership`). In Development, the local demo readers stay. `course.delegation.expired` is written by `DelegationExpiryRecorder`. |
| S11-09 | Correlation context | AUD-04 owner | | Done in the host; owner of AUD-04 not found | S-10 [PR #88](https://github.com/owlCoder/security-lab/pull/88) and [PR #427](https://github.com/owlCoder/security-lab/pull/427) (Team 12) | The host middleware generates one correlation ID per request and returns it in `X-Correlation-ID`; Audit records and Access decisions use it. No other team has confirmed this as the AUD-04 solution. |
| S11-10 | Owners, retention, course view | AUD/ADM owners, assistant | D4, D8 | Proposed | | Course view only; no delete or export. |
| S11-11 | Team 12 row in `PROJECT_COMPONENTS.md` | Repository maintainer | | Done | Added by [PR #53](https://github.com/owlCoder/security-lab/pull/53), merged | |
| S11-12 | `auth.mfa.throttled` and `account.unlocked.lockoutKind` (#278) | IDN-05 owners | | Done | Team 12: PR #301; IDN-05: [comment on #301](https://github.com/owlCoder/security-lab/pull/301#issuecomment-7260703828); HTTP callback [PR #349](https://github.com/owlCoder/security-lab/pull/349); MFA unlock [PR #547](https://github.com/owlCoder/security-lab/pull/547), merged 2026-12-05 | |
| S11-13 | Account login history reader, index and required fixtures (IDN-22) | Team 09 / Team 12 | #326 | Done | [Team 12 confirmation](https://github.com/owlCoder/security-lab/issues/326#issuecomment-7288564066); index and runner changes in [#374](https://github.com/owlCoder/security-lab/pull/374); Team 09: upper page bound in [#479](https://github.com/owlCoder/security-lab/pull/479), 503 for a database error in [#515](https://github.com/owlCoder/security-lab/pull/515) | The caller (endpoint from [#351](https://github.com/owlCoder/security-lab/pull/351)) takes the account from the validated session and masks the address. |
| S11-14 | Course and group events, service denials (ACC-01, ACC-06) | Team 21 | D3 | Accepted | Team 12: [catalog and `course.archive`](https://github.com/owlCoder/security-lab/issues/321#issuecomment-7322110899), [`course.create` and `material.read`](https://github.com/owlCoder/security-lab/issues/321#issuecomment-7297676641), [group denials and `material.read` reasons](https://github.com/owlCoder/security-lab/issues/321#issuecomment-7357193135); Team 21: [acceptance](https://github.com/owlCoder/security-lab/issues/321#issuecomment-7357475115) | The five event types reached `main` with Team 21's [PR #446](https://github.com/owlCoder/security-lab/pull/446) (merged 2026-12-03), which Team 12 did not review. The shared database and runtime roles are not confirmed yet. |

## Requests to send

Short texts that member 9 can send. Each answer is linked in the status table.

**Team 3 (Access):**
> Tim 12 (AUD-01/AUD-06) povezuje `IAccessAuditWriter` sa audit modulom (S-13). Predlog je u
> `docs/components/audit/INTEGRATION.md`, tačke S11-01 do S11-05. Molimo potvrdu ili izmenu za:
> (1) `IAccessDecision` i `IAccessAuditWriter` postaju scoped zajedno kada stigne pravi writer;
> (2) javni način registracije akcije i politike pre `Build()` umesto `InMemory*` klasa;
> (3) zaštitu oko `auditWriter.WriteAsync` u `DefaultDenyAccessDecision` tako da greška writera ne
> zameni već izračunatu odluku; (4) da je `SubjectRef.Id` GUID naloga; (5) poseban razlog za
> uobičajeno odbijanje politike, odvojen od `PolicyError`. Izmene u `Platform.Access` radimo samo
> uz vaš review.

**Teams 1 and 2 (Identity) and the IDN-05 owner:**

*Historical text from before PR #113, kept as written. Login is now `LoginService` and writes
`auth.login` (F8); see S11-07 for the current mapping.*

> Za AUD-01 predlažemo da prijava, odjava i promena statusa naloga koriste zajednički audit ugovor
> (`docs/components/audit/CONTRACTS.md`), sa mapiranjem ishoda u `INTEGRATION.md`, tačka S11-07.
> Konkretno: `account.status.changed` umesto `account.status.change`, kod razloga umesto slobodnog
> teksta administratora, zapis prijave u `LoginAccount`, bez upisanog emaila. Molimo potvrdu ili
> izmenu, i odluku šta prijava radi kada audit upis ne uspe.

**Owners of ACC-03/ACC-07 and AUD/ADM (through the assistant if unknown):**
> Ko je vlasnik ACC-03, ACC-07, AUD-02..05, AUD-07 i ADM-01/05/07? Audit modul tima 12 treba
> čitač aktuelnog članstva i delegacije za AUD-06 i dogovor o jednom audit skladištu, korelaciji i
> zadržavanju podataka (`INTEGRATION.md`, S11-08 do S11-10).

## Change history

| Date | Change |
|-|-|
| 2026-11-03 | Initial findings, proposals and status table (S-11) |
| 2026-11-29 | F10 after #265 (#281); F7 and F8 marked resolved; S11-07 outcome tables for `account.status.changed`, `account.unlocked` and `auth.login` aligned with the code |
| 2026-11-29 | Team 12 accepts the #278 contract (status row S11-12, PR #301): `auth.mfa.throttled` (one write attempt per refused MFA HTTP request) and `account.unlocked.lockoutKind`; the latest cleared `lockoutEnd` is used for `both` |
| 2026-11-29 | Review of #301: HTTP path of the administrator refusals, login refusal answers and verifier failure, best-effort MFA lock record; outdated S11-07 status text and the historical Identity request marked |
| 2026-12-04 | S11-14: agreement with Team 21 on course and group events and service denials (#321), confirmed by members 2 and 3 and accepted by Team 21; Team 21 added to the counterparts; S11-11 marked done (Team 12 row added by PR #53) |
| 2026-12-06 | Status table checked against `main` at `c9c47dba`: S11-01 to S11-05 done by Team 3 (PR #197, D2 accepted), S11-06 and S11-07 done for the listed producers, S11-08 done outside Development by Team 10 (PR #172, PR #441), S11-09 done in the host, S11-12 and S11-13 done (PR #349, #547, #479, #515); Team 21 catalog on `main` through PR #446; PR #547 instead of its branch name (member 4) |
