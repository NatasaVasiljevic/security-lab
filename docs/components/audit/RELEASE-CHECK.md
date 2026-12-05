# Release check from a clean clone

This document is the evidence for story S-21 (release evidence and clean-clone trial). It records one
run of the documented start-up and test steps on a fresh clone of the repository, and a scan of the Git
history for secrets. The run was done by Bogdan Pećanac (`Bogdan00004`). It supports OPS-01 (documented
build and migrations pass in a clean environment) and SEC-02 / ADM-04 (no secrets in the repository or
logs).
The Audit module (AUD-01, AUD-06) is hosted in the shared solution, so the run covers the whole
solution, not only `Platform.Audit`.

## Result

| Check | Result |
|-|-|
| Clone, build (`SecurityLab.slnx`, Release) | 0 errors, 19 warnings |
| Backend tests with PostgreSQL (`scripts/audit/test-postgres.ps1`) | exit code 0; 5296 passed, 0 failed, 246 skipped |
| `Platform.Audit.Tests` | 705 passed, 0 failed, 0 skipped |
| Frontend install, build and tests | build passed; install and tests passed on the second attempt (see "Frontend" for the first) |
| Start-up from `README.md` | database, migrations, development accounts, health check, Audit role and Audit write worked |
| Git history scan | no private keys, tokens, `.env` files or e-mail addresses of public providers found in file contents (commit author metadata not scanned) |

Not done in this run, and open: see "Limits" and "Open items".

## What was checked

| Item | Value |
|-|-|
| Commit | `01e6df692e35718e3aa7e926ef02f45aeec53834` (merge of PR #493 into `main`), committed 2026-12-04 19:37 +01:00 |
| Date of the run | 2026-12-04, evening (Europe/Belgrade) |
| Operating system | Windows 10 Pro 10.0.19045 |
| .NET SDK | 10.0.404 (`dotnet-ef` 10.0.14 from `dotnet-tools.json`) |
| Node.js / npm | v24.14.1 / 11.12.1 (CI uses Node.js 22) |
| Git | 2.53.0.windows.3 |
| Docker | 29.4.0 with Docker Desktop; PostgreSQL image `postgres:17-alpine` |
| PowerShell | 7.7.0, installed for this run (see "Findings") |

The clone was made in an empty folder (`git clone`), separate from any working copy. `git status`
showed a clean tree after the clone.

## Procedure and results

### Build

```powershell
dotnet tool restore
dotnet build backend/SecurityLab.slnx --configuration Release
```

0 errors and 19 warnings in 37 seconds. The last eight warnings shown were `CS0618` (obsolete API) in
the test projects `Platform.Tests` and `Team21.Acc.Tests`.

### Backend tests

```powershell
pwsh -NoProfile -File ./scripts/audit/test-postgres.ps1 -NoBuild
```

The script started a disposable PostgreSQL container, applied the Audit migrations, created the
restricted runtime role and ran all test projects. It finished with exit code 0 and the message
`Audit PostgreSQL fixtures passed`. It also checks that nine required PostgreSQL test classes ran and
passed without skipped tests.

The counts are read from the 18 TRX files that the run wrote, one per test project. Skipped is the total
minus passed minus failed.

| Test project | Passed | Failed | Skipped |
|-|-|-|-|
| `Platform.Audit.Tests` | 705 | 0 | 0 |
| `Platform.Identity.Tests` | 1226 | 0 | 0 |
| `Platform.Tests` | 1020 | 0 | 33 |
| `Team21.Acc.Tests` | 594 | 0 | 81 |
| `Laboratories.Tests` | 526 | 0 | 3 |
| `Platform.Membership.Tests` | 244 | 0 | 0 |
| `Platform.Access.Tests` | 240 | 0 | 0 |
| `Platform.Authoring.Tests` | 133 | 0 | 17 |
| `Platform.Laboratories.IntegrationTests` | 128 | 0 | 0 |
| `Platform.Kt1.Tests` | 86 | 0 | 0 |
| `Platform.Prerequisites.Tests` | 84 | 0 | 5 |
| `Platform.Competencies.Tests` | 76 | 0 | 8 |
| `Platform.Laboratories.Tests` | 70 | 0 | 0 |
| `Platform.RateLimiting.Tests` | 59 | 0 | 0 |
| `Platform.LabLocalization.Tests` | 58 | 0 | 0 |
| `Platform.LabMetadata.Tests` | 27 | 0 | 0 |
| `Platform.Coursework.Tests` | 20 | 0 | 90 |
| `Platform.LaboratoryPersistence.Tests` | 0 | 0 | 9 |
| Total (18 projects) | 5296 | 0 | 246 |

The 246 skipped tests are in eight test projects (`Platform.Coursework.Tests`, `Team21.Acc.Tests`,
`Platform.Tests`, `Platform.Authoring.Tests`, `Platform.LaboratoryPersistence.Tests`,
`Platform.Competencies.Tests`, `Platform.Prerequisites.Tests` and `Laboratories.Tests`). CI has separate
database scripts for several of these modules (`.github/workflows/ci.yml`); this run did not execute them
and did not examine why most of the tests were skipped. The nine tests of
`Platform.LaboratoryPersistence.Tests` are skipped by the test code when `ConnectionStrings__Authoring` is
not set; this run did not set it, and `ci.yml` has no step that does. `Platform.Audit.Tests` has no
skipped tests.

### Frontend

```powershell
cd frontend
npm ci --no-audit --no-fund
npm run build
npm test
```

- First `npm ci` failed with file access errors on Windows (`EPERM` while removing folders in
  `node_modules`, and `UNKNOWN: open` in the npm cache). The cause was not determined. The second
  `npm ci` finished without errors.
- `npm run build` passed (135 modules transformed).
- First `npm test`: 800 of 801 tests passed. The failing test compared the rendered QR code in
  `MfaEnrollmentPage.test.tsx`. The second run passed all 801 tests (60 files). The cause of the first
  failure was not determined.

### Start-up from `README.md`

The steps follow the README (database, API, Audit role, frontend). Only the local `.env` was created from
`.env.example`; `git check-ignore` confirmed that `.env` is ignored by Git. The Compose project got its own
name (`COMPOSE_PROJECT_NAME`), so the run could not reuse a database of another working copy with the same
folder name.

| Step | Result |
|-|-|
| `docker compose up -d db` | container `healthy` |
| `dotnet run --urls http://localhost:5080` (Development) | Identity migrations applied from an empty database, 4 development accounts created, demo laboratory ready, listening on port 5080 |
| `GET /api/health` | `200 OK`, `{"status":"ok", ...}` |
| `scripts/audit/bootstrap-runtime.ps1` | `Audit runtime role configured; credentials remain in the ignored local .env.` |
| API restarted | no migration to apply, no account added, demo laboratory ready |
| Database | schema `audit` with `audit_events` and `__EFMigrationsHistory` exists; 0 events before the first request |
| `npm run dev` and login with a wrong password | the page showed `Incorrect email or password.` |
| `audit.audit_events` after that | `auth.login` / `Failure` / `Anonymous`: 1; `access.denied` / `Denied` / `Anonymous`: 2 |
| `docker compose down -v` | container, volume and network removed |

The start-up logs of both API starts were checked: they contain neither the development password nor
password hashes, and SQL parameters are shown as `?`. The first `fail:` line of the first start is the
EF Core query for the migration history table before that table exists.

### Git history scan

The scan went through all 1181 non-merge commits reachable from `01e6df69` and looked at every added line.
Patterns: private key blocks, AWS access keys, GitHub and Slack tokens, JWT-like strings,
`Authorization: Bearer` values, password and secret assignments, e-mail addresses of public mail providers
and of `uns.ac.rs`. All 2267 file names ever added were checked for key, certificate, dump and `.env` types.
The author and committer e-mail addresses in the commit metadata were not scanned.

| Finding | Result |
|-|-|
| Private keys, AWS keys, GitHub or Slack tokens, JWT strings, Bearer headers | none |
| E-mail addresses of public providers or `uns.ac.rs` in file contents | none |
| Committed `.env` or key files | none; only `.env.example` files with placeholders (23 paths over the whole history, 2 at `01e6df69`: `.env.example` and `frontend/.env.example`). `.gitignore` covers `.env` and `.env.*` |
| Password and secret assignments in test code | about 260 lines; synthetic values, random values created at run time, or marker strings used to test that secrets do not leak |
| The same pattern outside test code | 10 lines; reading a value from configuration, random generation in `bootstrap-runtime.ps1`, and local placeholders in documents (for example a throwaway local container password) |

## Findings

- `README.md` lists .NET, Node.js, Git and Docker, but not PowerShell 7.4 or newer. The test script above
  (`#requires -Version 7.4`, also used by CI) needs it. Starting the system as described in the README
  works with Windows PowerShell.
- A clone in a folder with the same name as another working copy gets the same Docker Compose project
  name, and so the same database volume. Set `COMPOSE_PROJECT_NAME` for a clean run.
- The frontend server printed `http://127.0.0.1:5173/`; the run used that address, not `localhost`.

## Limits

- The scan is a pattern search over added lines, not a dedicated secret scanner. It covers `main` only,
  not other branches, and not the logs of other runs.
- Author and committer e-mail addresses in the commit metadata were not scanned. The history contains
  such addresses, among them addresses of public mail providers.
- The other CI jobs (coursework, competencies, prerequisites, metadata, LabVisibility and Team21 database
  scripts, the live demonstrations) were not run here. The result of GitHub Actions for this commit is
  not part of this document.
- One run on one Windows machine. Linux and macOS were not tried.
- `main` moved on after this commit. The result applies to `01e6df69` only.

## Additional check: S-19 demo and a local `.env` (2026-12-05)

Member 4 (Konstantin Ristivojević, `cvetko1e`) repeated the README start-up on `main` at `a535bc43`
(merge of PR #575), in a separate working copy with its own Compose project, on Windows 10 with .NET SDK
10.0.403, Docker 28.5.1 and Windows PowerShell 5.1. Member 1 agreed that this section is added here.

| Step | Result |
|-|-|
| `.env` from `.env.example`, `docker compose up -d db` | `.env` ignored by Git (`git check-ignore`); container `healthy` |
| API in Development, `GET /api/health` | migrations applied from an empty database, demo laboratory ready, `{"status":"ok", ...}` |
| `scripts/audit/bootstrap-runtime.ps1` | `Audit runtime role configured; credentials remain in the ignored local .env.` |
| `scripts/audit/demo-audit.ps1`, first run | `INSERT 0 10`; the summary lists six event type and outcome groups |
| `scripts/audit/demo-audit.ps1`, second run | `INSERT 0 0`: running it again adds nothing |
| `scripts/audit/demo-audit-live.ps1` (S-19, PR #538) | `Checks: 29, passed: 29, failed: 0` and `S-19 audit demo PASS` |
| `docker compose down -v` | container, volume and network removed |

The live demo covers the whole AUD-01 to AUD-06 flow: the route and correlation tests (37 and 18 passed),
401 without a session, 403 for the student, a refusal for the teacher before MFA, exactly the three demo
events of course `aaaa` after MFA without `details`, the `outcome` and `correlationId` filters, 403 for
course `bbbb`, and an `access.denied` or `audit.events.viewed` record with the response correlation ID for
every request.

The whole solution was then tested against a disposable PostgreSQL container, with the same environment
variables as `scripts/audit/test-postgres.ps1` (Bash runner, because PowerShell 7 was not installed):
18 TRX files, 7490 tests, 7210 passed, 11 failed, 269 skipped. `Platform.Audit.Tests` had 841 passed, 0
failed and 2 skipped. The two skipped tests are `AuditBackupRestoreTests`, which need
`AUDIT_TEST_CONTAINER_ID`; the runner did not set it at first. With it, on `main` at `c9c47dba`, both
passed.

### Finding: a local `.env` changes the results of other modules' tests

All 11 failures came from the `.env` that README step 4 tells the developer to create:

| Test project | Failed | Tests |
|-|-|-|
| `Laboratories.Tests` | 3 | `LaboratorySearchHttpTests` (2), `LaboratoriesHttpTests` (1) |
| `Platform.Prerequisites.Tests` | 3 | `LabAccessHttpTests` |
| `Platform.Identity.Tests` | 4 | `PasswordResetTokenIssuerIntegrationTests` |
| `Platform.Access.Tests` | 1 | `Acc08RealAttemptHttpRouteTests.ACC08_RealAttemptAnswer_ForeignDenialPersistsWithoutSuccessOrWrite` |

The same five test classes were run twice against a fresh test database: with `.env` in the repository
root, the same 11 tests failed; without it, all 139 passed. CI has no `.env`, so it does not see this.

In Development, `Program.cs` adds the values of `.env` to the configuration (`AddLocalEnvFile` from
`Platform.Identity`) after the settings that a test passes with `UseSetting`, so the values from `.env`
win. The test host then uses the local development database instead of the test database. For example,
the ACC-08 test sets `ConnectionStrings:Audit` to its own database, the denial is stored in the database
named in `.env`, and the test does not find it. No Audit test failed: `Platform.Audit.Tests` passed with
`.env` present.

Until the owners of these tests or of `AddLocalEnvFile` change this, run the tests without a `.env` in the
repository root (rename it for the test run), or in a separate clone. Starting the API and the demo
scripts need the `.env`.

## Open items

- The regression tests and evidence for T01 to T13 were in PR #221; it was merged on 2026-12-04
  (`91cb7df3`), after `01e6df69`.
- S-19 (PR #538, merged on 2026-12-05) added `scripts/audit/demo-audit.ps1` and
  `scripts/audit/demo-audit-live.ps1`, which demonstrate reading Audit events (see the section above).
- The release check is repeated on the final `main` before the last commit, by Bogdan Pećanac, and the
  result is added here.
- `AUD-01-AUD-06.md` and `DECISIONS.md` still list this check as planned or not started. They are updated
  after this document is merged.

## Schedule

From the course notice for the early exam term (read on 2026-12-04): the project defense is on 2026-12-07,
starting at 10:15, in NTP222; the team slot in the published schedule is 14:15. The last commit is allowed
until 2026-12-06 12:00, after which the repository is read-only.

## Individual contribution

Per-member tables (stories, pull requests, files, tests and what each part demonstrates) are in
[AUD-01-AUD-06.md](../AUD-01-AUD-06.md), section "Individual contribution". Pull requests merged into
`main` after `698f6440` (the commit that table was checked against) that change Audit code, tests or
documents, with the Audit team member as author, checked in Git on 2026-12-04. #450 reached `main`
through another branch, not as a merge of its own:

| Pull request | GitHub user | Topic |
|-|-|-|
| #354 | `Bogdan00004` | composition without exceptions |
| #361 | `mladenkovacevic901` | writer validation with results |
| #383 | `jevt1c` | second checkpoint update of the component document |
| #427 | `Kikiriki007` | correlation without exceptions |
| #433 | `VelikiVojvoda` | session subject for the course audit route |
| #182 | `VelikiVojvoda` | course audit endpoint |
| #492 | `cvetko1e` (commits as `kiksaros`) | course query with results |
| #493 | `cvetko1e` (commits as `kiksaros`) | agreement with Team 21 |
| #450 | `Bojan763` | authorization in the course query path and `audit.events.viewed` (S-15, commit `61c6b9a6`); merged into the ACC-07 branch, on `main` with #441 |
