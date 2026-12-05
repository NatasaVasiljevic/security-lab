# KT2 — ACC-04 (J) and ADM-08 (N)

Team 8 owns concrete-resource authorization and scoped multi-course administration.
This document describes the current delivered source, including increments 3 and 4.
It does **not** certify complete KT2 or neighboring-team acceptance.

## Current status — 2026-12-05

PR [#199](https://github.com/owlCoder/security-lab/pull/199) added ADM-08 persistence and transactional audit. PR [#205](https://github.com/owlCoder/security-lab/pull/205) added the KT2 integrations and live ADM-08 HTTPS demonstration. PR [#253](https://github.com/owlCoder/security-lab/pull/253) added the live ACC-04 HTTPS demonstration. All three PRs are merged into `main`.

PR [#448](https://github.com/owlCoder/security-lab/pull/448) added the Team 8 Result Pattern follow-up. PR [#306](https://github.com/owlCoder/security-lab/pull/306) integrated ACC-08. The separate withdrawal follow-up in [#561](https://github.com/owlCoder/security-lab/pull/561) requires the owner of an attempt under teacher review to remain an active student in that course.

The ACC-04 demo uses the real HTTPS API, Identity login, session cookies and access policies. ATT and course membership are simulated in the demo. The ADM-08 demo uses PostgreSQL and verifies persistence across an API restart and the denial of access after revocation with the same session.

| KT2 criterion | Current implementation or evidence | Still open |
|---|---|---|
| 1. Assigned functionality | ACC-04 ownership checks, PostgreSQL course membership and versioned draft updates; ADM-08 scoped delegation, settings and revocation | Integration with the real ATT provider |
| 2. Module integration | Identity sessions, shared Access policies, ACC-01 catalog and supported central Audit delivery | Provider contract confirmation and remaining Audit event mappings |
| 3. Tests and security | Live HTTPS demonstrations plus separate PostgreSQL membership tests for student access and teacher review after withdrawal | Verification against the real ATT provider |
| 4. Startup and documentation | Demo scripts, operator commands, architecture diagrams and data flows | Startup configuration for the real ATT provider |
| 5. Individual contribution | Published work and the withdrawal follow-up are linked under Evidence of work | Record actual Tapiz links and explain contributions during the defense |

The specification source is `docs/spec/PROJECT_SPECIFICATION_OIB.pdf`, sections 2,
2.1, 3.1, 4.2 and 4.12; SHA-256
`9008850d81a0866073ac60fa784a8685f987f141cb052ec00b94acc83647fbc9`.

## Reproduce the real ADM-08 live flow

Prerequisites: .NET 10, PowerShell and Docker Desktop running. From a clean checkout
containing this delivery, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\demo-coursework-live.ps1
```

This builds the demo/API and operator tool, starts its own PostgreSQL 17 container,
creates a uniquely named database, applies real provider migrations and seeds
fictional Identity accounts and two ACC-01 courses. It invokes the actual ADM
operator executable to migrate and provision each course root. Those accounts are
isolated demonstration fixtures, not real users or a normal production seeding route.

The launcher then starts the actual `Platform.Api.dll` as a separate Kestrel process
in **Production** with a temporary HTTPS certificate and a random loopback port.
No TestServer, synthetic KT1 cookie, fake subject header, ATT service or membership
provider is substituted in this ADM flow. Existing KT1 routes are disabled. The
certificate is pinned in this demo client only; it is never imported/trusted in the
user certificate store, and another certificate pin is explicitly rejected.

The flow demonstrates normal password login, root/course isolation, limited and
view-only delegation, settings update, stale-version/input/Origin/header rejection,
separation from teaching/global account administration, a genuine server restart,
revocation using the exact previously issued delegate cookie, current blocked-account
and archived-course checks, real central Audit delivery/retry, and real logout.
The administrative label survives restart; it does not rename the shared catalog.

Result: `TestResults/coursework-live-<run>/live-administration.json`. Its check list
contains HTTP status checks, TLS and state assertions, with explicit kinds. This is
not a NUnit test count. It records no passwords, raw cookies, private certificate or
connection strings. The launcher requires successful same-cookie/restart checks,
fresh evidence and cleanup. The API child, uniquely created database and temporary
certificate directory are removed; partial initialization failure is also cleaned up.
No Tapiz database or existing project database is modified by the default launcher.

An existing-server run is optional and must use an explicitly dedicated test server:
set `COURSEWORK_TEST_POSTGRES` and add `-UseExistingServer`. Test bootstrap needs
CREATE DATABASE permissions. It creates/deletes only its GUID-named database.
`-NoBuild` is intended for CI after the full solution build. The normal default builds
what it needs. Backend CI runs the ADM-08 and ACC-04 live demos and uploads their reports from `TestResults/`.

## Reproduce ACC-04 with the local ATT stub

Run from the repository root with .NET 10, PowerShell and Docker Desktop running:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\demo-coursework-live.ps1 -AttemptDemo
```

The launcher starts the real API on loopback HTTPS, seeds isolated PostgreSQL Identity
accounts and starts a second HTTPS listener for the local `acc04-att-v1` stub.
Two students have test membership in the same course. Identity login, session cookies,
CSRF, the Access policies and the HTTP adapter are the normal API implementation.
Membership and the ATT store are demonstration fixtures. The stub uses only synthetic
answers in memory and supports metadata, snapshot-bound reads and versioned draft writes;
its write receipts are in memory and do not stand in for durable ATT audit.

The run checks login, reading and saving an own draft, reload with the new version,
denial of reads and writes on a different student's attempt, rejection of stale writes
and immutability of submitted attempts. The listener addresses, certificate pins and
service credential are scoped to one run. The disposable database, children and
temporary certificate files are removed on exit. The stub reloads its per-run
certificate as PKCS#12 so Windows Schannel can use the server private key. The
demo client still pins the certificate, and no trusted root is installed.

Results: `TestResults/coursework-live-<run>/live-attempts.json`. The launcher verifies
that the report is from the requested run and that all checks and cleanup succeeded.
`-UseExistingServer` is available only for a dedicated test PostgreSQL server; set
`COURSEWORK_TEST_POSTGRES` as for the ADM-08 demo. The default invocation without
`-AttemptDemo` runs ADM-08 separately.

## Repeat the NUnit regression/integration checks

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-coursework-postgres.ps1
dotnet test backend/Platform.Kt1.Tests --configuration Release
dotnet test backend/Platform.Access.Tests --configuration Release
```

The first command uses its own disposable PostgreSQL container and requires discovery
and successful execution of the service, HTTP and adapter fixtures. Skipped cases
are rejected. `-Demonstrate` repeats one ADM lifecycle and one explicitly doubled
ACC-04 consumer lifecycle after the suite; those repetitions do not add distinct
NUnit cases. A general solution test run without `COURSEWORK_TEST_POSTGRES` skips the
PostgreSQL fixtures, so it is not proof those cases executed. Actual results and
scope are recorded in `KT2-VALIDATION.md`; new remote CI must be checked separately.

## Evidence of work

- **Changed files / commit / pull request:** [Team 8 Result Pattern (#448)](https://github.com/owlCoder/security-lab/pull/448) and [teacher review after student withdrawal (#561)](https://github.com/owlCoder/security-lab/pull/561). The main flows are under `backend/Platform.Api/Modules/Access/` and `backend/Platform.Api/Modules/Administration/`, with regression coverage in `backend/Platform.Coursework.Tests/`.
- **Run instructions:** Follow the [ADM-08 HTTPS demo](#reproduce-the-real-adm-08-live-flow), the [ACC-04 HTTPS demo](#reproduce-acc-04-with-the-local-att-stub) and the [PostgreSQL regression checks](#repeat-the-nunit-regressionintegration-checks) above.
- **Baseline validation:** On 2026-12-05, local checks at [main commit `78dc12f`](https://github.com/owlCoder/security-lab/commit/78dc12f3fd130bfd44e1790acf068e2b21beb6ea) passed 133/133 Coursework tests with isolated PostgreSQL, 21/21 ACC-04 HTTPS checks (12 HTTP) and 59/59 ADM-08 HTTPS checks (36 HTTP). The live ACC-04 demo uses ATT and membership fixtures; the ADM-08 demo uses PostgreSQL and real Identity sessions.
- **Withdrawal follow-up:** Local validation of the code in [`fe7e71c`](https://github.com/owlCoder/security-lab/commit/fe7e71c497d7c2cac0e032c2d9db387a1524805e) passed 24/24 focused ACC-04 checks and 10/10 KT1 authorization checks. The new regression test uses real ACC-02 PostgreSQL membership and an ATT double.
- **CI:** [The #448 run](https://github.com/owlCoder/security-lab/actions/runs/47423867145) passed both backend and frontend, including both HTTPS demos. [KT2-VALIDATION.md](KT2-VALIDATION.md) records the earlier validation increments.

## Result Pattern for ACC-04 and ADM-08

Normal failures are values. Reads use `PortResult<T>` (found, missing or
unavailable); mutations use `WriteResult` or `AdminWriteResult` (updated, denied,
conflict or unavailable). The HTTP contract and central Access policies are
unchanged. An unavailable provider never authorizes an operation.

ADM-08 returns separate results for opening the storage session, recording the
audit and committing the transaction. If the audit does not match the mutation,
the session cannot commit it. Database failures are translated at the adapter;
closing the uncommitted session rolls back the mutation. Root provisioning
reports a conflict with an existing root as a result, and the operator reports
a nonzero exit code. Invalid Coursework startup configuration also exits
without exposing the module routes.

The ADM-08 policy logs a diagnostic warning with the request correlation ID and
store phase: `Open` for session-open failure, `Query` for query failure, or
`Cancelled` when work in the store phase is canceled. It emits at most one store
warning per evaluation. When the central Access policy deadline expires, the
decision is denied with `PolicyError`. The warning is separate from durable audit.

The live runners stop on the first failed check and save a redacted result and stage.
FluentResults' `Result.Try` translates faults from library calls at the boundary;
it does not prevent PostgreSQL or HTTP libraries from raising a fault at runtime.
Provider cancellation returns a failed or unavailable result and stops processing.
The KT1 interface uses a local TypeScript `RequestResult` union to distinguish a
received HTTP response from an unavailable or unreadable response. PowerShell
reports failure with a nonzero exit code.

Kestrel owns transport rejections while reading a request body: malformed requests
and a lower server body limit keep their native status, including `413`. The
Coursework middleware independently enforces its 16 KiB cap when Kestrel accepts
the input. Its regression tests use a real Kestrel listener.

Required attempt-service dependencies are checked by host DI. If a provider needed
for a draft policy is absent, the policy denies access and logs the correlation ID.
If the resource resolver cannot load an ATT provider, it returns no attempt scope.
An uncompleted audit relay batch returns `Unavailable`; it does not acknowledge
uncommitted receipts. The operator exits with code 1 so the batch can be retried.

## Normal ADM-08 runtime configuration

The repeatable live tool above supplies isolated fixture configuration automatically.
For a manually provisioned runtime, configure secrets externally:

| Configuration | Meaning |
|---|---|
| `CourseworkAdministration:Enabled=true` | Explicitly enable the four ADM endpoints |
| `ConnectionStrings:Identity` | Real current account/session provider |
| `ConnectionStrings:Team21` | Existing ACC-01 catalog provider |
| `ConnectionStrings:CourseworkAdministration` | ADM-owned schema, with narrow runtime grants |
| `ConnectionStrings:Audit` | Durable Identity/central audit provider |

Provider migrations remain owned by their modules. The web host does not perform
ADM operator provisioning or migrations on an HTTP request. Configure the
schema-owner connection in `COURSEWORK_MIGRATION_CONNECTION`, then run:

```powershell
dotnet run --project backend/Platform.Coursework.AdminTool -- migrate
dotnet run --project backend/Platform.Coursework.AdminTool -- grant-runtime YOUR_EXISTING_RUNTIME_ROLE
dotnet run --project backend/Platform.Coursework.AdminTool -- bootstrap-root COURSE_GUID ACCOUNT_GUID --confirm-initial-root
```

Bootstrap additionally consumes external `ConnectionStrings__Identity` and
`ConnectionStrings__Team21`. Actual confirmed IDs must refer to an existing active
account/course. The tool creates neither account nor catalog course. It serializes
competing initial-root attempts, is idempotent for the same root and rejects replacing
another root. Local metadata/root/operator audit commit together or roll back. There
is no HTTP root endpoint or implicit teaching/global-role promotion. Operator events
identify their operator origin without inventing an end-user actor. The HTTP runtime
role cannot provision root columns or rewrite/delete producer audit. Root recovery or
transfer still requires an agreed operator procedure; no recovery API is claimed.

For configured local HTTPS, the existing `AdministrationKt2` profile listens on
`https://localhost:7188` after `dotnet dev-certs https --trust`. That optional manual
profile uses the existing Development startup and its module seeds; use dedicated
local/test provider connections. It is separate from the Production live launcher,
which needs no certificate-store changes. A real reverse proxy must provide the
correct trusted scheme/host; production forwarding/deployment is not added here.

| API operation | Required administrative authority |
|---|---|
| GET `/api/course-administration/{courseId}` | ViewAdministration in that exact course |
| PUT `/{courseId}/settings` | ManageSettings; expected current version |
| POST `/{courseId}/delegations` | Root with ManageDelegations; allowed limited capabilities only |
| POST `/{courseId}/delegations/{grantId}/revoke` | Same-course root; active non-root target; expected version |

All routes use shared Access metadata. Actor identity comes only from a validated
real session; no client-supplied actor, global role/header or synthetic cookie grants
authority. Mutations require `X-Coursework-Request: 1`; a supplied Origin must match
the request scheme/host. Bodies are bounded at 16 KiB. Unauthenticated requests use
401; foreign/missing/administrative-store-failure responses use the same public 404;
Identity outage uses uniform 503. Responses are `no-store`.

`CatalogCourseDirectory` reads the published ACC-01 context without writing its
tables. Current active course status is checked in policy and before own commit.
Per-course locks order administrative changes/revocation; exact grants and versions
are bound to reads/writes. Identity/catalog/administrative providers are independent
transactions: no distributed atomic revocation guarantee is claimed. A change racing
after a final provider check can overlap an already running operation; every following
request reads current state. Final provider failure rolls back staged local changes.

## Central Audit relay and deliberate unmapped records

Normal writes require their matching durable producer event in the same ADM
PostgreSQL transaction. Outbox records contain metadata only. For explicit central
delivery, configure `ConnectionStrings__Audit` and the producer operator connection:

```powershell
dotnet run --project backend/Platform.Coursework.AdminTool -- relay-once
```

The batch consumes server-authored records via the published `ITrustedAuditWriter`,
uses stored trusted actor/correlation, stable source/action event IDs and separate
acknowledgement receipts. Successful delegation/revocation maps to the existing
`course.delegation.*` types, per administrative capability; producer DENY maps to
`access.denied`. Central failure leaves records unacknowledged; a crash after central
append can be retried without duplicated event content. Original producer events
are never rewritten/deleted. This is at-least-once delivery with central idempotency,
not a distributed transaction. Central occurrence time is delivery time; original
producer occurrence time remains in the outbox.

The central catalog still has no agreed ADM settings-change/root-bootstrap/read-success
type. Those records stay durable locally and are counted as
`retained_without_catalog_mapping`. They are not silently retyped or falsely marked
delivered. The relay is an explicit operator command, not a hidden scheduled task.
Human audit-schema acceptance remains pending.

## ACC-04 actual-provider boundary remains open

The source includes a real-session consumer API and adapters:

| Route | Shared Access requirement | Additional application checks |
|---|---|---|
| GET `/api/resource-attempts/{id}` | existing `attempt.read` | Current owner/account/membership and exact snapshot |
| GET `/{id}/review` | existing `attempt.read.course` | Active teacher and active student owner in the same course; `AwaitingManualReview`; exact ACC-08-approved snapshot including version |
| PUT `/{id}/answer` | `attempt.draft.update` concrete policy | Student owner, InProgress, valid answer, exact snapshot/CAS and provider audit receipt |

The teacher is the actor on the review route, so the teacher's Identity account and
session are validated. The owner's Identity account status is deliberately not checked
separately: `BLOCKED` or `ARCHIVED` does not by itself deny review if the owner still
has active student membership in that course and the other review checks pass.

If the owner is no longer an active student in that course, teacher review returns
the generic HTTP 404. The denied request does not grade the attempt or change its
`AwaitingManualReview` state. This route can return the answer again once active
student membership is restored and the other review checks pass.

The shared read policies are preserved. The ATT attribute resolver supplies the
trusted course, owner, state and version. The course review service requires the
snapshot from the same ACC-08 decision to match its initial metadata before
dispatching `authorized-read`. A resolver decorator forwards unrelated resource
types to the existing resolver. A
fresh-scope bridge consumes `Platform.Access.Contracts.IMembershipReader`. Outside
Development, [ACC-02 (#172)](https://github.com/owlCoder/security-lab/pull/172)
registers the PostgreSQL membership reader; configure `ConnectionStrings:Membership`.
An empty membership reader grants no access.

Enable `CourseworkAttempts:Enabled=true` only with an available trusted provider.
Configuration requires Identity plus `CourseworkAttempts:ProviderBaseUrl` (fixed HTTPS
URL ending in `/`, no credentials/query/fragment) and external `ProviderToken`. The
ATT adapter forwards no browser cookies or client credentials, follows no redirects,
strictly validates/bounds responses at 64 KiB, and applies a five-second deadline to
headers and body. It never automatically retries a mutation.

**Choose one source in `Development`.** `CourseworkAttempts:Enabled` and
`Access:DevelopmentSources` cannot both be `true`. ACC-04 registers the ATT
attribute resolver for `attempt`. The host rejects this combination at startup
because ACC-08 development sources require that no resource resolver is already
registered.

| Flow | `CourseworkAttempts:Enabled` | `Access:DevelopmentSources` |
|---|---|---|
| ACC-04 with a configured ATT provider | `true` | `false` |
| ACC-08 demo with [seeded sources](../ACC-08-izvori-atributa.md) | `false` | `true` |

The ACC-04 `-AttemptDemo` launcher runs the API in `Production` with an isolated
ATT stub and does not use the ACC-08 development sources.

The proposed `acc04-att-v1` transport contract is in `CONTRACTS.md`. Its provider must
atomically bind Id/OwnerId/CourseId/State/Version, preserve historical answers and
commit mutation audit with a nonempty receipt; operation IDs support deduplication.
A lost reply can leave an unknown remote commit outcome; clients must re-read state
before an intentional subsequent change. The consumer checks the current session
before provider dispatch and before returning a read, but no cross-provider rollback
of an already started remote write is claimed. Local request logs are diagnostic,
not proof of durable ATT audit.

The `Acc04UsesPersistentMembershipAndRejectsSameSessionAfterLeavingCourse` test
starts the API in Production mode and uses PostgreSQL for Identity and ACC-02
membership. The owner can read and update a draft while enrolled. After withdrawal,
the original session remains valid, but both draft operations return HTTP 404 and
the rejected update never reaches the ATT double.

The `Acc04TeacherCannotReviewAfterStudentLeavesCourse` test covers the teacher's
existing session separately. Once the owner leaves the course, review returns
HTTP 404 without fetching the answer. A new enrollment allows the teacher to read
the same answer and version; the review flow never writes to the attempt.

The `Acc04CourseReviewWithholdsAnswerWhenOwnerLeavesDuringRead` test covers the
second membership check. Its membership double reports the owner as withdrawn
after the ATT double prepares the answer. The API withholds the answer, returns
the same generic HTTP 404 and records an `AUTHORIZATION_CHANGED` denial.

The ATT implementation for reading and saving drafts is still pending. The live
ACC-04 demo continues to use the ATT and membership doubles. The real ADM live
demonstration leaves ACC-04 routes disabled. Obtain the actual ATT provider contract,
integration and human acknowledgement before marking criteria 1/2 fully complete.

## Individual defense map

| Key code | Explain and demonstrate |
|---|---|
| `Modules/Access/AttemptPolicy.cs`, `AttemptService.cs` | Server ownership/scope; snapshot binding; authorized-only conflict; immutable submitted/completed answers |
| `Modules/Access/Integration/` | Public membership contract; trusted ATT metadata; fixed-origin credential boundary; exact CAS/audit provider obligation |
| `Modules/Administration/AdministrationPolicy.cs` | Course-scoped capabilities; root-only delegation/revocation; separation from teaching/global account powers |
| `Modules/Administration/Persistence/` | Course locks, version checks, fresh authority, transactionally matched change/audit; rollback on failure |
| `Modules/Administration/Integration/` | Real read-only catalog; controlled first-root bootstrap; central relay acknowledgement/idempotency and unmapped records |
| `Platform.Coursework.Demo/` and live script | Real HTTPS/Kestrel process, pinned temporary certificate, normal login, restart persistence, exact-cookie revocation and cleanup |
| `Platform.Coursework.Tests/` | Identify which cases use real providers and which deliberately use neighboring-provider doubles; explain a positive and negative case |

Use actual Git/PR links and dates for contribution evidence. PRs #199, #205 and #253 record the published work. Link Tapiz cards and external contract reviews only when they exist. No separate CONTRIBUTION file or fabricated completion history is
required. Architecture/DFD links are in `diagrams/README.md`; recorded local checks
are in `KT2-VALIDATION.md`.
