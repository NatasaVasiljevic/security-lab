# Security Lab

Security Lab is a collaborative student project for the Fundamentals of Information Security course. Its goal is to build an interactive laboratory platform as a modular monolith with well-defined module boundaries and contracts.

The repository contains a starter application, not a complete implementation: authentication, laboratories, authorization, evaluation, and persistent storage still need to be developed. The course project specification is available in [its original Serbian version](docs/spec/PROJECT_SPECIFICATION_OIB.pdf).

## Technology

The reference stack is React and TypeScript for the frontend, ASP.NET Core and C# for the API, PostgreSQL for data storage, and NUnit for tests. Alternative components may be used when justified and compatible with the domain rules and security boundaries.

## Requirements

| Tool | Version | Check with |
| --- | --- | --- |
| .NET SDK | 10.x | `dotnet --version` |
| Node.js | 22.12 or later (or 24 or later) | `node --version` |
| Git | any recent version | `git --version` |
| Docker Desktop | needed for login and the identity module (local PostgreSQL service) | `docker --version` |

## Getting started

Run all commands from the repository root unless stated otherwise. The commands below work in PowerShell, Command Prompt and Bash.

### 1. Get the code

```
git clone https://github.com/owlCoder/security-lab.git
cd security-lab
```

### 2. Start the API (terminal 1)

```
cd backend/Platform.Api
dotnet run --urls http://localhost:5080
```

Leave this terminal open. When the API is running, open <http://localhost:5080/api/health>. It should return JSON containing `"status":"ok"`.

### 3. Start the frontend (terminal 2)

```
cd frontend
npm ci
npm run dev
```

`npm ci` is only needed the first time and after `package-lock.json` changes. Then open <http://localhost:5173>. The frontend forwards every `/api` request to `http://localhost:5080` (see `frontend/vite.config.ts`), so the API must be running first.

To stop either program, press `Ctrl+C` in its terminal.

### 4. PostgreSQL for login and the identity module

Login and the identity module need the local PostgreSQL service. The API also starts without it, but login then does not work.

1. Copy `.env.example` to `.env` (`copy .env.example .env` in PowerShell or Command Prompt, `cp .env.example .env` in Bash).
2. Open `.env` and replace every `CHANGE_ME_FOR_LOCAL_DEVELOPMENT` with a value of your choice (the database password and the password of the development accounts). Never commit `.env`; it is already in `.gitignore`.
3. Start the service and check that it is healthy:

```
docker compose up -d db
docker compose ps
```

The database listens on `127.0.0.1:5432` only. Stop it with `docker compose down` (add `-v` to also delete its data).

Locally, the API applies the identity migrations and seeds the development accounts when it starts. See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for configuration, migrations, and the database reset.

### 5. Reset the LabVisibility demo data (AUT-04/AUT-07)

One command brings the student view and preview demo back to a known state without losing data. It first checks everything it needs (the `db` service, a real login over TCP with the user and password from `.env`, the build, a free API port) and does a dry run of the drop. It then renames the current `lab_visibility` schema to `lab_visibility_reset_backup` instead of dropping it, starts the API once in Development to apply the `InitialLabVisibility` migration and the demo seed, and checks the result. Only then is the backup dropped (`RESTRICT`, never `CASCADE`); if anything fails, the new schema is removed and the backup is renamed back. `-CheckOnly` runs every check without changing anything.

```
powershell -ExecutionPolicy Bypass -File scripts/labvisibility-reset.ps1
```

It needs `.env` from step 4 and Docker Desktop. The connection string is built from `.env` only for that run and is never written to disk. Expected result: `LabVisibility reset PASS: 2 labs (4444... published, 5555... draft), 3 tasks, 3 key rows`. Details and the PostgreSQL tests: [docs/components/AUT-04-AUT-07/persistence.md](docs/components/AUT-04-AUT-07/persistence.md).

The API itself uses PostgreSQL for LabVisibility only when `.env` has `ConnectionStrings__LabVisibility` (it is in `.env.example`; add it if your `.env` is older). Then the first start in Development applies the migration and seeds the demo labs, so the reset is needed only to return to a known state. Without the line the module keeps its data in memory. The full demo (accounts, steps, who explains what) is in [docs/components/AUT-04-AUT-07/demo.md](docs/components/AUT-04-AUT-07/demo.md).

### 6. Seed and demo for ACC-02/ACC-07 (Team 10)

```
powershell -ExecutionPolicy Bypass -File scripts/team10/seed.ps1
powershell -ExecutionPolicy Bypass -File scripts/team10/demo.ps1
```

The seed does not start the backend: it runs `scripts/team10/seed.sql` in the database and adds the demo courses, the teacher and the assistant. The demo signs in and checks enrollment, delegation, revocation and expiry. Before the first run, do the preparation steps in [docs/components/ACC-02-ACC-07-pokretanje.md](docs/components/ACC-02-ACC-07-pokretanje.md).

### 7. Seed and demo for ACC-01/ACC-06 (Team 21)

```
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/team21/seed-demo.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/team21/seed-demo.ps1 -StartApi
```

Verified only on Windows 11 with Windows PowerShell 5.1. Linux, macOS and PowerShell 7 (`pwsh -NoProfile -File …`) have not been verified.

The seed creates its own isolated PostgreSQL container (`team21-demo-db`), applies the migrations with a deployment role and grants restricted runtime roles. It then fills the demo data through the existing Development seeders and the real API (accounts, OIB-2026 and archived OIB-2025, memberships, groups A and B, material references). The frontend is started as in step 3. Requirements, accounts, MFA and troubleshooting: [docs/team-21/README.md](docs/team-21/README.md#demo-database-startup-and-seed-start-here).

## LAB module – running and demo (LAB-01 / LAB-07)

The laboratory routes (`/api/laboratories`) accept only a real login (IDN session). The `X-Test-User` header is used only by the automated tests.

### Setup (first run on an empty database)

1. Create `.env` and start PostgreSQL as in step 4 above, then wait until `docker compose ps` shows `healthy`. Do not set `AUDIT_RUNTIME_PASSWORD` yourself: leave it empty or as in `.env.example`, and the script in step 3 generates a strong one (at least 32 characters).
2. Start the API in Development as in step 2 (if it is already running, stop it with `Ctrl+C` and start it again). Wait for `Now listening on: http://localhost:5080`. On this start the API applies the Identity and Audit migrations, so the `audit` schema and the `audit.audit_events` table exist.
3. Stop the API with `Ctrl+C` and create the Audit database role once:
   ```
   powershell -ExecutionPolicy Bypass -File scripts/audit/bootstrap-runtime.ps1
   ```
   Expected: `Audit runtime role configured; credentials remain in the ignored local .env.`
4. Start the API again, so it reads the generated password from `.env`. The log shows `LAB-01 demo laboratorija 77777777-7777-7777-7777-777777777777 je spremna.`
5. Start the frontend as in step 3.
6. Teachers must use MFA (US-19). At the first login as teacher@example.com choose "Set up authenticator" and add the key to an authenticator app (Google Authenticator, Microsoft Authenticator). Later logins ask for the 6-digit code. Students do not need MFA.

### Test accounts and demo data

| Account | Password | Role on the demo course `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa` |
| --- | --- | --- |
| teacher@example.com | value of `Seed__DevelopmentPassword` in `.env` | teacher |
| student@example.com | value of `Seed__DevelopmentPassword` in `.env` | student |

Demo laboratory: `77777777-7777-7777-7777-777777777777`, "LAB-01 demo: Kontrola pristupa", created by teacher@example.com.

### Demo steps

Open <http://localhost:5173/login>, then the section "Laboratorije i jezičke verzije" on the home page.

1. Log in as **teacher@example.com**. In "Promena naslova" enter the demo laboratory id and a new title → success.
2. Log out and log in as **student@example.com**. The same rename is refused with `404` ("Laboratorija ne postoji ili nemate pristup"), so a student does not even learn that the laboratory exists.
3. Without login the laboratory routes return `401`; `X-Test-User` does not grant access.

### LAB-07: Serbian and English on the real server

1. Prepare the data once (Docker and `.env` as above): `powershell -ExecutionPolicy Bypass -File scripts/lab07/seed.ps1`. It applies the REV and LAB-07 migrations and adds a published revision of the demo laboratory, its English translation and a draft without a translation. Expected: `LAB-07 seed PASS`. Running it again changes nothing.
2. Add `ConnectionStrings__Laboratories` to `.env` (the script prints the exact line if it is missing) and restart the API.
3. As **student@example.com**, open the demo laboratory in "Prikaz laboratorije": Serbian and English show the same revision and the same evaluator (`event-set-v1`), only the text differs.
4. As **teacher@example.com**, add an English translation to the draft `07070707-0000-4000-8000-000000000002`. It is stored in PostgreSQL (it survives an API restart) and recorded in the audit log as `laboratory.translation.added`.

Details: [docs/components/LAB-07-localization.md](docs/components/LAB-07-localization.md).

### Tests

```
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj
```

Real session: `LaboratoriesSessionHttpTests`, `SessionIdentityAndAccessTests`. Demo data: `LaboratoryDemoSeedTests`.

### Known limitations

- In Development laboratories are kept in memory: they are lost when the API restarts, and the demo laboratory is created again.
- The "Nova laboratorija" form loads courses from ACC-01 (Team 21), which needs its own database (`ConnectionStrings__Team21`).
- A published revision and its translation (LAB-07) need the REV database (`ConnectionStrings__Laboratories` and the REV migrations, see the REV-05 section below). `scripts/lab07/seed.ps1` applies the migrations and adds the LAB-07 demo data. Translations are stored in PostgreSQL (schema `lab_localization`).

## REV-05 database and demo (REV-01 / REV-02 / REV-05)

Revision review (submit, return, approve and the decision history) needs the REV database. Nothing has to be typed by hand:

1. Do the LAB setup above (`.env`, `docker compose up -d db`, `scripts/audit/bootstrap-runtime.ps1`). Without the Audit runtime role login answers `503`, and an approval cannot be confirmed because its Audit record is written in the same transaction.
2. Check that `.env` has `ConnectionStrings__Laboratories` (it is in `.env.example`; add it if your `.env` is older).
3. Start the API with the default `Platform.Api` profile (`Development`, `LabDemo__Enabled=true`). On each start it applies the `LaboratoriesDbContext` and `RevisionSecurityDbContext` migrations and adds whatever demo data is missing. The log shows `REV-05 migrations are up to date.` and `REV-05 demo revisions are ready`.

The demo seed only adds rows that do not exist, so a restart creates no duplicates and keeps your changes (an approved or returned revision stays as it is). To start over, run `docker compose down -v` (this deletes all local data, not only the REV demo) and `docker compose up -d db`, then the steps above.

| Account | Password | Course grants on `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa` |
| --- | --- | --- |
| teacher@example.com | value of `Seed__DevelopmentPassword` in `.env` | all seven `revision.*` actions |
| teacher2@example.com | value of `Seed__DevelopmentPassword` in `.env` | all seven `revision.*` actions |

Both are teachers, so the first login asks them to set up MFA (US-19). The demo course requires an independent approver.

| Revision | Author | State | What to show |
| --- | --- | --- | --- |
| `e2000000-0000-4000-8000-000000000001` | teacher2 | In review | teacher@ finds it under "Na čekanju" and returns it with a reason or approves it |
| `e2000000-0000-4000-8000-000000000002` | teacher@ | In review | teacher@ gets no approve button: the course requires another approver. A direct approve request is refused with `403 forbidden` and the revision stays in review |
| `e2000000-0000-4000-8000-000000000003` | teacher@ | Draft | "Moje revizije" with "Predaj na pregled" |
| `e2000000-0000-4000-8000-000000000004` | teacher@ | Published | history: submitted, returned with a reason, submitted again, approved by teacher2 as revision 1 |

Open <http://localhost:5173/access-demo> after login. The seeded history has no Audit records; every decision made in the demo is audited. Tests: `RevisionReviewDemoSeedTests`.

If the API runs outside Development, or with `Revisions:Development:MigrateOnStartup=false`, apply the migrations yourself:

```powershell
dotnet tool restore
$cs = 'Host=127.0.0.1;Port=5432;Database=securitylab;Username=securitylab_bootstrap;Password=<POSTGRES_PASSWORD from .env>'
$env:ConnectionStrings__Laboratories = $cs
dotnet ef database update --project backend/Platform.Laboratories.Infrastructure --context LaboratoriesDbContext
$env:REVISION_SECURITY_MIGRATION_CONNECTION_STRING = $cs
dotnet ef database update --project backend/Platform.Api --context RevisionSecurityDbContext
```

## Audit module – demo data (AUD-01 / AUD-06)

Do steps 1–4 of the LAB setup above first, so the Audit table and database role exist. Then load ten demo events and print a summary:

```
powershell -ExecutionPolicy Bypass -File scripts/audit/demo-audit.ps1
```

Running it again adds nothing. How to show the events as a teacher through the course audit endpoint, and what each account should get: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md), section "Audit demo data".

To check the whole flow automatically, stop a running API (the build needs its files) and run:

```
powershell -ExecutionPolicy Bypass -File scripts/audit/demo-audit-live.ps1
```

It runs the Audit tests, then starts its own API on port 5097 against a temporary database, signs in as the student and the teacher (with MFA), calls the course audit endpoint and checks the audit record of each request. It should end with `Checks: 29, passed: 29, failed: 0` and `S-19 audit demo PASS`. The temporary database is dropped at the end.

## Team 20 — LAB-02/LAB-06 Documentation and Demo

The complete documentation for Team 20's LAB-02 and LAB-06 implementation is available in the following document:

- [Complete Team 20 Documentation — LAB-02 and LAB-06](docs/components/TEAM20-LAB02-LAB06-DOCUMENTATION.md)

The documentation covers the implementation, architecture and DFD diagrams, API endpoints, security mechanisms, tests, team members' contributions, and known limitations.

To prepare the demo environment, run:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/seed-team20-demo.ps1 -VerifyRepeat -CleanUp
```
The `-VerifyRepeat` option checks that running the seed twice does not create duplicate records. The `-CleanUp` option removes the temporary PostgreSQL container after a successful run. Without `-CleanUp`, the container remains available for inspection, and the script prints the command needed to remove it.

The script creates an isolated PostgreSQL container and prepares test data. It does not seed the development database or register fake laboratory completion records.

The database fixtures alone do not create Identity accounts, course memberships, or LAB-04/REV publications. These prerequisites, along with the pending integration with Team 15, are described in the central documentation.

## My assignments and prerequisites – running and demo (ASN-02 / ASN-07, Team 16)

The student page "Moji zadaci" (`/my-assignments`) lists the active assignments of the student's courses (ASN-02). A teacher can require that an assignment is unlocked only after another one is done (ASN-07). The server enforces this in the list and when an attempt starts. Technical overview, architecture and DFD: [docs/components/ASN-02-ASN-07-KT1-KT2.md](docs/components/ASN-02-ASN-07-KT1-KT2.md).

### Setup

1. Follow steps 1–4 of the LAB setup above (`.env`, PostgreSQL, Audit role). Login needs them.
2. Start the API in Development and the frontend as in "Getting started". On start the API loads the development assignments, enrolls `student@example.com` in both development courses and makes `teacher@example.com` their teacher. Nothing else has to be seeded.

Optional settings (environment variables, Development only):

| Setting | Effect |
| --- | --- |
| `AssignmentPrerequisites__UseDatabase=true` | Prerequisites are stored in PostgreSQL (`assignment_prerequisites` schema). The API applies the migration and seeds the development prerequisites on start. Default: in memory. |
| `MyAssignments__UseCourseMembership=true` | The student's courses come from the Team 21 course module and the central memberships instead of the development data. The course module needs its own database (`ConnectionStrings__Team21`). |

In Bash, for example: `AssignmentPrerequisites__UseDatabase=true dotnet run --project backend/Platform.Api --launch-profile Platform.Api`.

### Demo steps

1. Log in as **student@example.com** and open "Moji zadaci". Expected: four assignments from "Osnove informacione bezbednosti" and "Bezbednost veb aplikacija", none from the third course. "SQL injection: napredno" is "Zaključano" with "Prvo uradite: SQL injection: osnove".
2. "Započni pokušaj" on an available assignment starts an attempt. The locked assignment has no button, and a direct `POST /api/assignments/{id}/attempts` for it returns `409 prerequisite_not_met` without creating an attempt.
3. Teacher API: `GET/POST/DELETE /api/courses/{courseId}/assignment-prerequisites` (session cookie and CSRF token of **teacher@example.com**, who must use MFA). A new link locks the assignment in the student's list at once; the same request as a student returns `403`. See [docs/components/ASN-07-teacher-prerequisites-api.md](docs/components/ASN-07-teacher-prerequisites-api.md).
4. The whole flow (teacher sets a prerequisite → student is locked → student passes the required assignment → unlocked) runs automatically in `PrerequisiteFullFlowTests` (T-28, PR #584). The test replaces the session manager, account status reader, CSRF (antiforgery) and the attempt outcome reader (`InMemoryAttemptOutcomeReader`) with test doubles, and prerequisites and attempts use the in-memory Development stores, because ATT/EVAL and Team 15 storage do not exist yet.

Outside Development the list, the start and the teacher API (after the access check) answer `503` without data, because assignments, attempts and their outcomes do not have real storage yet.

### Tests

```
dotnet test backend/Platform.MyAssignments.Tests
dotnet test backend/Platform.AssignmentOverview.Tests
dotnet test backend/Platform.AssignmentPrerequisites.Tests
dotnet test backend/Platform.Tests --filter "FullyQualifiedName~Assignments"
```

Tests with a real PostgreSQL (real login and logout, prerequisite store, migration on an empty database) start their own database through Testcontainers and need Docker. Frontend tests: `npm test` in `frontend/` (`myAssignments.test.tsx`).

### Known limitations

- Assignments, attempts and attempt outcomes are development data in memory: they are lost when the API restarts.
- The attempt and evaluation modules (ATT/EVAL) do not exist, so in Development the outcome of the required assignment is fixed development data.
- Lab titles exist only for the development lab revisions.
- Open security finding R-2 ([final ASN-07 audit](docs/components/ASN-07-final-security-audit.md)): when a dependency of the attempt start throws `InvalidOperationException`, the start answers `409 assignment_unavailable` instead of `503`. No attempt is created. On the ASN-02 / ASN-07 routes any other unhandled exception (database down, timeout) answers `503 service_unavailable` with only the correlation ID, in every environment (R-1 and R-3 fixed).

## Running the checks

These are the same checks that run in CI (`.github/workflows/ci.yml`). Run them before opening a pull request.

```
dotnet build backend/SecurityLab.slnx --configuration Release
dotnet test backend/SecurityLab.slnx --configuration Release --no-build
cd frontend
npm ci
npm run build
```

CI builds and tests the whole backend through the solution file `backend/SecurityLab.slnx`. The first run downloads the NUnit packages, so it needs an internet connection. All tests should pass. To run only the authoring tests, use `dotnet test backend/Platform.Authoring.Tests/Platform.Authoring.Tests.csproj --configuration Release`.

If you add a backend module or a test project, add it to the solution so that CI picks it up: `dotnet sln backend/SecurityLab.slnx add backend/<Project>/<Project>.csproj`.

## Seed: assignment prerequisites (ASN-02 / ASN-07, Team 16)

One command fills the database with the development prerequisites of the "Moji zadaci" page (assignment X can be started only after assignment Y is passed):

```
powershell -ExecutionPolicy Bypass -File scripts/team16/seed.ps1
```

The script needs `.env` and Docker as in step 4 of "Getting started"; it starts the `db` service itself if it is not running. It does not write SQL by hand: it builds the API, starts it once in Development with `AssignmentPrerequisites__UseDatabase=true`, and the API applies the `assignment_prerequisites` migration and seeds the development prerequisites. The script then stops the API and prints the rows from `assignment_prerequisites.prerequisites`. Expected: `Team 16 seed PASS` and two prerequisites. Running it again adds nothing. `-CheckOnly` checks `.env`, Docker, the database and the port without changing anything; `-NoBuild` skips the build. On macOS or Linux run it with PowerShell 7: `pwsh -File scripts/team16/seed.ps1`.

To use these prerequisites in the running API, start it with `AssignmentPrerequisites__UseDatabase=true` (for example `$env:AssignmentPrerequisites__UseDatabase='true'` in PowerShell before `dotnet run`). Without it the API keeps the same development prerequisites in memory. Assignments, enrollments and attempt outcomes have no tables yet; the API loads them from development data on every start.

## ACC-08 Development demo

Prerequisites: .NET 10 SDK, PowerShell 7 (`pwsh`) for the demo script, `curl`
for the Linux/macOS health check, and an available port 5080. Open both
terminals from the repository root and ensure no local environment setup
overrides the values below.

Linux/macOS (Bash, Zsh, or fish):

```sh
env DOTNET_ENVIRONMENT=Development \
    ASPNETCORE_ENVIRONMENT=Development \
    Access__DevelopmentSources=true \
    CourseworkAttempts__Enabled=false \
    dotnet run --no-launch-profile --project backend/Platform.Api/Platform.Api.csproj -- --urls http://localhost:5080
```

Windows (PowerShell 7):

```powershell
$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Access__DevelopmentSources = 'true'
$env:CourseworkAttempts__Enabled = 'false'
dotnet run --no-launch-profile --project backend/Platform.Api/Platform.Api.csproj -- --urls http://localhost:5080
```

In another terminal, run the demo script with PowerShell 7 (`pwsh`), available
on Windows, Linux, and macOS:

Linux/macOS (Bash, Zsh, or fish):

```sh
pwsh -NoProfile -File scripts/acc08-demo.ps1 -BaseUrl http://localhost:5080
```

Windows (PowerShell 7):

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/acc08-demo.ps1 -BaseUrl http://localhost:5080
```

`-ExecutionPolicy Bypass` only affects this `pwsh` process and cannot override
Group Policy. The demo seeds synthetic resources at startup. Its 40 requests
check course roles, student-specific deadlines, attempt limits and archived
resources. [ACC-08 guide](docs/components/ACC-05-ACC-08.md#demonstracija)

## Trying the authoring API

The Development environment identifies the caller from the configuration key `Identity:DevSubjectId`. The account `11111111-1111-1111-1111-111111111111` is listed as an author in `backend/Platform.Api/appsettings.Development.json` (`Authoring:AuthorAccountIds`). In PowerShell:

```
$env:Identity__DevSubjectId = "11111111-1111-1111-1111-111111111111"
cd backend/Platform.Api
dotnet run --urls http://localhost:5080
```

In a second terminal:

```
curl.exe -i http://localhost:5080/api/authoring/templates
curl.exe -i -X POST http://localhost:5080/api/authoring/templates/a1000000-0000-4000-8000-000000000001/drafts
```

The first call lists the templates (`200`), the second creates a draft from one (`201`). Restart with another account id to see `403`, or without the variable to see `401`. Details and the full endpoint contract are in [docs/components/AUT-authoring.md](docs/components/AUT-authoring.md).

## Trying the LAB-03 demo

LAB-03 links each laboratory to a course. The demo uses the Development test identity (`X-Test-User`), which is off by default since PR #468 and only works in Development. Build the tests first: a running API locks its DLLs, so a later build would fail. In PowerShell:

```
dotnet build backend/Laboratories.Tests
$env:Laboratories__UseTestIdentity = "true"
dotnet run --project backend/Platform.Api --launch-profile Platform.Api
```

In a second terminal, from the repository root:

```
./scripts/lab03-demo.ps1
```

The script runs the LAB-03 tests and the live flow against `http://localhost:5080` and should end with `Provera: 17, uspesno: 17, neuspesno: 0` and `LAB-03 demo PASS`. If Windows PowerShell blocks the script, run `powershell -ExecutionPolicy Bypass -File scripts/lab03-demo.ps1`. Steps, expected statuses and where to find the audit records are in [docs/components/LAB-03-KT2-DEMO.md](docs/components/LAB-03-KT2-DEMO.md).

## Troubleshooting

| Problem | What to do |
| --- | --- |
| The login page reports an error, or login does not work | The API or PostgreSQL is not running. Start the API as in step 2 and the database as in step 4, then reload the page. |
| `Address already in use` when starting the API or the frontend | Another program uses port 5080 or 5173. Close it, or stop the earlier run of this project with `Ctrl+C`. |
| `dotnet` reports that the target framework `net10.0` is not found | Your .NET SDK is older than 10. Install .NET SDK 10 and check `dotnet --version`. |
| `npm ci` or `npm run dev` reports an unsupported engine or fails on syntax | Your Node.js is too old. Install Node.js 22.12 or later and check `node --version`. |
| `dotnet test` cannot restore packages | Check your internet connection or proxy, then run the command again. |
| `docker compose` complains about `Define POSTGRES_PASSWORD in local .env` | Create `.env` from `.env.example` as in the optional PostgreSQL step. |

## Repository structure

- `backend/SecurityLab.slnx` — backend solution file used by CI.
- `backend/Platform.Api/` — API entry point.
- `backend/Platform.Identity/` — identity module: entities, `DbContext`s, migrations, and core services (IDN-01, IDN-02, IDN-08). Account creation and OIDC federation: [docs/components/identity/IDN-01-IDN-08.md](docs/components/identity/IDN-01-IDN-08.md).
- `backend/Platform.Identity.Tests/` — NUnit tests for the identity module and the identity part of the API.
- `backend/Platform.Access/` — access control module (ACC-05, ACC-08).
- `backend/Platform.Assignments/` — assignments module: assignment model, attempt limit and individual deadline extension (ASN-04, ASN-06). Its tests are in `backend/Platform.Tests/Assignments/`.
- `backend/Platform.AssignmentPrerequisites/` and `backend/Platform.AssignmentPrerequisites.Tests/` — assignment prerequisites module and its tests (ASN-07).
- `backend/Platform.AssignmentOverview/` and `backend/Platform.AssignmentOverview.Tests/` — the student's assignment list, lock status and the prerequisite check at attempt start (ASN-02, ASN-07). HTTP tests of these routes and of the teacher prerequisite API are in `backend/Platform.MyAssignments.Tests/`.
- `backend/Platform.Audit/` and `backend/Platform.Audit.Tests/` — audit module skeleton and its tests (AUD-01).
- `backend/Platform.Authoring/` — authoring module: laboratory drafts and templates (AUT-01, AUT-06).
- `backend/Platform.Authoring.Tests/` — NUnit tests for the authoring module.
- `backend/Platform.Membership/` and `backend/Platform.Membership.Tests/` — course membership and temporary delegations (ACC-02, ACC-07) and their tests. Seed and check: [docs/components/ACC-02-ACC-07-pokretanje.md](docs/components/ACC-02-ACC-07-pokretanje.md).
- `frontend/` — React application.
- `docs/ARCHITECTURE.md` — conceptual architecture and module boundaries.
- `docs/DATA_FLOW.md` — platform-level data flow example.
- `docs/DEVELOPMENT.md` — development workflow.
- `docs/PROJECT_COMPONENTS.md` — project component assignments.
- `docs/templates/PROJECT_COMPONENT.md` — component documentation template.
- `docs/components/` — documentation of individual project components.

## Contributing

Use short-lived branches and pull requests for changes (for example `feature/AUT-01-AUT-06-lab-drafts`), and mention the requirement IDs from the specification in commits and pull requests. See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for the full workflow. Keep credentials and other secrets out of the repository.

Document each component using the [project component template](docs/templates/PROJECT_COMPONENT.md). In the component's **Evidence of work** section, include run instructions, tests and results, and links to the changed files, commits or pull requests.

See the course specification for the full requirements.

## Team 21 Part 9 — ACC-01 / ACC-06 integration (historical KT1 snapshot)

Part 9 connects Team 21 contracts to the platform without taking over identity, enrollment, content delivery or audit storage. The integrated host uses scoped `SessionCurrentActor` over the existing validated IDN `IIdentityContext`; client identity headers cannot authenticate a caller. ACC-06 services still enforce account, course and group authorization on the server. Negative HTTP tests cover invalid sessions, impersonation attempts, resource isolation and account status changes between requests. Structured application logs use server-generated correlation IDs; they are not central AUD persistence.

ACC-01 is on `main`, and ACC-06 reads course state from it through the real `CourseStateReader`. Account status and course membership still use Development fakes and deny-all defaults elsewhere. KT2 requires a real IDN account status adapter, real ACC-02 membership, real ACC-01 roles, and an agreed central AUD event/persistence integration.

See the [Team 21 setup](docs/team-21/README.md), [integration contracts](docs/team-21/acc-integration/INTEGRATION_PLAN.md), [architecture diagram](docs/team-21/acc-integration/ARCHITECTURE.md), [data flow diagram](docs/team-21/acc-integration/DFD.md) and [KT1 evidence, checks and blockers](docs/team-21/acc-integration/KT1_READINESS.md) for the setup and historical verification details.
