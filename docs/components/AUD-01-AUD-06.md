# Project component: AUD-01, AUD-06 — Audit

**Team:** 12

**Students:** Bogdan Pećanac (PR 149/2023), Aleksandar Petrović (PR 153/2023), Mladen Kovačević
(PR 85/2023), Konstantin Ristivojević (PR 106/2023), Bojan Kostić (PR 15/2022), Nikola Zeković
(PR 139/2022), Vanja Jovanov (PR 75/2023), Nikola Jevtić (PR 96/2023), Aleksa Mandarić
(PR 102/2023), Kristijan Oros (PR 159/2023)

**Specification requirements:** AUD-01 (core): audit record of login and changes of rights, with
actor, event, time and outcome. AUD-06 (extension): teacher view of only those security events the
teacher is authorized for. Respected: AUD-03 (no secrets in the log), AUD-04 (correlation ID),
ADM-07 (records stay verifiable), SEC-01, SEC-02, SEC-05, OPS-08, OPS-09.

This document describes `main` at commit `698f6440` (2026-12-01). Every item below is marked
**implemented**, **partial** (code exists but is not connected end to end) or **planned**. Open pull
requests are named as open and are not counted as implemented. Nothing here claims a finished
production deployment. **Since `698f6440`, AUD-06 is reachable over HTTP on `main`**
(`GET /api/courses/{courseId}/audit-events`, S-14 and S-15); see the
[KT2 data flow diagram](#data-flow-diagram) and [RELEASE-CHECK.md](audit/RELEASE-CHECK.md).

Detailed documents: [contract](audit/CONTRACTS.md), [decisions and KT1 scope](audit/DECISIONS.md),
[agreements with other teams](audit/INTEGRATION.md), [threat model](audit/THREAT_MODEL.md),
[security matrix](audit/SECURITY_MATRIX.md), [persistence](audit/PERSISTENCE.md),
[storage results](audit/STORAGE-RESULTS.md),
[runtime rights and transactions](audit/S16-RUNTIME-TRANSACTIONS.md),
[backup and restore](audit/T13-BACKUP-RESTORE.md), [correlation](audit/CORRELATION.md),
[course authorization](audit/S08-COURSE-AUTHORIZATION.md),
[integration tests](audit/S09-TESTING.md), [DI lifetimes](audit/DI-GUIDELINES.md).

## Responsibilities and boundaries

### Processes and user scenarios

- **Record an event (AUD-01).** A module that performs a security-relevant action describes it as an
  `AuditEventDraft`. The Audit module adds the server time, takes the actor and the correlation ID
  from a trusted context, checks the draft against the event catalog and appends an immutable record
  to PostgreSQL.
- **Record a change together with its event.** A producer that changes rights writes the event
  through `ITransactionalAuditWriter` in its own transaction and commits only after `IsRecorded`.
- **Teacher view (AUD-06).** A teacher of course K asks for the security events of K. Access is
  decided on the server for the action `audit.events.read` on `Course/K`; the query always filters by
  that course and returns only allowlisted fields. The route `GET /api/courses/{courseId}/audit-events`
  connects them (S-14, S-15) and returns a page only after `audit.events.viewed` is recorded.

### Contracts with other modules

| Contract | Direction | Status | Used by |
|-|-|-|-|
| `IAuditWriter` | producers → Audit | **implemented**: the host supplies the context with `ServerAuditContextProvider` (PR #113). The actor comes from the validated session and the correlation ID from the server middleware. Without a correlation ID the write is rejected with `InvalidContext` | **Development only:** LAB-03 denials (`AuditLabAccessAudit`, PR #375), see [LAB-03 and the audit actor](#lab-03-and-the-audit-actor). `MfaBackupCodeAuditService` also uses it, but the host does not register that service. There is no production caller yet |
| `ITrustedAuditWriter` | server adapters → Audit | **implemented** | `IdentityAuditProducer` (login, logout, throttled login, MFA refusals and enrollment start, session revocation), `CentralAccessAuditWriter` (Access denials), `AuditWriterLabVisibilityAudit`, `AdministrationAuditRelay` (operator tool, outside the API process). `AuditSessionSecurityAuditWriter` is registered, but nothing calls session rotation yet |
| `ITransactionalAuditWriter` | producers → Audit, inside the caller's PostgreSQL transaction | **implemented** (added with REV-05, PR #85) | `ChangeAccountStatus` (IDN-03), `UnlockAccount` (IDN-05), `IdentityAuditProducer` (MFA enabled and verified), `ReviewService` (REV-05), `EfMembershipStore` (ACC-02) |
| `AuditEventCatalog`, `AuditEventTypes` | Audit → producers | **implemented**: 25 event types at `698f6440` and 28 on `main` at `f5a3c4a4` (see [Changes on main after 698f6440](#changes-on-main-after-698f6440)), schema version 1; see [Events without an active producer](#events-without-an-active-producer) | all producers |
| `ICorrelationContext` + `UseCorrelationContext()` | host → Audit | **implemented**: runs right after `UseRouting()`, before the session and Access middleware | any module |
| Access policy for `audit.events.read` | Audit → Access | **implemented**: registered through `AddAccessPolicy` | Access decision |
| `IAccessAuditWriter` | Access → host → Audit | **implemented** by Team 3 (PR #197): the host registers `CentralAccessAuditWriter`, which writes Deny decisions as `access.denied`. A subject ID that is not a GUID gets no record, only an alarm (D15). It replaces the planned S-13 forwarder. `RevisionAuditForwarder` is still in the code, but the host does not register it | Access engine and middleware |
| `ICourseAuditQueryService` | Audit internal | **implemented**: S-07 stays internal; only the protected `ICourseAuditViewQueryService` (S-15, PR #450) is published, and the route calls it ([S-14](audit/S14-COURSE-AUDIT-ENDPOINT.md)) | course audit route |
| `IAccountLoginEventReader` | SessionSecurity → Audit | **implemented** after `698f6440`: reads the `auth.login` events of one account (IDN-22, PR #317) with a partial index (PR #374) and at most 100 events per read (#326, PR #479). The caller is the IDN-22 login history of the session account (PR #351). The reader does not turn database errors into a result; the caller answers 503 (PR #515) | IDN-22 login history endpoint of the session account (PR #351) |

Dependency rules: `Platform.Audit` references `Platform.Access` only for its policy hook. Access does
not reference Audit. Producers use `Platform.Audit.Contracts`. Outside `Contracts`, these members are
public:

- composition entry points: `AddAudit`, `AddAuditPersistence`, `AddMfaBackupCodeAudit`,
  `MigrateAuditDatabaseAsync`, `UseCorrelationContext`;
- `PostgresTransactionalAuditWriter`, which the Membership module also registers;
- `IAuditContextProvider`, the integration port for the host (decision A7);
- `MfaBackupCodeAuditService`.

Other Audit types outside `Contracts` are not part of the public API. Only `Platform.Audit.Tests` and
`Platform.Identity.Tests` can see internal types.

### Events without an active producer

The catalog accepts these 8 of its 25 event types, but nothing in the running system writes them:

| Event type | What exists | What is missing |
|-|-|-|
| `auth.mfa.throttled` | `IdentityAuditProducer.MfaThrottledAsync` | A call from the MFA HTTP limiter (#270) |
| `auth.mfa.backup_codes.generated`, `auth.mfa.backup_code.redeemed`, `auth.mfa.backup_code.rejected`, `auth.mfa.backup_codes.revoked` | `MfaBackupCodeAuditService` (PR #170) | The host does not call `AddMfaBackupCodeAudit` |
| `session.rotated` | `AuditSessionSecurityAuditWriter`, registered | Nothing calls `IRotateSessionUseCase` |
| `course.delegation.expired` | Catalog entry | A producer; a background job with a `Service` actor is proposed in S11-08 |
| `audit.events.viewed` | Catalog entry | S-15, on every successful view of the course audit route |

`course.delegation.granted` and `course.delegation.revoked` are written only when an operator runs
the administration relay (`relay-once`), so those records can be later than the change.

After `698f6440`, PR #349 connects `auth.mfa.throttled` to the MFA rate limiter and PR #424 writes
`session.rotated` at password login, so 6 types remain without a producer on `main` at `f5a3c4a4`.

### LAB-03 and the audit actor

LAB-03 writes its denials through `IAuditWriter`, but only in Development. Outside Development, its
module recognizes no caller (`AnonymousIdentityContext`), so a request is refused before the LAB-03
policy that writes the record. In Development, the laboratory module takes its caller from
`X-Test-User`, while Audit takes the actor from the Identity session. Audit never accepts an actor
from that header, so without a session the record has an `Anonymous` actor. These records show that
the integration works, but they are not evidence of who was denied.

### Changes on main after 698f6440

Checked on 2026-12-03 against `main` at `f5a3c4a4`. The diagrams, test results and other sections
of this document describe `698f6440` and do not cover these changes.

| Pull request | Change in Audit | State for Team 12 |
|-|-|-|
| #349 (IDN-05) | The MFA rate limiter writes `auth.mfa.throttled` | The contract was agreed in S11-12 |
| #354, #361, #427 (#336) | Results instead of exceptions in composition, writer and validator, and correlation | See the Result pattern table below |
| #372 (IDN-01) | New type `account.created`. The account and its record share one transaction (`ITransactionalAuditWriter`); a refusal is a separate `Failure` record without the e-mail | Resolves D9 in code. `CONTRACTS.md` says Team 12 confirmation is still pending |
| #402 (IDN-06) | `auth.session.revoked` also accepts a `Service` actor, with cause `mfa_policy` | `CONTRACTS.md` updated in the same pull request |
| #424 (IDN-11) | A password login that replaces a valid session revokes it and writes `session.rotated` with trigger `login`. If the record is not stored, the new session is revoked too and the login answers 503 `login_unavailable`. The pull request also registers a hook that rotates the session after a change of rights | The login path writes `session.rotated`; the hook for a change of rights has no caller yet |
| #440 (LAB-01) | New types `laboratory.created` and `laboratory.renamed`, written through `IAuditWriter` | Added to `CONTRACTS.md` by PR #467 (merged 2026-12-04) and confirmed by Team 12 in the [PR #467 review](https://github.com/owlCoder/security-lab/pull/467#pullrequestreview-6196518476). Outside Development the Laboratories module recognizes no caller, as for LAB-03 |

### Implementation status

| Part | Story | Status |
|-|-|-|
| Module skeleton, solution, CI that fails on zero executed tests | S-01 | implemented (PR #35) |
| Contract, event catalog, draft validation | S-02 | implemented (PR #42); other teams have extended the catalog |
| Immutable domain record `AuditEvent` | S-03 | implemented (PR #51); `Create` returns a result since PR #341 |
| Threat model, security matrix, DFD | S-04, S-18 | implemented (PR #76), updated to commit `6f489a68` (PR #247); the KT2 data flow diagram describes `e56aafce`, see [Data flow diagram](#data-flow-diagram) |
| PostgreSQL storage, migration, restricted runtime role | S-05 | implemented (PR #73); explicit storage results since PR #347 |
| Writer on the contract with trusted context | S-06 | implemented (PR #72) |
| Course query, filter normalization, page reader | S-07 | implemented (PR #98; results instead of exceptions since PR #492): stays internal, and the course route reaches it only through the protected S-15 query (PR #450) |
| Course read policy | S-08 | implemented (PR #57) |
| PostgreSQL integration tests in CI | S-09 | implemented (PR #82); nine required classes since PR #374 |
| Login history index | #326 | implemented (PR #374) |
| Request correlation context | S-10 | implemented (PR #88) |
| Agreements with other teams | S-11 | partial: S11-12 is accepted (PR #301), and in S11-13 the reader placement is agreed (#326), both with links; S11-01 to S11-10 have no linked confirmation |
| Identity producers through the Audit contract | S-12 | implemented (PR #113); extended by the IDN-05 and IDN-06 teams |
| Access denials in the audit record | S-13 | implemented by Team 3 (PR #197); our PR #151 was closed without merging, so denials are not stored twice |
| Course endpoint | S-14 | route on `main` (adapter in PR #441, session subject PR #433); PR #182 (merged on 2026-12-04) added the SEC-04 limit, session reuse and the route tests |
| Authorization in the query path, `audit.events.viewed` | S-15 | implemented: PR #450 merged |
| Append-only history, rollback evidence | S-16 | implemented (PR #203) |
| Backup and restore check | T13 | implemented for the Identity and Audit schemas in a test database (PR #269); this is not a full platform restore |
| Regression tests and CI evidence for T01–T13 | S-17 | implemented after `698f6440`: PR #221 (merged 2026-12-04), see `S17-TESTING.md` |
| Seed, demo script and README commands | S-19 | implemented after `698f6440` (PR #538): `scripts/audit/seed-dev-events.sql`, `demo-audit.ps1` and `demo-audit-live.ps1`, commands in `README.md` and `docs/DEVELOPMENT.md`; repeated on `main` at `a535bc43` ([RELEASE-CHECK.md](audit/RELEASE-CHECK.md)) |
| Component document and individual evidence | S-20 | implemented (PR #177, updated for KT2 in this PR) |
| Release check from a clean clone | S-21 | done for commit `01e6df69` ([RELEASE-CHECK.md](audit/RELEASE-CHECK.md), PR #497); member 1 repeats it on the final `main` |
| Results instead of exceptions (#323, #336) | — | implemented after `698f6440`, see below |

Result pattern (#336): the public contract, the catalog and the database schema do not change.

| Part | Status |
|-|-|
| Domain `AuditEvent.Create` | merged (PR #341) |
| PostgreSQL store and row mapping | merged (PR #347) |
| Composition (`AddAudit` and related methods) | merged after `698f6440` (PR #354, 2026-12-03) |
| Writer and draft validator | merged after `698f6440` (PR #361, 2026-12-03) |
| Correlation, including `UseCorrelationContext` | merged after `698f6440` (PR #427, 2026-12-03) |
| Course query | merged after `698f6440` (PR #492, 2026-12-04) |

## Component architecture

```mermaid
flowchart LR
  subgraph Producers["Producer modules (other teams)"]
    IDN["Identity: IdentityAuditProducer\nlogin, logout, MFA, session revocation"]
    RIGHTS["IDN-03 ChangeAccountStatus\nIDN-05 UnlockAccount\nIDN-06 MFA enabled / verified\nREV-05 ReviewService\nACC-02 EfMembershipStore"]
    ACC["Platform.Access decision"]
    LAB["LAB-03 AuditLabAccessAudit\nDevelopment only"]
    LABV["LabVisibility\nAuditWriterLabVisibilityAudit"]
    ROT["AuditSessionSecurityAuditWriter\nregistered, rotation not called"]
  end

  subgraph Host["Platform.Api host"]
    CORRMW["CorrelationMiddleware (S-10)"]
    CTX["ServerAuditContextProvider (S-12)\nactor from session,\ncorrelation from middleware"]
    CENTRAL["CentralAccessAuditWriter\n(Team 3, PR #197)\nDeny decisions only"]
    API["Course audit route (S-14/S-15)\nGET /api/courses/{id}/audit-events"]
  end

  subgraph Tool["Platform.Coursework.AdminTool (operator process)"]
    RELAY["AdministrationAuditRelay\nrelay-once"]
    TOOLWRITER["Own AddAudit registration\nsame writer, validator and store"]
  end

  subgraph Audit["Platform.Audit"]
    CONTRACTS["Contracts (S-02)\nIAuditWriter, ITrustedAuditWriter,\nITransactionalAuditWriter, AuditEventDraft,\nAuditEventCatalog, ICorrelationContext"]
    WRITER["AuditWriter (S-06)"]
    TXWRITER["PostgresTransactionalAuditWriter"]
    VALIDATOR["AuditDraftValidator (S-02)"]
    DOMAIN["AuditEvent (S-03)\nimmutable, returns AuditEventResult"]
    STORE["PostgresAuditEventStore (S-05)"]
    LOGINS["PostgresAccountLoginEventReader\n(IDN-22), no caller yet"]
    QUERY["CourseAuditQueryService\n+ Normalizer (S-07)\nnot registered"]
    READER["PostgresCourseAuditEventReader (S-07)"]
    POLICY["CourseAuditReadPolicy (S-08)"]
  end

  DB[("PostgreSQL\naudit.audit_events\ntrigger rejects UPDATE and DELETE")]
  OUTBOX[("PostgreSQL\ncoursework_admin.outbox")]

  IDN -->|"ITrustedAuditWriter"| CONTRACTS
  RIGHTS -->|"ITransactionalAuditWriter\nsame DB transaction"| TXWRITER
  ACC -->|"IAccessAuditWriter"| CENTRAL
  CENTRAL -->|"ITrustedAuditWriter"| CONTRACTS
  LAB -.->|"IAuditWriter"| CONTRACTS
  LABV -->|"ITrustedAuditWriter"| CONTRACTS
  ROT -.->|"ITrustedAuditWriter"| CONTRACTS
  OUTBOX -->|"pending events"| RELAY
  RELAY -->|"ITrustedAuditWriter"| TOOLWRITER
  TOOLWRITER -->|"parameterized INSERT"| DB
  CORRMW -->|"ICorrelationContext"| CTX
  CTX -->|"IAuditContextProvider"| WRITER
  CONTRACTS --> WRITER
  TXWRITER --> WRITER
  WRITER --> VALIDATOR
  WRITER --> DOMAIN
  WRITER --> STORE
  STORE -->|"parameterized INSERT,\nidempotent EventId"| DB
  ACC -->|"audit.events.read"| POLICY
  LOGINS -.->|"SELECT auth.login of one account"| DB
  API -.->|"planned"| QUERY
  QUERY --> READER
  READER -.->|"WHERE course_id = @course"| DB
```

Dashed lines are paths that production does not use yet; the LAB-03 path works only in Development.

## Data flow diagram

![AUD-01 and AUD-06 data flow and trust boundaries](audit/diagrams/audit-kt2-dfd.svg)

This KT2 diagram ([SVG](audit/diagrams/audit-kt2-dfd.svg)) describes `main` at `e56aafce`
(2026-12-05), later than the rest of this document. It has three parts: the write path (AUD-01), the
read paths over audit records (AUD-06 and the IDN-22 login history) and the operator tools. Rounded
boxes are processes and external entities, cylinders are data stores and dashed frames are trust
boundaries, numbered as in the [threat model](audit/THREAT_MODEL.md). Orange marks who receives
audit data.

Trust boundaries:

- **TB1 → TB2:** nothing from the client is trusted. For an authenticated request, the actor comes
  from server-side identity; login events use the account confirmed by the server or an anonymous
  actor. The time comes from `TimeProvider`. The middleware always generates the correlation ID and
  ignores an incoming `X-Correlation-ID` header (see [CORRELATION.md](audit/CORRELATION.md)).
- **TB2 (between modules):** a logical boundary. Producers can only describe an event through the
  contract; the catalog decides what is allowed. Each `ITrustedAuditWriter` caller supplies its own
  context, so each one needs review. This boundary does not protect against fully compromised code in
  the same process.
- **TB2 → TB3:** rights depend on the write path:
  - `IAuditWriter` and `ITrustedAuditWriter` use `ConnectionStrings:Audit`. In `.env.example` this is
    the restricted role `securitylab_audit_runtime`, which can only `SELECT` and `INSERT` audit rows.
    The operator must provision the role and the connection. If the connection is missing or
    invalid, a write returns `Unavailable`.
  - `ITransactionalAuditWriter` joins the caller's transaction, so it writes **with the caller's
    connection and rights**, not with the restricted role.
  - On every path, the `ProtectAuditHistory` trigger rejects `UPDATE` and `DELETE`, even for the table
    owner. `TRUNCATE` and DDL are limited only by privileges. A table owner or superuser can disable
    the trigger, so the API must not use those credentials. Production grants for each transactional
    producer are not verified yet
    ([S16-RUNTIME-TRANSACTIONS.md](audit/S16-RUNTIME-TRANSACTIONS.md)).
- **TB4 → TB3:** the operator runs migrations, the role bootstrap and the administration relay outside
  the API process. The relay uses the owner connection of the administration schema, but its Audit
  connection must be the restricted role. In Development only, API startup also applies Audit
  migrations with the Identity connection and, when the Membership seed runs, with the Membership
  connection.

The detailed S-04 and S-18 diagram ([source](audit/diagrams/audit-dfd.mmd),
[rendered](audit/diagrams/audit-dfd.svg)), the threat model and the security matrix describe commit
`6f489a68` (2026-11-30); member 1 updates them (see [Next steps](#next-steps)). The KT2 diagram above
already shows these later changes:

- AUD-06 is reachable over HTTP: `GET /api/courses/{courseId}/audit-events` (route adapter PR #441,
  S-15 PR #450, SEC-04 limit and route tests PR #182). The route calls the protected S-15 query. It
  runs the S-07 query only after Access allows `audit.events.read` on that course, and returns the
  page only after `audit.events.viewed` is recorded.
- The login history reader has a caller: the IDN-22 login history of the session account (PR #351).
  A database error gives 503 (PR #515).
- `session.rotated` is written when a password login replaces a valid session (PR #424) and when MFA
  is enabled, in the same transaction as the enablement (PR #498).
- `IAuditWriter` also has production callers: ACC-06 denials (Team 21) and the Assignments module.
  LAB-03 (PR #375) still writes only in Development.
- `AuditEvent.Create` (PR #341) and the PostgreSQL store and row mapping (PR #347) return results for
  expected errors. The store passes cancellation on to the caller.
- The backup and restore test exists (PR #269).
- The login history reader has a partial index, and four more PostgreSQL classes are required in CI
  (PR #374). The threat model already has a separate section for this (#326).

## Security requirements

- **Server-side access checks:** `audit.events.read` is decided by Access with
  `CourseAuditReadPolicy`: allowed only for an active account with an active teacher membership in
  that course, or an assistant to whom exactly `audit.events.read` is delegated. Everyone else,
  including students and administrators without a course membership, is denied by default. Rights are
  read again on every request. The query service has no global mode: the caller must supply a course,
  and it is always in the SQL. The endpoint must take that course from the route and authorize it
  before the query. That endpoint is not on `main`, so there is no end-to-end AUD-06 test yet.
- **Access denials:** `CentralAccessAuditWriter` records Deny decisions. The write has its own timeout
  (1 s by default) that is not linked to the request. A failed write never changes the denial and
  raises the alarm `access.audit.lost` (event ID 6102). There is no volume limit yet (D6).
- **Failed audit write:** the result depends on the producer:
  - **Fail closed:** if the record of a successful login is not stored, the new session is revoked and
    its cookie is not sent. Password login answers 503; OIDC login redirects to `FailureRedirect`.
    Session rotation is also fail closed, but is not called yet.
  - **Same transaction:** account status change, unlock, MFA enabled and verified, revision review
    and course enrollment are not committed without their record. Refused status changes and unlocks
    are best effort.
  - **Best effort:** a failed write does not change the result for Access denials, failed and
    throttled login, logout, MFA refusals and enrollment start, user-requested session revocation,
    laboratory visibility and LAB-03 denials (Development only). These events are not guaranteed to
    be stored. The LAB-03 write has no timeout of its own, so a slow database can delay that denial.
  - **Retry:** the administration relay acknowledges an event only after `Recorded` and retries it in
    the next manual run.
- **Input validation and sensitive data:** every draft is checked against `AuditEventCatalog`:
  event type, outcome, actor kind, course and resource rules, per-type detail allowlist, closed value
  lists where the catalog defines them, at most 20 keys and 2048 bytes, no control characters,
  secret-like key names rejected. Rejected values are never copied into a result, log or exception.
  Reading a stored row checks its structure and domain rules, but not the current catalog, so valid
  older records stay readable ([STORAGE-RESULTS.md](audit/STORAGE-RESULTS.md)). Query filters are
  normalized with limits (D5 in [DECISIONS.md](audit/DECISIONS.md)); the teacher DTO does not include
  `details`.
- **Negative scenarios covered by tests:** mismatched actor, malformed correlation ID (including a
  trailing newline), unknown type, disallowed outcome, missing or forbidden course, `password`/`token`
  keys, oversized details, reuse of an `EventId` with different content, a damaged stored row, an
  unreachable database or invalid connection string, runtime role trying `UPDATE`/`DELETE`, table
  owner trying `UPDATE`/`DELETE`, rollback when the audit write fails, 100 identical denials, denial
  while the audit store is down, damaged backup archive, teacher of another course, student, revoked
  membership, and invalid or out-of-range query filters. The main list of controls and tests is in
  [SECURITY_MATRIX.md](audit/SECURITY_MATRIX.md); storage tests added later are in
  [STORAGE-RESULTS.md](audit/STORAGE-RESULTS.md).

## Evidence of work

### KT2 checklist

Items come from [CHECKPOINT_2.md](../CHECKPOINT_2.md).

| Item | State | Evidence or what is missing |
|-|-|-|
| Component implemented within the agreed scope | partial | The AUD-01 write path is connected for the producers listed above. AUD-06: the course route is on `main` (S-14, S-15); ACC-03 has no owner, so real teachers come only from Development seeds. For KT2, AUD-06 is a server-side API; the frontend view from the plan is the next step ([decision A10](audit/DECISIONS.md#decisions-already-taken-in-code)) |
| Functional flow and integrations demonstrated | done after `698f6440` | Producers are connected and tested. `scripts/audit/demo-audit-live.ps1` (S-19, PR #538) runs the AUD-06 flow against a temporary database: 401 without a session, 403 for the student and for another course, 401 while MFA is pending, 200 for the teacher with the filters, and one audit record per request with its correlation ID. Run on `main` at `a535bc43`: 29 of 29 checks passed ([RELEASE-CHECK.md](audit/RELEASE-CHECK.md)) |
| Positive and negative tests | partial | Tests and CI results are listed below; after `698f6440`, PR #182 added the AUD-06 route tests and PR #221 the S-17 regression evidence; their results are not in the table below. On `main` at `a535bc43`, with PostgreSQL, `Platform.Audit.Tests` passed 841 tests with 0 failures; the two backup and restore tests it skipped passed in a separate run ([RELEASE-CHECK.md](audit/RELEASE-CHECK.md)) |
| Architecture diagrams, DFD and run instructions | partial | The [KT2 data flow diagram](#data-flow-diagram) describes `e56aafce`. The component architecture diagram describes `698f6440`, and the detailed S-18 DFD `6f489a68`. Seed, demo script and README commands (S-19) are on `main` (PR #538) |
| Explanation of code, design, tests and individual contribution | prepared | The table below; each member explains their own part |
| No passwords, tokens, private keys or real student answers in logs or Git history | done for `01e6df69` | The contract, tests and test data rules cover Audit. The release check (S-21, [RELEASE-CHECK.md](audit/RELEASE-CHECK.md)) found no private keys, tokens, committed `.env` files or e-mail addresses of public providers in the file contents of the Git history, and neither the development password nor password hashes in the start-up logs. It is a pattern search, not a dedicated secret scanner, and it did not scan commit author metadata |

### Individual contribution

Facts from Git history and GitHub pull requests, checked on 2026-12-01. Pull requests without a
status are merged and on `main` at `698f6440`; open and closed ones are marked. The main files and
tests describe only merged work. Rows 1, 4, 5, 6, 8 and 9 were updated on 2026-12-04, row 10 on 2026-12-05 and row 4 on 2026-12-06. How each
member used AI tools (rule 10.1) is in [AI-USAGE.md](audit/AI-USAGE.md).

| # | Student | GitHub | Story | Pull request | Main files | Tests | What it demonstrates |
|-|-|-|-|-|-|-|-|
| 1 | Bogdan Pećanac | `Bogdan00004` | S-01, S-18, S-21, #336 | #35, #247; #354 and #497 merged after `698f6440` | `Platform.Audit` skeleton, `SecurityLab.slnx`, CI test discovery, `DI-GUIDELINES.md`; S-18 update of `THREAT_MODEL.md`, `SECURITY_MATRIX.md`, `diagrams/audit-dfd.mmd` and `audit-dfd.svg`; S-21 `RELEASE-CHECK.md` | `CompositionScopeTests`, `HostStartupScopeTests` | Strict DI validation; CI fails when zero tests run; security documents match the inspected code; a clean clone builds, passes the tests and starts as the README describes |
| 2 | Aleksandar Petrović | `AcoProgramer` | S-05, S-16, T13, #326, #336 | #73, #203, #269, #347, #374 | `PostgresAuditEventStore`, `AuditEventRow`, migrations `InitialAudit`, `ProtectAuditHistory` and `IndexAccountLoginEvents`, `IAuditEventStore`, `AuditEventReadResult`, `PERSISTENCE.md`, `S16-RUNTIME-TRANSACTIONS.md`, `T13-BACKUP-RESTORE.md`, `STORAGE-RESULTS.md` | `AuditPersistenceMappingTests`, `AuditRuntimePermissionsTests`, `PostgresAuditEventStoreTests`, `AuditBackupRestoreTests`, `AuditStoreFailureTests`, `AuditLoginIndexTests`; extended `AccountStatusChangeIntegrationTests` | Append-only storage protected by rights and a trigger; business change and record roll back together; a restore that is checked; storage errors returned as results; an index that keeps history and is used by the real query in the test |
| 3 | Mladen Kovačević | `mladenkovacevic901` | S-06, S-12, #336 | #72, #113; #361 merged after `698f6440` | `Application/AuditWriter.cs`, `ServerAuditContextProvider`, first version of `IdentityAuditProducer` (login, logout) | `AuditWriterTests`, `IdentityAuditProducerTests`, `ServerAuditContextProviderTests` | Trusted context, validation before storage, `Unavailable` without leaking errors; login is refused when its record is not stored |
| 4 | Konstantin Ristivojević | `cvetko1e` (commits as `kiksaros`) | S-07, S-11, #336 | #53, #98, #206, #211, #301; #492, #493 and #568 merged after `698f6440` | `Contracts/CourseAuditQuery.cs`, `CourseAuditQueryNormalizer`, `CourseAuditQueryService`, `PostgresCourseAuditEventReader` (without exceptions since #492); first version of `INTEGRATION.md` (#53), its update and S11-12 (#301), S11-14 with Team 21 (#493); the KT2 data flow diagram `diagrams/audit-kt2-dfd.svg` (#568); in `DECISIONS.md`: D5, updates of D2, D6, D13 and D15 (#206) | `CourseAuditQueryNormalizerTests`, `CourseAuditQueryServiceTests`, `PostgresCourseAuditQueryTests`, `AccessDenialAuditPostgresTests`, `AccessDenialAuditFailureTests` | One course per query, bounded filters, stable sorting; a missing query or a reader without an answer gives `Invalid` or `Unavailable` instead of an exception, and no SQL is sent without a course; every denial in a burst is stored and stays a 403 when the audit store is down. Wrote the S-11 proposals and the Team 12 answer for S11-13 ([#326](https://github.com/owlCoder/security-lab/issues/326#issuecomment-7288564066)); its row in `INTEGRATION.md` was added in #374 |
| 5 | Bojan Kostić | `Bojan763` | S-08, S-15 | #57; #450 (commit `61c6b9a6`) reached `main` through #441 after `698f6440` | `Application/Authorization/CourseAuditReadPolicy.cs`, registration in `AddAudit`, `S08-COURSE-AUTHORIZATION.md`; S-15 `CourseAuditViewQueryService`, `HttpCourseAuditViewContextProvider`, `S15-COURSE-AUDIT-VIEW-QUERY.md` | `CourseAuditReadPolicyTests`, `CourseAuditAccessDecisionTests`, `CourseAuditHostRegistrationTests`, `CourseAuditViewQueryServiceTests`, `CourseAuditViewAccessIntegrationTests` | Default deny, membership and delegation rules; a page is returned only after authorization and a stored `audit.events.viewed` record |
| 6 | Nikola Zeković | `nikolazekovic` | S-09, S-17 | #82; #221 merged after `698f6440` | `AuditHostFactory`, PostgreSQL CI job, `S09-TESTING.md`; S-17 `S17-TESTING.md`, `scripts/audit/s17-matrix.json`, `write-s17-evidence.ps1` | `AuditHostPostgresTests`, `AuditProductionIsolationTests`, `AuditRegressionPostgresTests` | Tests against real PostgreSQL; no test stubs in Production; T01–T13 mapped to required test methods with CI evidence |
| 7 | Vanja Jovanov | `VanjaSigma` | S-04 | #76 | First versions of `THREAT_MODEL.md`, `SECURITY_MATRIX.md`, `diagrams/audit-dfd.mmd` | — (documentation) | Threat → control → test → owner |
| 8 | Nikola Jevtić | `jevt1c` | S-02, S-03, S-20, #336 | #42, #51, #177, #341; #383 and #504 merged after `698f6440` | `Contracts/*` from S-02 (writer interfaces, draft, catalog, schemas), `AuditDraftValidator`, `AuditDetailFormats`, `Domain/AuditEvent.cs`, `Domain/AuditEventResult.cs`, `CONTRACTS.md`, `DECISIONS.md`, this document | `AuditDraftValidatorTests`, `AuditEventCatalogTests`, `AuditEventTests` | T03: unknown type, disallowed outcome or detail schema rejected; immutable record; a refused record is a code, not an exception |
| 9 | Aleksa Mandarić | `VelikiVojvoda` | S-11, S-13, S-14 | #191; #433 and #182 merged after `698f6440`; #151 closed without merging | `AuditTestAccess` and Audit tests aligned with the ACC-05 rules, first version of the D2 section in `DECISIONS.md` | Updated `AuditProductionIsolationTests`, `CourseAuditAccessDecisionTests`, `CompositionScopeTests`, `CorrelationContextTests` | Audit tests follow the strict Access rules. The plan assigns S-11 to member 9, whose merged S-11 work is #191; member 4 wrote the proposals. S-13 is covered by PR #197 (Team 3). S-14 moved from member 4 to member 9 with the agreement of member 4 ([review of PR #182](https://github.com/owlCoder/security-lab/pull/182#pullrequestreview-6193907399)). The route adapter came with #441; #182 added the SEC-04 limit, session reuse and the route tests |
| 10 | Kristijan Oros | `Kikiriki007` | S-10, S-19, #336 | #88; #427 and #538 merged after `698f6440` | `Correlation/*`, `ICorrelationContext`, `UseCorrelationContext`, `CORRELATION.md`; S-19 `seed-dev-events.sql`, `demo-audit.ps1`, `demo-audit-live.ps1`, the audit demo section of `DEVELOPMENT.md` | `CorrelationContextTests` | Server-generated correlation ID, assigned once per request; a repeatable AUD-06 demo with seed events and a live check of the course route |

Main contributions from other teams to the module or its integration:

| Pull request | Contribution |
|-|-|
| #85 (REV-05) | `ITransactionalAuditWriter`, `PostgresTransactionalAuditWriter`, `AddAuditPersistence`, `revision.*` event types |
| #148 (IDN-03) | Account status change, session revocation and audit record in one transaction |
| #170 | MFA backup code event types and `MfaBackupCodeAuditService` |
| #172 (ACC-02) | Course enrollment and its audit record in one transaction |
| #197 (ACC-05, Team 3) | `CentralAccessAuditWriter` and `AccessDeniedAuditMapper` |
| #219, #278 (IDN-05) | `account.unlocked`, `lockoutKind`, `auth.mfa.throttled` |
| #243, #276 (IDN-06) | MFA and session revocation event types, reason codes for outcomes |
| #255, #317 (IDN-11, IDN-22) | `session.rotated`, `sourceAddress`, `IAccountLoginEventReader` |
| #226 (AUT-04) | `lab.visibility.accessed` and its producer |
| #375 (LAB-03) | Laboratory denials through `IAuditWriter`, Development only |

### Run instructions

From the repository root, with .NET SDK 10:

```bash
dotnet test backend/SecurityLab.slnx --configuration Release
```

Without a database, the PostgreSQL tests of the Audit module are skipped. Other teams' integration
tests start PostgreSQL through Testcontainers and need Docker.

With Docker running and PowerShell 7.4 or newer, this command runs the same Audit PostgreSQL check as
CI:

```powershell
pwsh ./scripts/audit/test-postgres.ps1
```

The script starts a disposable PostgreSQL container, applies the Audit migrations, creates the
restricted role and runs the solution tests. It fails if a test fails, or if any of these test
classes did not run and pass without skipped tests: `PostgresAuditEventStoreTests`,
`AuditRuntimePermissionsTests`, `AuditHostPostgresTests`, `PostgresCourseAuditQueryTests`,
`AuditBackupRestoreTests`, `PostgresAccountLoginEventReaderTests`, `AccessDenialAuditPostgresTests`,
`LabVisibilityAuditPostgresTests` and `AuditLoginIndexTests`. The last four are required since PR
#374. The script does not check other test classes for skipped tests; some other modules have their
own database scripts.

To run the API locally, first follow "Local Audit database required by Identity login" in
[docs/DEVELOPMENT.md](../DEVELOPMENT.md). Without the Audit schema, the restricted role and
`ConnectionStrings:Audit`, password login returns 503. Details:
[PERSISTENCE.md](audit/PERSISTENCE.md).

### Tests and results

Local run of `scripts/audit/test-postgres.ps1` on 2026-12-01, on an exported copy of commit
`698f6440`: Windows, .NET SDK 10.0.200, PowerShell 7.7.0, Docker Desktop 4.101.0 with Linux
containers, PostgreSQL 17. The script finished with exit code 0:

| Scope | Passed | Failed | Skipped |
|-|-|-|-|
| `Platform.Audit.Tests` | 516 | 0 | 0 |
| `Platform.Identity.Tests` | 896 | 0 | 0 |
| Whole solution | 3492 | 0 | 131 |

- All 71 cases in the nine required PostgreSQL classes passed: `PostgresAccountLoginEventReaderTests`
  (25), `PostgresAuditEventStoreTests` (15), `AuditRuntimePermissionsTests` (11),
  `PostgresCourseAuditQueryTests` (11), `AuditHostPostgresTests` (2), `AuditBackupRestoreTests` (2),
  `AccessDenialAuditPostgresTests` (2), `LabVisibilityAuditPostgresTests` (2) and
  `AuditLoginIndexTests` (1).
- The `Platform.Identity.Tests` run includes the tests in which Identity changes and their Audit
  records share a transaction.
- The 131 skipped tests belong to other modules and need their own database configuration or script:
  `Platform.Coursework.Tests` (89), `Platform.Tests`, LabVisibility (16),
  `Platform.LaboratoryPersistence.Tests` (9), `Platform.Competencies.Tests` (8),
  `Platform.Prerequisites.Tests` (5), `Laboratories.Tests` (3) and `Team21.Acc.Tests` (1). This run
  does not verify them.
- These results do not cover AUD-06 over HTTP, because its endpoint does not exist.

CI on the same commit: `backend`
([run](https://github.com/owlCoder/security-lab/actions/runs/46719293952)), `frontend` and
`REV-05 domain and persistence` passed. The `backend` job uses the same script. The CI log and its
test counts were not reviewed for this document.

### Next steps

Owner numbers refer to the table above. S-18 moved from member 7 to member 1 and is finished
(PR #247). S-21 was to move from member 1 to member 7, but stayed with member 1, who did it (PR #497).
S-14 (PR #182), S-15 (PR #450), S-17 (PR #221) and the course query part of #336 (PR #492) are merged.

| Item | Owner | Depends on |
|-|-|-|
| Repeat the release check on the final `main` and add the result to `RELEASE-CHECK.md` (S-21) | 1 | all above |
| Confirm D6 and agree a volume limit for denials (D2 is accepted) | 9 with Team 3 | measured volume |
| Confirm or correct the `account.created` contract from PR #372 (PR #440 is confirmed in PR #467) | 8 (catalog owner, S-02), with the IDN-01 owner | — |
| Accept the remaining S-11 proposals with links | 9 in the plan; 4 wrote them and offers to take this over (member 9 has not confirmed yet) | answers from the other owners |
| Decisions D4 and D8 | 9, with owners | assistant for D4 |
| Update the threat model, security matrix and detailed DFD for PR #269, #341, #347 and #375, and for the inactive session rotation | 1 | — |
| Connect the event types without an active producer | their owners; 9 coordinates | #270, IDN-06, IDN-11, ACC-07 |
| Verify production database grants for each transactional producer | 2, with producer owners | D3 |

## Change history

| Date | Change |
|-|-|
| 2026-11-09 | Initial component document and individual evidence (S-20) |
| 2026-11-09 | Review: REV-05 Access audit path, 13 event types, database rights per write path, public API of the module, S-16 |
| 2026-12-01 | KT2 update to `698f6440`: 25 event types and those without an active producer, current producers, host context provider, central Access audit (PR #197), database rights and append-only trigger, diagrams, Result pattern state (#336), KT2 checklist, individual contributions, test results and next steps. S-18 moved to member 1 and S-21 to member 7 |
| 2026-12-01 | Review of PR #383 (member 4): separate password and OIDC responses when the login record is not stored, D6, D13 and D15 added to member 4, S-11 work of members 4 and 9 described separately |
| 2026-12-03 | Result pattern (#336): PR #354, #361 and #427 merged after `698f6440`; only the course query part remains. D2 accepted (member 1, comment on PR #383). New section with Audit changes on `main` after `698f6440` (#349, #372, #402, #424, #440) |
| 2026-12-04 | S-21 stayed with member 1 and is done ([RELEASE-CHECK.md](audit/RELEASE-CHECK.md), PR #497); S-15 (PR #450) added to member 5; PR #182, PR #221 and PR #492 merged, so their next steps are removed; PR #467 added the `laboratory.*` types to `CONTRACTS.md` with Team 12 confirmation; S-14 moved from member 4 to member 9 (review of PR #182); #492 and #493 added to member 4 |
| 2026-12-05 | KT2 data flow diagram for `main` at `e56aafce` (`audit-kt2-dfd.svg`, member 4) replaces the inline diagram: rounded processes, data stores and dashed trust boundaries, with the AUD-06 route, the IDN-22 login history and `session.rotated`. S-07 is implemented behind S-15. PR #424 writes `session.rotated` at password login, so 6 types remained without a producer on `f5a3c4a4`, not 7 |
| 2026-12-05 | Link to [AI-USAGE.md](audit/AI-USAGE.md), the use of AI tools per member (rule 10.1) |
| 2026-12-05 | S-19 merged (PR #538): status, KT2 checklist and row 10 updated, next step removed. Login history reader: 100-event limit (PR #479), caller (PR #351) and 503 on a database error (PR #515), so the Team 09 next step is removed |
| 2026-12-06 | #568 added to row 4. The header and the AUD-06 process no longer say that AUD-06 is unreachable over HTTP. The demo, the test results and the `.env` finding on `main` at `a535bc43` are in RELEASE-CHECK.md and linked from the KT2 checklist; decision A10 (AUD-06 as a server-side API for KT2) is linked from the checklist (member 4) |
