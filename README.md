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
- `backend/Platform.Audit/` and `backend/Platform.Audit.Tests/` — audit module skeleton and its tests (AUD-01).
- `backend/Platform.Authoring/` — authoring module: laboratory drafts and templates (AUT-01, AUT-06).
- `backend/Platform.Authoring.Tests/` — NUnit tests for the authoring module.
- `frontend/` — React application.
- `docs/ARCHITECTURE.md` — conceptual architecture and module boundaries.
- `docs/DATA_FLOW.md` — platform-level data flow example.
- `docs/DEVELOPMENT.md` — development workflow.
- `docs/PROJECT_COMPONENTS.md` — project component assignments.
- `docs/templates/PROJECT_COMPONENT.md` — component documentation template.
- `docs/components/` — documentation of individual project components.

## Contributing

Use short-lived branches and pull requests for changes (for example `feature/AUT-01-AUT-06-lab-drafts`), and mention the requirement IDs from the specification in commits and pull requests. See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for the full workflow. Keep credentials and other secrets out of the repository.

See the course specification for the full requirements.

## ACC-04 and ADM-08 KT1 implementation

The started coursework component adds concrete attempt ownership checks and course-scoped administrative delegation through the existing shared `Platform.Access` contract. It includes read/update of an own draft, version checks, two isolated courses, limited delegation/revocation, metadata-only audit, automated negative tests and a React demonstration.

Start the synthetic API with `dotnet run --project backend/Platform.Api/Platform.Api.csproj --launch-profile AccessKt1`, then run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/kt1-demo.ps1` in a second terminal. The frontend starts with the existing commands above. Docker is not needed for this in-memory demonstration.

Build/test: `dotnet test backend/SecurityLab.slnx --configuration Release`. The existing backend/frontend CI jobs are retained; the backend job additionally runs the KT1 tests and live demo and uploads their results. A new remote run must still be confirmed after pushing.

See [the KT1 checklist](docs/components/coursework/KT1.md), [startup and demonstration](docs/components/coursework/DEMO.md), [architecture and DFD diagrams](docs/components/coursework/diagrams), [domain/access matrix](docs/components/coursework/DOMAIN_MODEL.md), [threat model](docs/components/coursework/THREAT_MODEL.md), [provider contracts](docs/components/coursework/CONTRACTS.md), [backlog](docs/components/coursework/BACKLOG.md) and [actual local validation](docs/components/coursework/VALIDATION.md) and [external closure steps](docs/components/coursework/CLOSURE.md).

The synthetic login is enabled only in Development with `Kt1Demo:Enabled=true`; no production authentication, persistent database or actual external contract acceptance is claimed. Other teams' shared components are preserved.

## ACC-04 and ADM-08 KT2 work in progress

ADM-08 has a PostgreSQL adapter with transactional producer audit and a real-session
API at `/api/course-administration/{courseId}`. Enable it explicitly with
`CourseworkAdministration:Enabled=true` and configure the Identity/administration
and Team21 catalog connections. It consumes the existing Identity login/session and shared Access
contracts. The existing KT1 React screen remains its separate simulator.

Run the isolated database and real-session HTTP checks with Docker Desktop running:
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/test-coursework-postgres.ps1`.
Add `-Demonstrate` to display the full login/delegation/update/revocation lifecycle.
Operator migration and local HTTPS startup are documented in
[KT2 scope, setup and remaining work](docs/components/coursework/KT2.md).
See [the actual verification](docs/components/coursework/KT2-VALIDATION.md) and
[current ADM-08 architecture/DFD](docs/components/coursework/diagrams/README.md).
The operator can bootstrap the first root against existing active Identity and ACC-01
records. Runtime requests re-read the catalog, so archived/deleted/unavailable courses
deny access. An explicit relay sends supported delegation/denial events to the real
central Audit writer with retry-safe IDs and separate receipts; unmapped settings/root
bootstrap/read events remain durable locally.

ACC-04 now has a separately enabled real-session API at `/api/resource-attempts/{id}`
(owner read), `/{id}/review` (course-teacher review), and `/{id}/answer` (draft update),
a fixed-origin HTTPS ATT adapter and a bridge to the published shared membership
reader. **The actual ATT read/CAS provider and ACC-02 persistence are not on this main
revision.** Positive ACC-04 integration tests therefore use explicitly named ATT and
membership contract doubles, never production fallbacks. Without a real membership
provider, access is denied. The ATT v1 proposal still needs the neighboring team's
acceptance and implementation before this is a complete ACC-04 product integration.


### Repeatable ADM-08 live HTTPS demonstration

With .NET 10, PowerShell and Docker Desktop running, execute
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/demo-coursework-live.ps1`.
It creates disposable real PostgreSQL provider state, invokes the actual operator,
starts the actual API in Production on pinned loopback HTTPS, demonstrates two-course
administration/restart/same-cookie revocation/Audit delivery, and removes its own
state. JSON evidence is written under `TestResults/coursework-live-<run>/` with HTTP,
TLS and state checks separately identified. No provider credential or cookie is
written to that evidence. This is the ADM flow; missing ATT/membership integration
is not replaced by an invented production provider. See the current [KT2 scope and
run guide](docs/components/coursework/KT2.md) and actual validation record.

PR #199 is already merged. The current continuation starts from updated main on a
new branch and includes the previously unpublished KT2 provider-consumer additions.
