# Team 21: ACC-01 and ACC-06

For the final candidate, see [M1 startup and submission evidence](M1-SUBMISSION.md).

## Demo database: startup and seed (start here)

One script builds a reproducible Team 21 demonstration database from a clean checkout. No private files are
needed: it generates its own local passwords. Development only.

### Requirements

| Tool | Version | Note |
|---|---|---|
| Git | any | clone the repository |
| Docker Desktop (Windows, macOS) or Docker Engine (Linux) | running | pulls `postgres:17-alpine` on first use |
| .NET SDK | 10.0.x | verified with 10.0.403; `dotnet-ef` comes from `dotnet-tools.json` (`dotnet tool restore` runs automatically) |
| Node.js and npm | 22.12+ | frontend only |
| PowerShell | Windows PowerShell 5.1 (verified) or PowerShell 7 `pwsh` (not verified) | see "Verified platforms" |

**Verified platforms:** only Windows 11 with Windows PowerShell 5.1, Docker Desktop and .NET SDK 10.0.403. Linux,
macOS and PowerShell 7 (`pwsh`) have **not** been verified. The script is written for them (no Windows-only
commands except `icacls`, replaced by `chmod` elsewhere), but treat those platforms as untested.

The first run needs network access for the PostgreSQL image, NuGet and npm packages. Free local ports:
`55421` (demo PostgreSQL), `5099` (temporary seed API), `5080` (API) and `5173` (frontend).

### Commands from a clean checkout

```powershell
git clone https://github.com/owlCoder/security-lab.git
cd security-lab

# 1. PostgreSQL, migrations, permissions and seed (type "yes" when asked, or add -Yes)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/team21/seed-demo.ps1

# 2. Backend: http://localhost:5080 (foreground, Ctrl+C stops it)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/team21/seed-demo.ps1 -StartApi

# 3. Frontend, in a second terminal: http://localhost:5173
cd frontend
npm ci
npm run dev

# Demo password and the current MFA codes of admin and teacher
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/team21/seed-demo.ps1 -ShowLogin
```

These are the verified Windows PowerShell 5.1 commands. With PowerShell 7 (not verified) use
`pwsh -NoProfile -File scripts/team21/seed-demo.ps1` with the same options.

Expected end of step 1 (about two minutes the first time, under a minute afterwards):

```text
Team 21 seed PASS: 6 accounts, OIB-2026 (active) and OIB-2025 (archived), teacher and student memberships, groups A and B, group and course-wide material references.
```

### What `seed-demo.ps1` does

1. **PostgreSQL**: starts the dedicated container `team21-demo-db` (`postgres:17-alpine`, volume `team21-demo-pgdata`,
   `127.0.0.1:55421` only, restart policy `unless-stopped`). It never uses the Compose `db` service, the local `.env`
   or any other database, and it refuses a container with that name that it did not create.
2. **Roles**: deployment role `t21demo_migrator` (database owner, used only for migrations) and runtime roles
   `t21demo_identity`, `t21demo_membership`, `t21demo_team21` and `securitylab_audit_runtime`. They have no superuser,
   create-database, create-role, inherit or bypass-RLS rights.
3. **Migrations** as `t21demo_migrator`: `PlatformIdentityDbContext`, `AccountDbContext`, `AuditDbContext`,
   `CoursesDbContext`, `GroupsDbContext` and `MembershipDbContext` (Release build of `Platform.Api`).
4. **Permissions**: `scripts/team21/bootstrap-course-enrollment-lock.sql` (NOLOGIN owner `t21demo_lock_owner`,
   `EXECUTE` only for the Membership runtime role), `scripts/audit/bootstrap-runtime.sql`, and the runtime grants of
   the verified Team 21 procedure. These include the five-column grant
   `UPDATE ("IsDeleted","DeletedAt","DeletedBy","UpdatedAt","UpdatedBy") ON groups."GroupMembers"`. Runtime roles get
   no `DELETE`, no `TRUNCATE`, no DDL and no `UPDATE` on Audit history.
5. **Existing seeders**: starts the real API once in Development with the runtime roles. The opt-in seeders
   (`DevelopmentAccountSeeder`, `CourseDevelopmentSeed` with `DemoGroupsSeeder` through `Team21:DemoSeed:Enabled`, and
   `Team21DevelopmentTeacherSeed` through `Team21:SeedTeacherDemo`) create the accounts, courses, groups, material
   references and the OIB-2026 teacher membership.
6. **Authorized flows** through the same API: real session, CSRF, MFA, Access Control and persistent Audit.
   - The administrator creates Student B and the outsider (`POST /api/admin/accounts`).
   - The teacher enrolls Student A and Student B (`POST /api/courses/{id}/members`) and adds them to groups A and B.
   - The teacher logically removes the synthetic ACC-06 fixture members `…000a`/`…000b` from those groups, so group
     membership only refers to real Identity accounts.
7. **Verification** of the result in the database, then the temporary API stops.

### Demo accounts and data

All accounts use the same generated password (`-ShowLogin`).

| Account | Role | ID | OIB-2026 | Group |
|---|---|---|---|---|
| `admin@example.com` | Administrator, MFA | `11111111-…` | – | – |
| `teacher@example.com` | Teacher, MFA | `44444444-…` | Teacher | manages A and B |
| `student@example.com` (Student A) | Student | `22222222-…` | Student | A |
| `student-b@example.com` (Student B) | Student | generated by Identity | Student | B |
| `outsider@example.com` | Student | generated by Identity | not a member | – |
| `blocked@example.com` | Student, Blocked | `55555555-…` | not a member | – |

- **Courses**: `OIB-2026` active (`21000000-0000-0000-0000-000000000001`), `OIB-2025` archived (`…0003`). The existing
  course seed also adds `WEB-2026` (`…0002`).
- **Groups in OIB-2026**: A (`00000000-0000-0000-0000-00000000a00a`) and B (`…a00b`).
- **Material references** (ASN assignment IDs; ACC-06 stores only the audience):
  - `assignment/00000000-0000-0000-0000-00000000d00a` is restricted to group A.
  - `assignment/…d0cc` is visible to the whole course.
  - `…d0a0` belongs to the archived course.

### MFA

Administrator and Teacher require MFA (US-19). During the seed the script enrolled both accounts. Their TOTP keys
are kept only in the local state file and work like an authenticator app.

1. Log in at <http://localhost:5173/login> with the email and the password from `-ShowLogin`.
2. When the six-digit code is requested, run `-ShowLogin` again and enter the current code for that account. You can
   also add the printed key to Google or Microsoft Authenticator (manual key entry).
3. A code is accepted once; wait for the next 30-second code to sign in again. The MFA step expires after 5 minutes.

Students have no MFA.

### What to demonstrate

| Step | Expected |
|---|---|
| Teacher: log in with MFA, open OIB-2026 and its groups | 200; groups A and B |
| Teacher: add or remove a group member | 201 / 204, one `course.group.member.*` Audit record; without `X-CSRF-TOKEN` 403 |
| Student A: `GET /api/materials/assignment/…d00a` | 200 |
| Student B: same request | 404 (closed material of another group) |
| Student A and B: `GET /api/materials/assignment/…d0cc` | 200 |
| Outsider: course materials or groups | 404 |
| `blocked@example.com` login | 401 |
| Wrong MFA code | 401 `invalid_mfa` (400 `invalid_request` only for a malformed request) |

### Running it again and safety

- A second run adds nothing that already exists. It never deletes data, never restores a removed group membership or a
  revoked course membership, and never changes an existing account role, status or password.
  - The account seeder only runs on an empty Identity schema.
  - If any development account was changed, the script stops before starting the API.
- Secrets (database passwords, demo password, demo MFA keys) live only in the state file outside the repository,
  readable by the current user:
  - Windows: `%LOCALAPPDATA%\SecurityLab\team21-demo\state.json`.
  - Linux and macOS: `~/.local/share/SecurityLab/team21-demo/state.json`.
  - They are printed only with `-ShowLogin`.
- The API runs from that directory, so it never reads the repository `.env`. It stops if user-secrets would redirect
  part of the run to another database.
- Options:
  - `-Yes` skips the question.
  - `-NoBuild` reuses the Release build.
  - `-DbPort` (first run only), `-SeedApiPort` and `-ApiPort` change ports.
  - `-StateDirectory` moves the state. Use a new, dedicated folder: the script restricts it to the current user.

### Known limitations

- **ACC-07 warning in the API log.** The log shows `42501 permission denied for table CourseDelegations` from
  `DelegationExpiryRecorder`. This limitation comes from the isolated Team 21 demo configuration: ACC-07 delegations
  (Team 10) are not part of this demo, so `t21demo_membership` deliberately gets no rights on that table. The warning
  does not affect ACC-01 or ACC-06. Delegations need their own setup
  ([ACC-02/ACC-07](../components/ACC-02-ACC-07-pokretanje.md)).
- **Platforms.** Only Windows 11 with Windows PowerShell 5.1 is verified. Linux, macOS and PowerShell 7 are not.
- **Local MFA keys.** The demo MFA keys of admin and teacher are kept in the local state file. The platform has no
  MFA reset, and without the keys nobody could sign in as these accounts after the seed. They are demo accounts on a
  local database only.
- **Removed fixture members.** The synthetic fixture members stay in `groups."GroupMembers"` as logically removed
  rows (history).
- **Development only.** The demo runs only in Development over `http://localhost`.

### Troubleshooting

| Message or symptom | Fix |
|---|---|
| `Docker is not running` | Start Docker Desktop or the Docker service. |
| `Port … is already in use` / `docker run failed` | Free the port, or choose another one with `-SeedApiPort`, `-ApiPort`, or `-DbPort` (first run only). The frontend proxy expects the API on 5080. |
| `These user-secrets would send part of the demo to another database` | Remove the listed keys (`dotnet user-secrets remove "<key>" --project <project>`). |
| `… already has MFA from another authenticator` | The script cannot sign in as that account. The data are kept; finish the step in the browser, or recreate the demo (below). |
| `state file … is missing` / `volume … already exists` | The script does not reuse unknown data. Recreate the demo (below). |
| `Build failed` | Stop a running API that locks `bin/Release`, then run again. |
| API log: `permission denied for table CourseDelegations` | Expected in this demo configuration; see "Known limitations". |
| MFA codes rejected after the Windows profile or the ASP.NET key ring was reset | Development keeps the Data Protection key ring in the user profile. Recreate the demo (below). |

Recreate the demo from scratch. This deletes only the Team 21 demo data:

```powershell
docker rm -f team21-demo-db
docker volume rm team21-demo-pgdata
Remove-Item -Recurse "$env:LOCALAPPDATA\SecurityLab\team21-demo"   # Linux/macOS: rm -r ~/.local/share/SecurityLab/team21-demo
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/team21/seed-demo.ps1
```

Stop the database with `docker stop team21-demo-db` and start it again with `docker start team21-demo-db`, or with
`-StartApi`.

## Final submission (2026-12-03)

Branch `feature/team21-final-submission` combines the published work with merge commits only, without rebase, squash or force-push:

| Source | Branch | SHA |
|---|---|---|
| M1 | `feature/team21-final-candidate-acc02` | `1e644f46b2950cfd6995ae0872479262d524a2b2` (code candidate `ed8a6c5c`, ACC-02 fix `f90204c0`) |
| M2 | `fix/team21-m2-final-docs` | `3045aa800f1ba5fea13bd29845321dd76912de67` (focus test fix `38326717`, M2 documentation) |
| Upstream | `main` | `118ea89541f4f3cde44fa84aa7a38350127e0b13` |

The M2 merge had no conflicts. The `main` merge had one conflict in `backend/Platform.Audit/Contracts/AuditEventCatalog.cs`: both sides had added independent private schema helpers (Team 21 `CourseChange` and `GroupMemberChange`, upstream `LaboratoryMutation`). The merge keeps both sides unchanged.

Verification on the integrated tree (Windows 11, .NET SDK 10.0.403, Node 24, Docker with `postgres:17-alpine`; executed sequentially):

| Check | Result |
|---|---|
| Release solution build | 0 errors, 19 warnings |
| `Team21.Acc.Tests` | 594 passed, 0 failed, 81 skipped (PostgreSQL cases run in the runner below) |
| `scripts/test-team21-postgres.ps1 -Profile All` | 104/104 in seven profiles |
| `Platform.Tests` | Team21 filter: 88 passed, 2 skipped; complete project: 940 passed, 0 failed, 18 skipped |
| `Platform.Membership.Tests` / `Platform.Access.Tests` | 100/100 / 240/240 |
| `Platform.Identity.Tests` | 1142/1142 |
| `Platform.Audit.Tests` | 505 passed, 0 failed, 71 skipped (they need an isolated Audit PostgreSQL or backup/restore environment) |
| Frontend `npm run build` and `vitest run` | build passed; 660/660 in 51 files |

An isolated smoke test on a fresh PostgreSQL database used separate deployment and runtime roles, the five-column `GroupMembers` grant below and HTTPS. A Development run with the opt-in seed confirmed MFA, CSRF (403 without a token), enrollment (201), group member add (201), duplicate (409) and logical removal (204 with `DeletedAt` and `DeletedBy`). It also confirmed one persistent Audit record per mutation, one `access.denied` record for the denied group creation, Student A/B material isolation, and rejection (401) of a pre-login session cookie replayed after a new login (upstream IDN-11). A Production restart against the same database, with seeding off, confirmed health, authentication with MFA, group add and remove, and CSRF enforcement. Runtime roles have no table-wide `UPDATE`, `DELETE` or `TRUNCATE` on `GroupMembers` or on Audit history, and no superuser, database-creation or role-creation rights.

Remaining before submission: Ubuntu CI on the final pull request, review by a member of another team, the Tapiz Boards link, and each member's personal AI disclosure. Known external finding B6b (cross-tab session display in the Identity frontend, owned by Team 1) and the deferred items BL-M1-04, D7, the material denial Audit and the Visibility Audit are described in [M2 handoff](kt2-member2/HANDOFF.md) and [M1 submission](M1-SUBMISSION.md).

> **Historical:** the note below describes an earlier review branch and is kept for traceability.

> This copy describes **local review branch `feature/acc-integration-review-v2`**, integration `00b3c47` plus parent `fe6507f` and the approved Access/IDN patch. Production and test sources match `TestResults/t21-refresh-fe6507f-9e35c7`; the test/build results below are reused evidence, not new executions on review-v2. The original branch and old review merge remain untouched. KT1 design approval is preserved; completing the local merge commit requires separate final authorization. Publication and deployment remain blocked. See [candidate evidence and transfer blockers](acc-integration/MERGE_CANDIDATE.md).

Our two requirements from the specification:

- **ACC-01** Creating and archiving a course. Archiving stops new enrollments and keeps history.
- **ACC-06** Groups and visibility per group. Members of one group do not see the closed materials of another.

Login, enrollment, materials and audit storage are other teams' work. We use our own interfaces and fake data for them until their endpoints are up.

## Where things live

Our code is in three projects of its own: Core, Infrastructure and Api. Platform.Api references `Team21.Acc.Api` and calls two methods.

```
backend/
  Platform.Api/                     shared api, we touch Program.cs (2 lines) and the csproj (1 reference)
  Team21.Acc.slnx                   open this in Visual Studio or Rider
  Team21.Acc.Core/                  no EF, no ASP.NET
    Common/                         Result, Error, BaseEntity
    Interfaces/ICurrentActor.cs     who is calling
  Team21.Acc.Infrastructure/        EF and Postgres, no ASP.NET
    Common/                         shared by both contexts: TeamDbContextBase, ITeamDbContext, connection string
    Courses/Data/                   CoursesDbContext, ICoursesDbContext, "courses" schema
    Groups/Data/                    GroupsDbContext, IGroupsDbContext, "groups" schema
  Team21.Acc.Api/                   everything HTTP
    Team21AccModule.cs              wires it all into the api
    Courses/CoursesModule.cs        ACC-01 services and endpoints
    Groups/GroupsModule.cs          ACC-06 services and endpoints
    Extensions/ResultHttpExtensions.cs
    Services/HeaderCurrentActor.cs  fake login for Development
  Team21.Acc.Tests/                 NUnit tests
docs/team-21/                       this file and our KT1 / KT2 documents
  acc06-visibility/                 ACC-06 material visibility diagrams
  acc01-acc06-tests/                Member 8 security tests: component description, diagrams, KT1 demo
```

Core knows nothing about EF or HTTP and Infrastructure knows nothing about HTTP. That's the dependency direction the spec checks for (chapter 8.2), and the compiler holds it for us.

## Branches

```
main
 ├─ feature/acc01-courses           ACC-01
 │   ├─ feature/acc01-model
 │   ├─ feature/acc01-api
 │   ├─ feature/acc01-frontend
 │   └─ feature/acc01-tests
 └─ feature/acc06-groups            ACC-06
     ├─ feature/acc06-model
     ├─ feature/acc06-groups-api
     ├─ feature/acc06-visibility
     ├─ feature/acc06-frontend
     └─ feature/acc06-tests
```

Both feature branches start with the same base commits (this setup). Integration with other teams gets `feature/acc-integration` off `main` once both features have something to connect.

- Branch off the feature you work on: `git switch feature/acc06-groups`, then `git switch -c feature/acc06-visibility`.
- Open a pull request into the feature branch when you're done. The team lead reviews it.
- To pick up new work from the feature branch: `git merge feature/acc06-groups`.
- Use merge, not rebase. Rebase rewrites history and can drop someone's commits.
- Sub branches use a hyphen, `feature/acc06-visibility`. Git can't have `feature/acc06-groups` and `feature/acc06-groups/visibility` at the same time.

## First time setup

You need the .NET 10 SDK, Node 22.12+ and Docker.

1. Start Postgres. Copy `.env.example` to `.env` in the repo root, set a password, then:
   ```bash
   docker compose up -d db
   ```
2. Create a dedicated local PostgreSQL database for Team 21, for example `team21_dev`. Put its connection string
   in Team 21 user secrets for Development, using your local PostgreSQL settings:
   ```bash
   dotnet user-secrets set "ConnectionStrings:Team21" "Host=localhost;Port=5432;Database=team21_dev;Username=platform;Password=YOUR_PASSWORD" --project backend/Team21.Acc.Infrastructure
   ```
   For both the API and `dotnet ef`, `ConnectionStrings__Team21` takes precedence over Development user secrets.
   Set it in the process environment for both commands whenever targeting a database outside Development or
   overriding the local secret. Use the same environment and connection string for migrations and startup.
   If the API is configured through appsettings alone, set `ConnectionStrings__Team21` to the same target
   before running either migration command. Check the PostgreSQL host and database name before applying migrations.
3. Install the EF tool:
   ```bash
   dotnet tool install --global dotnet-ef
   ```
   Already have it? `dotnet tool update --global dotnet-ef`.
4. Build, apply migrations, run the tests and start the api:
   ```bash
   dotnet build backend/Team21.Acc.slnx
   dotnet ef database update --context CoursesDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
   dotnet ef database update --context GroupsDbContext --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
   dotnet test backend/Team21.Acc.Tests
   dotnet run --project backend/Platform.Api --urls http://localhost:5080 -- --environment Development
   ```
   Platform.Api has no launch settings, so without `--environment Development` it starts in Production. Production skips our user secrets and the header fake.
5. Check it's up:
   ```bash
   curl http://localhost:5080/api/health
   ```

Without the connection string the api still starts. Only our endpoints fail.


## Isolated PostgreSQL tests

Run from the repository root with a stable .NET 10 SDK and a local Docker engine for Linux containers. Use Windows PowerShell 5.1 on Windows 10 or newer with Docker Desktop. End-to-end verification on Windows PowerShell 7.4+ and on an Ubuntu Docker host is pending. Linux requires PowerShell 7.4+, `/usr/bin/setsid`, `/bin/sh`, `/usr/bin/base64`, readable `/proc`, and the local Docker socket at `/var/run/docker.sock` or `/run/docker.sock`. Have `postgres:17-alpine` available locally before running. The existing EnrollmentLock fixture also requires the Testcontainers resource reaper image. The runner checks the effective Docker endpoint, including `DOCKER_CONTEXT` and `DOCKER_HOST`, before creating resources.

```powershell
$sdk = Join-Path $env:LOCALAPPDATA 'SecurityLab-tools/dotnet-10.0.404/dotnet.exe'
./scripts/test-team21-postgres.ps1 -Profile All -DotnetPath $sdk
./scripts/test-team21-postgres.ps1 -Profile Course -DotnetPath $sdk -NoBuild
./scripts/test-team21-postgres.ps1 -Profile EnrollmentLock -DotnetPath $sdk -NoBuild
```

Set `$sdk` to your installed stable SDK, or omit `-DotnetPath` if it is already on `PATH`. Substitute any profile name from the table to run it individually. The default `All` builds the selected test projects in Release and runs the profiles sequentially. Use `-NoBuild` only after a successful Release build from the same checkout. Each profile has a 180-second test timeout by default, configurable with `-TestTimeoutSeconds` from 1 to 1800 seconds. Docker calls, readiness, discovery and the optional build also have time limits. If the runner rejects an `appsettings.json` or `appsettings.Testing.json`, use a clean worktree or review the local file before retrying.

| Profile | Cases | Coverage | Test process configuration |
|---|---:|---|---|
| Course | 12 | Courses, authorization, Membership adapter and transactional Audit | `TEAM21_ACC_TEST_POSTGRES` for `team21_course` |
| Identity | 2 | Identity account status and existing sessions | `TEAM21_IDENTITY_TEST_POSTGRES` for `team21_identity` |
| Acc06 | 63 | Group HTTP (22), attachment visibility HTTP (13), ASN group integration (9), Groups dependency failures (7), attachment boundaries (6), Groups persistence (6) | `TEAM21_ACC_TEST_POSTGRES` for `team21_acc06` and its fixture databases |
| LeastPrivilegeAudit | 4 | Mandatory Audit and restricted history access for groups (2) and courses (2) | `TEAM21_ACC_TEST_POSTGRES`, `TEAM21_ACC_TEST_AUDIT_RUNTIME`, `TEAM21_ACC_TEST_AUDIT_NO_INSERT`, `TEAM21_ACC_TEST_AUDIT_READER` for `team21_m109_audit` |
| DevelopmentMembership | 1 | Authoritative Development Membership and revocation | `TEAM21_DEV_MEMBERSHIP_TEST_POSTGRES` for `team21_dev_membership_runner` |
| GroupAudit | 1 | Real writer commit and rollback with a group mutation test caller | `TEAM21_GROUP_AUDIT_TEST_POSTGRES` for `team21_group_audit_runner` |
| EnrollmentLock | 21 | Enrollment/archive concurrency, rollback, migration and permissions | Local `DOCKER_HOST` for the self-managed Membership Testcontainers fixture |

Profile `All` runs 104 cases.

Database-backed profiles use a labelled container with tmpfs storage and a dynamically assigned IPv4 loopback port. Within that container the bootstrap role provisions separate databases and dedicated owners without superuser or role-creation privileges. Only the ACC-06 owner can create databases, for fixtures that create and drop their own per-case databases. The least-privilege Audit fixture uses migration ownership and three restricted login roles in the same physical database. The fixture grants table-level privileges, verifies that the negative runtime role lacks Audit INSERT, and verifies denial of Audit UPDATE, DELETE and TRUNCATE. The EnrollmentLock fixture provisions and cleans up its own containers. Each profile runs in a separate `Testing` process. The runner supplies the variables in the table and excludes inherited database settings and Development user secrets.

A successful run requires a clean process exit and a fresh TRX with the exact expected fixture and case identities, all passing. Discovery checks project, category and fixture, and `All` checks the complete declared PostgreSQL categories. Missing, unexpected or duplicate identities, inconsistent TRX, test failures and skips fail the run. Sanitized reports go to `TestResults/team21-postgres-<run-id>/`. Raw test output and TRX can contain secrets. The runner discards process output and removes its private scratch directory outside the checkout during cleanup.

Windows starts each native child in a private Job Object and verifies cleanup through that job. Linux starts each workload after checking an isolated session and process group. A watchdog in the group handles cancellation and cleanup when the control pipe closes, and the launcher verifies that no live members of that group remain. This covers descendants that stay in the group, including those that outlive the direct child. A failed containment check or cleanup verification fails the runner. Processes that escape the group, machine failures and abrupt termination are outside this verification.

The runner removes its container after checking the full ID and `org.securitylab.team21.pg-run` label. After a hard stop, use the same verified local Docker endpoint. Inspect the reported ID, or the reported unique name if creation was interrupted, using `docker inspect --type container --format '{{.Id}} {{json .Config.Labels}}' <id-or-name>`. Once both the full ID and ownership label match the run, use `docker rm --force --volumes <full-id>`. Remove any leftover private scratch directory for that exact run under `%LOCALAPPDATA%\Temp` on Windows or `/tmp` on Linux.

The 88 cases in the table describe the Member 1 corrective branch. After combining the Member 1 and Member 2 changes, compare discovered cases with the manifest and update it for reviewed changes. Run `All` and the platform lifecycle probes against that combined commit before using the reports as final evidence. GitHub Actions integration is pending review.

### Process lifecycle regression probes

Run the platform-specific command from the repository root. The probes exercise the launchers directly and require no Docker or PostgreSQL access. The Windows probe uses Windows PowerShell 5.1 to compile its small console fixture. The Linux probe uses PowerShell 7.4+ and the Linux utilities listed above.

```powershell
powershell.exe -NoProfile -File scripts/tests/test-team21-processes-windows.ps1
pwsh -NoProfile -File scripts/tests/test-team21-processes-linux.ps1
```

The probes check exit codes, argument and input handling, caller environment isolation, descendants retaining stdout or stderr, nested descendants, timeout, and cancellation. For the parent-exit cases, each probe checks the expected live process identities before releasing the parent. It observes survivors and an unrelated control process before teardown. The Linux probe also checks that the control pipe stays out of the workload and that a TCP Docker endpoint is rejected before invoking Docker or .NET.

## Calling our endpoints in Development

Platform.Api now authenticates Team 21 requests through the existing IDN session cookie, `SecurityLab.Session`. The host replaces our temporary actor with `SessionCurrentActor`, which reads the validated `IIdentityContext`. `X-Test-User`, `X-Stub-User` and other identity headers do not sign a caller in or override the session user, including in Development.

Use the existing IDN login flow described in [the platform development guide](../DEVELOPMENT.md). Set `API_BASE_URL` to that local API address and use the cookie jar obtained from that flow; do not weaken the existing secure-cookie settings. For example:

```bash
curl --cookie cookies.txt "$API_BASE_URL/api/courses/21000000-0000-0000-0000-000000000001/materials"
```

In the Development host, Team 21 reads active course membership from the ACC-02 store. LAB keeps its own Development membership reader. The account IDs in `Team21.Acc.Infrastructure/Groups/Fakes/DemoIds.cs` describe synthetic ACC-06 fixtures. Verify actual Identity IDs before setting up group members, especially in a database with existing accounts. A valid session still requires active membership on the requested course. The Team 21 reader grants no delegated review.

If your local database was seeded before the demo courses moved to the ACC-01 ids, create a new dedicated
Team 21 development database and point `ConnectionStrings__Team21` or your Development user secret at it.
Apply both migrations to the new database and start the Development host to seed it. Keep the original
database and the shared PostgreSQL volume so other modules' data and the old demo history remain available.

| Id ends in | Who or what |
|---|---|
| `…0001` | Teacher |
| `…0002` | Assistant with review rights |
| `…000a` / `…000b` | StudentA in group A / StudentB in group B |
| `…00bb` | Blocked student |
| `…00ff` | Active account outside the course |
| `21000000-…0001` | Demo course, active (ACC-01 sample OIB-2026) |
| `21000000-…0003` | Archived demo course (ACC-01 sample OIB-2025), teacher and StudentA are members |
| `…d00a` / `…d0cc` | Assignment restricted to group A / open to the whole course |
| `…d0a0` | Assignment in the archived course. StudentA gets 404, the teacher still gets 200 |

```bash
curl --cookie cookies.txt "$API_BASE_URL/api/materials/assignment/00000000-0000-0000-0000-00000000d00a"
```

When the validated session belongs to StudentB and the account/membership fixtures match, the material restricted to group A returns 404, the same answer as for a material that doesn't exist. This is not a way to impersonate StudentB through a header.

The demo teacher manages groups under `/api/courses/{courseId}/groups`:

| Method and path | What it does |
|---|---|
| `GET /` and `GET /{groupId}` | The course's groups, one group |
| `POST /` with `{ "name": "C" }` | Creates a group. Only in an active course, names are unique among active groups |
| `GET /{groupId}/members` | Current members |
| `POST /{groupId}/members` with `{ "userId": "..." }` | Adds an active student of the course |
| `DELETE /{groupId}/members/{userId}` | Removes a member, kept as history. Members of an archived group or course are frozen |

An authenticated caller with an Active account who isn't the course's teacher gets the existing service-level 404. Access rejects a non-active authenticated account with 403 before the service, without disclosing a protected resource.

Missing, invalid, expired or revoked sessions return 401 through the existing IDN validation. MFA-pending identities do not become authenticated Team 21 actors. The Development session bypasses for `/api/courses` and `/api/materials` have been removed; bypasses for other modules are unchanged.

`HeaderCurrentActor` remains available for isolated Development module tests. The integrated Platform.Api host uses the session adapter in every environment. Services retain their own authorization checks; authentication does not grant course membership or group access.

The HTTP integration tests in `Team21.Acc.Tests/Api/SessionCurrentActorHostIntegrationTests.cs` exercise the real host in Testing with real `SessionManager`, Team 21 services and isolated EF InMemory stores. Separate small Development pipelines verify the removed bypasses without starting the full Development host, its automatic migrations or hosted seeders. These tests do not prove PostgreSQL or complete account/membership integration.

### List courses

```bash
curl -i \
  --cookie cookies.txt \
  "$API_BASE_URL/api/courses"
```

Returns `200 OK` with a JSON array of `CourseDto` objects,
sorted by course code.

Only courses the current user is authorized to view are returned.
Archived courses remain readable with `status: "Archived"`.

### Get a single course

Replace `<course-id>` with an existing course GUID.

```bash
curl -i \
  --cookie cookies.txt \
  "$API_BASE_URL/api/courses/<course-id>"
```

Responses:

- `200 OK` — the course exists and the user may view it.
- `401 Unauthorized` — no valid identity was provided.
- `403 Forbidden` — the authenticated account is not Active at the Access boundary.
- `404 Not Found` — the course does not exist or access is denied.

At the course service boundary, both missing and forbidden courses return the same
`Course not found.` message to avoid revealing resource existence.

### ACC-01 teacher demonstration (M1-07)

ACC-01 uses the same authorization rules in all environments. An active Identity administrator can create a course. An active course membership permits reading and listing, and only an active `Teacher` membership on that course permits archiving. `CreatedBy` records the creator for audit and grants no permission.

Use a disposable local Development database. Point `ConnectionStrings__Team21`, `ConnectionStrings__Identity`, `ConnectionStrings__Membership` and `ConnectionStrings__Audit` at it. Set `Seed__DevelopmentPassword` locally and apply the Courses and Groups migrations before starting the host. Courses, Membership and the transactional Audit schema must be in the same physical database. Apply the M1-08 lock bootstrap for the Membership runtime role. See [Development accounts](../DEVELOPMENT.md#development-accounts-us-09).

For a Development host using restricted database roles, apply both Identity contexts, Membership and Audit migrations with a separate deployment role. Set `Identity__Development__MigrateOnStartup=false` and `Membership__Development__MigrateOnStartup=false` before starting the host. This leaves the Development seed enabled and checks migration history using read access in the database used by each module. Use `Identity__Development__SeedOnStartup=false` or `Membership__Development__SeedOnStartup=false` to disable the corresponding seed independently. All four controls default to true in Development and do not enable startup migrations or seeding outside Development.

For account creation in a fresh local demo, set `Identity__AdminAccountIds__0=11111111-1111-1111-1111-111111111111`. For an existing disposable database, verify the actual active administrator ID through the authenticated Identity session before setting the allowlist. Account creation still requires a valid administrator session, completed MFA and CSRF.

1. Start the Development API with `Team21__DemoSeed__Enabled=true` to seed the sample courses and ACC-06 fixtures, and `Team21__SeedTeacherDemo=true` to seed one explicit Teacher membership. Both flags are off by default. M1-07 requires an active `OIB-2026` (`21000000-0000-0000-0000-000000000001`) and the matching active Identity accounts, including `teacher@example.com` (`44444444-4444-4444-4444-444444444444` on a fresh database). It uses the ACC-02 store and transactional Audit. Restart preserves existing membership records, including revoked or suspended memberships.
2. Sign in as the teacher and complete MFA. With the active session and its CSRF token, enroll active students through `POST /api/courses/{courseId}/members` with `{"accountId":"<actual Identity ID>"}`. The Identity seed defines one active student, `student@example.com` (`22222222-2222-2222-2222-222222222222` on a fresh database). For a second student, use the normal authorized Identity account creation flow and use the returned ID. Set up ACC-06 group membership and audiences for those users after valid course enrollment. The existing synthetic group fixtures do not link those users automatically.
3. The teacher can get, list and archive `OIB-2026` and receives `404` for a different course without membership. The seeded administrator can create a course and needs the appropriate membership to read or archive it. Archiving prevents new enrollments and group mutations and preserves membership history. Use a fresh disposable database to repeat the scenario from the start.

ACC-03 teacher assignment remains unavailable. The opt-in seed provides fixture data for this Development demonstration. Production assignment and changes to existing course roles still depend on ACC-03.

### ACC-06 transactional Audit prerequisites

The integrated host registers the scoped central `IGroupMutationAudit` adapter in every
environment. `GroupService` saves each group mutation and records Audit in the same
transaction, then commits only after the central writer confirms `IsRecorded`. The adapter
returns a safe failure when the writer does not confirm the record.
The central writer joins the caller's Groups connection and transaction. The Groups and Audit
migrations must be present in the same physical PostgreSQL database, and Audit readers must
target that database.

Apply migrations with a separate deployment role. The Groups runtime role needs database
`CONNECT`, schema `USAGE` on `groups` and `audit`, and the existing group and group-member
table permissions. Creating groups and adding members require `SELECT` and `INSERT` on
their respective tables. Removing a member uses only the following column-level grant
(replace the example role with the configured Team21 runtime role):

```sql
GRANT UPDATE ("IsDeleted","DeletedAt","DeletedBy","UpdatedAt","UpdatedBy") ON groups."GroupMembers" TO demo_team21;
```

Grant Audit appenders only `SELECT` and `INSERT` on `audit.audit_events`. Keep application
roles without schema ownership, DDL or table-wide `UPDATE` on `GroupMembers`, and without
`UPDATE`, `DELETE` or `TRUNCATE` on Audit history. Verify the actual deployment database and
roles separately from the disposable Production-mode verification.

## Enrollment and archival locking (M1-08)

Deploy the Courses, Membership and Audit migrations to the same physical PostgreSQL database
before enabling enrollment. The Courses migration creates `courses.lock_course_for_enrollment(uuid)`
and revokes `PUBLIC EXECUTE` in the migration transaction. After migration, the database deployment
administrator runs `scripts/team21/bootstrap-course-enrollment-lock.sql` with psql against that database.
Set `TEAM21_COURSE_LOCK_OWNER` to a dedicated `NOLOGIN` role name and `MEMBERSHIP_RUNTIME_ROLE`
to the existing Membership runtime role name. The script creates the owner if needed, transfers
function ownership and grants the Membership runtime role schema `USAGE` and function `EXECUTE`.
Only the function owner receives the column permission needed for `FOR SHARE`.

The Membership runtime role also needs its existing membership table access, database `CONNECT`,
`USAGE` on `audit` and `SELECT, INSERT` on `audit.audit_events`. Audit readers should use the same
database. Local integration verification uses dedicated restricted roles. The shared environment's
actual database and role names are configured by its owners.

## Adding a table

1. Write the entity in Core under your feature, for example `Team21.Acc.Core/Courses/Course.cs`, deriving from `BaseEntity`.
2. Add a `DbSet` to your feature's context and its interface: `CoursesDbContext` and `ICoursesDbContext`, or `GroupsDbContext` and `IGroupsDbContext`.
3. Keys, indexes and lengths go in an `IEntityTypeConfiguration<T>` class in Infrastructure under your feature, for example `Team21.Acc.Infrastructure/Courses/Configurations/`. It gets picked up on its own.
4. Create the migration with the context and folder named:
   ```bash
   dotnet ef migrations add AddCourses --context CoursesDbContext --output-dir Courses/Data/Migrations --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
   dotnet ef migrations add AddGroups --context GroupsDbContext --output-dir Groups/Data/Migrations --project backend/Team21.Acc.Infrastructure --startup-project backend/Team21.Acc.Infrastructure
   ```
5. Read the generated migration before you commit it. A renamed property can come out as drop column plus add column.
6. Don't edit a migration someone already applied, add a new one.

Each feature has its own context, schema and migrations, the two sub teams don't share migration files.

## What every table gets

From `TeamDbContextBase` and `BaseEntity`:

- **CreatedAt and UpdatedAt** are filled on save, sync and async.
- **CreatedBy and UpdatedBy** are set in the service from the current caller: `CreatedBy = userId`.
- **CreatedAt and CreatedBy** can't be changed by an update, a save puts them back.
- **Soft delete** is done in the service. Rows with `IsDeleted` drop out of every query:
  ```csharp
  member.IsDeleted = true;
  member.DeletedAt = DateTime.UtcNow;
  member.DeletedBy = userId;
  await _context.SaveChangesAsync();
  ```
  Deleted rows are still readable with `.IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])`.
- **UTC dates.** Every `DateTime` is stored as UTC. The frontend sends dates with `toISOString()`.

Things to keep in mind:

- `Remove()` really deletes the row. On our tables we soft delete instead.
- A unique index needs the `IsDeleted` filter, otherwise a removed row blocks adding it back. One active member per group:
  ```csharp
  builder.HasIndex(m => new { m.GroupId, m.UserId })
      .IsUnique()
      .HasFilter("\"IsDeleted\" = false");
  ```
- An archived course is a normal row with an archived status. ACC-01 wants the history kept.
- `ExecuteUpdateAsync` skips the stamping, set `UpdatedAt` (or `DeletedAt`) in the setters yourself. `ExecuteDeleteAsync` really deletes, same as `Remove()`.
- The two schemas have no foreign keys between them. ACC-06 keeps `CourseId` as a plain column and asks ACC-01 about the course through an interface.

## Services and endpoints

Service interfaces go in Core (`Team21.Acc.Core/Courses/ICourseService.cs`), the implementation in Infrastructure (`Team21.Acc.Infrastructure/Courses/Services/CourseService.cs`). A service injects the context interface, never the concrete context:

```csharp
public CourseService(ICoursesDbContext context, ICurrentActor actor)
```

Services return `Result` or `Result<T>`:

```csharp
if (!_actor.IsAuthenticated)
    return Error.Unauthorized("Sign in first");

if (course == null)
    return Error.NotFound("Course not found");

return dto;
```

Endpoints are minimal APIs in the Api project, kept in a static class per feature (for example `CourseEndpoints`) and called from the module file:

```csharp
group.MapGet("/{id:guid}", async (Guid id, ICourseService courses, CancellationToken ct) =>
    (await courses.GetAsync(id, ct)).ToHttpResult());
```

`ToHttpResult()` gives 200 or 204 on success and ProblemDetails with the matching status on failure. `ToCreatedHttpResult()` gives 201 with a Location header.

The error message goes to the client as written, keep ids and database details out of it. Access is checked in the service on every request, hiding a button in the frontend doesn't count.

## Access control (ACC-05)

Main denies every route without access metadata, so each of our routes names an action from the central catalog:

```csharp
group.MapGet("/{id:guid}", GetCourse)
    .RequireAccess(AccessActions.CourseRead.Id);
```

The policies in `Team21.Acc.Api/Access` only check for an active account. Who may do what in a course or a group is still decided in our services.

In Development, `SessionCheckMiddleware` lets `/api/courses` and `/api/materials` requests without a session cookie through, because ACC-02 enrollment (`/api/courses/{id}/members`) relies on it. That does not open our routes: without a valid session our actor is anonymous and ACC-05 returns 401. `X-Test-User` no longer identifies anyone in Platform.Api.

## What is faked

Whoever first needs one writes the interface and its fake next to their code, registered in Development only. Outside Development the readers that stand in for other teams deny everyone.

| Fake | Stands in for | Owner | Status |
|---|---|---|---|
| `X-Test-User` header | Isolated Development actor fake | IDN teams own real login/sessions | retained for module tests; Platform.Api uses the validated session adapter |
| `FakeAccountStatusReader` | Blocked / active accounts | IDN-03 team | done, `DenyAllAccountStatusReader` outside Development |
| `Team21CourseMembershipReader` | Active course membership | ACC-02 / ACC-03 teams | Platform.Api uses the ACC-02 store in Development and the central Membership reader in other environments. ACC-03 assignment remains unavailable. |
| `LoggingVisibilityAuditWriter` | Audit log storage | AUD team | done, writes to the application log in every environment |
| `DemoGroupsSeeder` | Groups demo data | us | done, Development only |
| Material catalog | Labs and assignments | LAB / ASN teams | not needed while the visibility write side is not ours |

A fake is a test double, not an integration. Member 9 replaces them once the other teams have endpoints.

## ACC-06 visibility diagrams

The KT1 diagrams for server-side material visibility are in [acc06-visibility/](acc06-visibility/).

- **[Component architecture diagram](acc06-visibility/component-architecture.png).** The two material endpoints, `MaterialVisibilityService`, the readers it depends on and who owns each one. Team 21 readers are real, other teams' readers are fakes in Development and deny everyone elsewhere.
- **[Data flow diagram](acc06-visibility/data-flow.png).** Who asks for a material, the checks the request goes through, the tables and modules it reads, where the audit record goes and where the trust boundaries are. Denials, including a swapped id, a direct URL and a removed member, end in 404.

The decision rules behind both diagrams are in `Team21.Acc.Infrastructure/Groups/Services/MaterialVisibilityService.cs`. The group model they read is in [ACC-06-model.md](ACC-06-model.md).

## Member 8 — ACC-01 / ACC-06 security tests (KT1)

- [Component architecture, DFD and test scope](acc01-acc06-tests/PROJECT_COMPONENT.md) — component architecture and data flow diagrams (PNG), interfaces, isolated persistence and verified work.
- [KT1 demonstration](acc01-acc06-tests/DEMO.md) — reproducible commands and explanation of expected security results.

The test component uses real ACC-01/06 services, controlled external interface doubles and isolated test stores. It does not claim completed IDN, ACC-02/03, LAB/ASN, PostgreSQL or platform HTTP integration.

After the approved Part 8 handoff in `3fca69c`, 39 additional cases originally authored in Part 9 were exported for the member responsible for comprehensive security and integration testing. Part 9 retains 40 essential cases; all 118 earlier cases, including other members' Part 5 coverage, remain unchanged. Part 5 owns ACC-06 backend group management, while Part 9 owns integration, contracts and audit. Complete original sources remain in Git history before the reduction (`0c05a16`) and in the external `Team21-Part8-Handoff.zip`, available from the handoff owner. See [the handoff inventory and evidence](acc-integration/KT1_READINESS.md#predaja-testova-delu-8) before integrating the exported cases, to avoid duplicate fixtures.

## Commits

Short, area in brackets:

```
feat(acc06): group members load once per request
fix(acc01): archived course rejects new enrollments
test(acc06): a member of group A cannot read group B material
refactor(team21): result mapping lives in one place
docs(team21): migration commands in the readme
```

## Tests

```bash
dotnet test backend/Team21.Acc.Tests
```

Each rule gets a positive and a negative test (spec chapter 8). For access rules the negative ones are the important part: wrong user, swapped id, removed member.
The tests in `Infrastructure/` use the EF in memory provider. Filtered indexes and real SQL need a test on Postgres.

## Member 9 — integration, contracts and audit (KT1)

The integrated host now uses the validated IDN session identity. The older header actor in the project tree above remains a module test double. The candidate runs session validation before Access only on server-marked Team 21 endpoints. A scoped provider maps the validated actor and account status into the parent's RequireAccess policies; other routes retain the original provider and middleware order. Account status and membership remain Development fakes / non-Development deny-all defaults. The parent already supplies the real scoped CourseStateReader in every environment; a valid session alone does not grant access.

- [Integration plan and ownership](acc-integration/INTEGRATION_PLAN.md).
- [Component architecture](acc-integration/ARCHITECTURE.md) and [request data flow](acc-integration/DFD.md) — exactly two Part 9 Mermaid diagrams, showing current and pending connections.
- [KT1 readiness and demonstration](acc-integration/KT1_READINESS.md) — authorization matrix, threats, reproducible tests, local results and publication blockers.

The current integration branch was explicitly created from `feature/acc06-groups`; its recommended PR target is that parent, rather than the original future integration-from-main plan above. The parent ACC-01 implementation and CourseStateReader are present in this isolated candidate. They remain absent from the actual integration branch; no parent/PoC change has been transferred to it. Do not implement a duplicate course model or reader.

For this milestone use the isolated test commands in the readiness document. The database setup instructions above describe a separate development workflow: no migrations were executed during these checks. The unchanged real branch at `00b3c47` retains the `3fca69c` test reduction and has **158/158 passing Team 21 cases**, with none skipped; the Team 21 Release build passed with zero warnings and errors. The earlier 197/197 result is historical evidence from before the handoff. Neither result proves a passing full CI or an authoritative IDN account-status integration.

The previous 295-case Team 21 selection belongs to a separate temporary merged worktree with an Access/IDN proof of concept. That PoC has not been transferred or merged into the actual integration branch. Its test count and behavior must be assessed separately from the current 158 cases. Full CI, publication and merge readiness remain blocked; reducing passing tests did not resolve those blockers.

The updated `fe6507f` candidate passes **259/259 safe Team 21 cases**: 182 parent cases + 40 retained Part 9 cases + 34 PoC cases + 3 new environment-composition cases. The 39 exported cases have not been restored. Production is still blocked: DenyAllAccountStatusReader returns Inactive, membership is absent, and ACC-01 permissions deny all outside Development. Neither the EF-backed IDN status source nor its synchronization with status writes has owner approval.
