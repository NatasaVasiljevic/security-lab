# Development workflow

1. Update `main` and create a short-lived branch for the component or task.
2. Reference the relevant requirement IDs from the project specification.
3. Implement clear module responsibilities, server-side checks, and validation.
4. Update the component architecture and data flow diagrams.
5. Include a negative test for access boundaries or invalid input where applicable.
6. Open a pull request describing verification and dependencies.
7. Do not rewrite `main`, commit secrets, or remove another team's work without agreement.

Build the initial API with `dotnet build backend/Platform.Api/Platform.Api.csproj`.

## Local identity database

1. Copy `.env.example` to `.env`. The file is git-ignored; put your own passwords there, never in `.env.example`.
2. Start PostgreSQL: `docker compose up -d db`
3. Start the API: `dotnet run --project backend/Platform.Api --urls http://localhost:5080`

In the Development environment the API applies pending identity migrations (`PlatformIdentityDbContext`, login and sessions) when it starts, then seeds the development accounts. The ASP.NET Identity context (`AccountDbContext`, used by the IDN-04 password change) is migrated right after it. If the database is not reachable, the API still starts and logs a warning; start the database and restart the API. Migrations are never applied on startup outside Development.

To apply migrations without starting the API, run `dotnet tool restore` once, then:

`dotnet ef database update --project backend/Platform.Identity --startup-project backend/Platform.Identity --context PlatformIdentityDbContext`

`Platform.Identity` has two contexts, so every `dotnet ef` command needs `--context`. `AccountDbContext` (IDN-04 password change) has no design-time factory and uses `--startup-project backend/Platform.Api`; its migrations are in `Migrations/AccountDb`.

Docker Compose, the API in the Development environment, and `dotnet ef` all read the same `.env` from the repository root. `ConnectionStrings__Identity` is built from the `POSTGRES_*` values, so a password changes in one place. Keep `;` out of `POSTGRES_PASSWORD`, because it ends a value in the connection string. If you change the password after the database was created, the old one stays in the Docker volume until you recreate it with `docker compose down -v`, which deletes the local data.

Precedence: `dotnet user-secrets`, if you still have any, override `.env`. Delete an old value with `dotnet user-secrets remove "ConnectionStrings:Identity" --project backend/Platform.Identity`. A variable set in the real environment also wins over `.env`.

After changing the identity model, add a migration:

`dotnet ef migrations add <Name> --project backend/Platform.Identity --startup-project backend/Platform.Identity --context PlatformIdentityDbContext --output-dir Migrations`

The `Migrations_MatchTheModel` test fails when a model change has no migration. The API starts without a connection string, so the database steps are only needed for work that uses the identity database.

## Local Audit database required by Identity login

Successful login is fail-closed when its mandatory Audit record cannot be persisted. A local API
therefore needs the Audit schema and the restricted runtime role as well as the Identity schema.
The API never runs Audit migrations at startup and must not use the bootstrap account for runtime
writes.

After copying `.env.example` to the ignored `.env`, replace
`AUDIT_RUNTIME_PASSWORD` with at least 32 letters, digits, underscores or hyphens. Then, from the
repository root, restore the pinned EF tool and generate the idempotent Audit migration script:

```powershell
dotnet tool restore
$env:AUDIT_MIGRATION_CONNECTION_STRING = 'Host=127.0.0.1;Port=5432;Database=securitylab'
New-Item -ItemType Directory -Force TestResults | Out-Null
dotnet ef migrations script --idempotent --project backend/Platform.Audit/Platform.Audit.csproj --startup-project backend/Platform.Audit/Platform.Audit.csproj --context AuditDbContext --output TestResults/audit-initial-migration.sql
Remove-Item Env:AUDIT_MIGRATION_CONNECTION_STRING
```

Stop if generation fails. Review the generated SQL, then apply it through the local bootstrap
account and provision the restricted runtime role:

```powershell
Get-Content -Raw TestResults/audit-initial-migration.sql | docker compose --env-file .env exec -T db sh -c 'psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"'
./scripts/audit/bootstrap-runtime.ps1
```

The checked-in `.env.example` builds `ConnectionStrings__Audit` from the ignored runtime password.
Restart the API after provisioning so it reads that setting. A missing or invalid Audit connection
causes successful credential verification to revoke the new session and return the generic
`login_unavailable` response; no usable token is returned. See
[`components/audit/PERSISTENCE.md`](components/audit/PERSISTENCE.md) for the privilege model,
verification tests and production guidance.

## Audit demo data

After the Audit migration and provisioning above, load ten fixed demo events and print a summary:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/audit/demo-audit.ps1
```

The script needs the ignored `.env` and the running `db` service (`docker compose up -d db`). It runs `scripts/audit/seed-dev-events.sql` and `scripts/audit/demo-audit-summary.sql` as the database owner, the same way as the migration. It never uses the API runtime role.

- The seed uses fixed event IDs and correlation IDs `seed-s19-0001` to `seed-s19-0010`. It is idempotent (`ON CONFLICT (id) DO NOTHING`), so running it again adds nothing.
- The rows are inserted directly, not through `IAuditWriter`, so the API validator does not check them. They follow the catalog rules in `AuditEventCatalog` for their event types.
- The rows use the Development accounts from `DevelopmentAccountSeeder` and the two demo courses: `aaaaaaaa-…` from the LAB demo membership in `Program.cs` and `bbbbbbbb-…` (`LaboratoryDemoSeed.SecondDemoCourseId`). Course `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa` has role changes and a denied access, which is the data for the teacher view (`teacher@example.com` teaches it). Course `bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb` has one role change and one denied access, and `teacher@example.com` is not a member of it.
- The two `auth.login` rows (`seed-s19-0001` for `teacher@example.com` and `seed-s19-0009` for `student@example.com`) also appear in the login history of those accounts (IDN-22) as logins on 2026-11-20 without a source address. They are demo data, not real logins.
- All events are on 2026-11-20 (UTC). The course audit query returns the last 7 days when no date is given, so use `from=2026-11-20T00:00:00Z` and `to=2026-11-21T00:00:00Z` to see them.
- Audit history is append-only (trigger `audit_events_append_only` rejects `UPDATE` and `DELETE`), so demo rows cannot be deleted one by one. To start clean, reset the local database with `docker compose down -v`, which deletes all local data.

### Show the events through the course audit endpoint

The endpoint is `GET /api/courses/{courseId}/audit-events` (AUD-06), described in [`components/audit/S14-COURSE-AUDIT-ENDPOINT.md`](components/audit/S14-COURSE-AUDIT-ENDPOINT.md). Start the API and the frontend, log in at <http://localhost:5173/login> and paste the address below into the address bar of the same browser (the session cookie is `SameSite=Strict`, so a link from another site does not send it). The password is `Seed__DevelopmentPassword` from `.env`. A teacher must also set up MFA at the first login.

```text
http://localhost:5173/api/courses/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa/audit-events?from=2026-11-20T00:00:00Z&to=2026-11-21T00:00:00Z
```

| Who | Course | Result |
| --- | --- | --- |
| `teacher@example.com` | `aaaaaaaa-…` | `200` with `seed-s19-0006`, `seed-s19-0003` and `seed-s19-0002`, newest first and without `details` |
| `teacher@example.com` | `bbbbbbbb-…` | `403`, because this account is not a member of the course |
| `student@example.com` | `aaaaaaaa-…` | `403` |
| not logged in | `aaaaaaaa-…` | `401` |

Add `&outcome=denied` or `&correlationId=seed-s19-0003` to get one event. Every `200` also writes an `audit.events.viewed` event, and every `401` or `403` above an `access.denied` event for the requested course. These have the current time, so the teacher sees the ones for course `aaaaaaaa-…` when the address has no `from` and `to`.

### Automated check of the whole flow

```powershell
powershell -ExecutionPolicy Bypass -File scripts/audit/demo-audit-live.ps1
```

It needs the same `.env` and running `db` service, with `Seed__DevelopmentPassword` set and the Audit runtime password created by `bootstrap-runtime.ps1`. Stop a running API first, because the script builds `Platform.Api`. Part 1 runs `CourseAuditRouteHostTests` (S-14) and `CorrelationContextTests` (S-10). Part 2:

1. Stops if user-secrets would send part of the run to another database or change the seed password. It reads only the key names, never the values, from the three user-secrets stores the API uses in Development:
   - `backend/Platform.Identity`: any `ConnectionStrings:*` key or `Seed:DevelopmentPassword`. `Program.cs` adds these user-secrets after the environment variables, so they would override the values the script sets.
   - `backend/Platform.Api` and `backend/Team21.Acc.Infrastructure`: a `ConnectionStrings:*` key that is not in `.env`. The script's environment variables override these stores, but only for the connection strings it sets.

   Remove such values for the run, or move them to `.env` (see "Precedence" above).
2. Creates a temporary database `securitylab_s19_demo_…` in the `db` service and starts the API in Development on `http://127.0.0.1:5097` against it. Every connection string from `.env` (`ConnectionStrings__Identity`, `ConnectionStrings__Audit`, `ConnectionStrings__Membership`, and any other) points to the temporary database for this run. The API migrates it and creates the Development accounts and memberships there. If the API did not migrate the temporary database, the script stops.
3. Grants the Audit runtime role its rights in that database (`bootstrap-runtime.sql`) and loads the ten demo events (`seed-dev-events.sql`).
4. Sends the requests from the table above: without a session, as `student@example.com`, and as `teacher@example.com` (also once before MFA, which gives `401`), including both filters. After the first request it checks that the request's audit record is in the temporary database, and stops before any sign-in if it is not. The teacher sets up MFA in the temporary database. The script reads the key from the enrollment answer and computes the codes itself, as an authenticator app would. The key is not printed or saved. A code is accepted only once, so the script waits up to 30 seconds for the next one.
5. Checks that each request left exactly one audit record with the `X-Correlation-ID` of its response: `access.denied` for the `401` and the `403` answers, and `audit.events.viewed` for each `200`. The teacher also sees the records for course `aaaaaaaa-…` through the endpoint.
6. Stops the API and drops the temporary database. If any step stops the run, the summary still shows which one.

The accounts, the memberships, the MFA key, the demo events and the audit records of the run exist only in the temporary database. The normal local database is not changed, so the teacher's MFA set up in the browser keeps working. The API log is in `TestResults/s19-demo-api.log`. Options: `-SkipTests`, `-SkipLive`, `-NoBuild`, `-Port <number>`, and `-KeepDatabase` to keep the temporary database for inspection (drop it later with `DROP DATABASE <name> WITH (FORCE);`).

## Reset the local identity database

Use the reset script when you want a clean identity schema, for example after testing with throwaway data or when your local schema no longer matches the migrations. It deletes all identity data in your local database and cannot be undone.

Complete steps 1 to 4 above first, then run the script from the repository root:

```powershell
.\scripts\reset-identity-db.ps1
```

Type `reset` in lowercase to confirm. Any other answer cancels the script and changes nothing. To skip the question, add `-Force`:

```powershell
.\scripts\reset-identity-db.ps1 -Force
```

If PowerShell reports that running scripts is disabled, use this command instead. It applies only to this run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\reset-identity-db.ps1
```

The script does the following:

1. Checks that the `db` service from Docker Compose is running.
2. Restores the EF Core tool and builds the identity module. If this fails, nothing is changed.
3. Drops the `identity` schema, including its migration history.
4. Applies all identity migrations again.

Keep the following in mind:

- Only the `identity` schema is changed. Do not use `dotnet ef database drop` for a reset, because it deletes the whole database, including the tables of other teams.
- The schema is dropped in the `db` service, while migrations use `ConnectionStrings__Identity` from `.env`, or your `ConnectionStrings:Identity` user secret if you have one. Keep it pointed at that local database.
- A red `Failed executing DbCommand` message for `__EFMigrationsHistory` is expected. EF Core checks for that table before recreating it. The reset succeeded if the script ends with `Done. Schema 'identity' was recreated from migrations.`
- If migrations fail after the drop, the script reports it and the schema is left incomplete. Fix the problem and run the script again.

## Development accounts (US-09)

In the Development environment the API seeds four accounts in `identity.accounts` when both the identity connection string and seed password are set. All use the reserved `example.com` domain:

| Email | Role | Status |
|---|---|---|
| `admin@example.com` | Administrator | Active |
| `student@example.com` | Student | Active |
| `teacher@example.com` | Teacher | Active |
| `blocked@example.com` | Student | Blocked |

Set `Seed__DevelopmentPassword` in your local, git-ignored `.env` (or user-secrets). Replace the placeholder from `.env.example` locally; never commit the real value. The password is limited to 128 characters and is stored only as a BCrypt hash.

- Seeding is idempotent: missing accounts are added; seed account status and role are reapplied on every start. The seed accounts' password hash is replaced when it is missing or does not match the current seed password.
- Without the identity connection string or seed password, seeding is skipped and the API still starts.
- Seeding never runs outside the Development environment.
- To change the password, change `Seed__DevelopmentPassword` in `.env` and start the API again.


For tests, `TestUsers.Create(accounts, role, status, password)` creates a user in the in-memory account repository. `TestUsers.CreateAsync(context, role, status, password)` saves a user in the identity database used by credential verification and login tests. Without a password either helper creates an account with no hash, which cannot log in.

## MFA for `admin@example.com` and `teacher@example.com` (US-19)

`appsettings.Development.json` lists `Administrator` and `Teacher` in `Identity:Mfa:RequiredForRoles`. These accounts get a `MfaPending` session after login. For an account that already has MFA enrolled, the login page asks for its six-digit authenticator code and completes sign-in only after verification. A required-role account without MFA receives an enrollment-required response, and the login page offers **Set up authenticator**: scan the QR code (or enter the key manually), confirm a code, then enter the next code from the authenticator to finish signing in. This applies to password login; see [IDN-02_LOGIN.md](components/identity/IDN-02_LOGIN.md).

The required-enrollment API flow is `POST /api/auth/mfa/enroll/required`, `POST /api/auth/mfa/enroll/required/confirm`, then `POST /api/auth/mfa/verify` (see `ADR-US-19-mfa-role-policy.md`). It requires the `MfaPending` session cookie returned by login. `student@example.com` is not affected unless MFA is enabled for that account.

To exercise unrelated frontend screens without the required-role MFA policy, you can locally set `Identity:Mfa:RequiredForRoles` to an empty array (`[]`) in `appsettings.Development.json`, or remove any indexed `Identity__Mfa__RequiredForRoles__*` entries from your local `.env` and set `Identity__Mfa__RequiredForRoles=`. Then restart the API. An explicitly empty environment variable is accepted as an empty list; a missing setting outside Development prevents the API from starting. In PowerShell or `cmd`, assigning an empty value removes the environment variable, so use the JSON array setting instead. Do not disable the policy in shared or deployed configuration.

## MFA key ring (IDN-06, US-22)

TOTP secrets are encrypted with an ASP.NET Core Data Protection key ring. In Development you need nothing: without settings the API uses the default local key ring. Every other environment (Staging, Testing, Production) requires `Identity__DataProtection__KeysPath` and `Identity__DataProtection__CertificatePath`, otherwise the API does not start. The variables are listed with empty values in `.env.example`; leave them empty in Development. Setting only one of `KeysPath` and `CertificatePath` stops the start in every environment, Development included: keys in `KeysPath` without a certificate would lie on disk unencrypted.

To run the API outside Development on your machine, make a local-only PFX with an RSA key (XML encryption of the key ring does not work with ECDSA) outside the repository:

```bash
openssl req -x509 -newkey rsa:2048 -nodes -days 365 -subj "/CN=SecurityLab key ring" -keyout keyring.key -out keyring.crt
openssl pkcs12 -export -inkey keyring.key -in keyring.crt -out keyring.pfx
rm keyring.key keyring.crt
```

Then set `Identity__DataProtection__KeysPath` to a directory, `Identity__DataProtection__CertificatePath` to the PFX, and `Identity__DataProtection__CertificatePassword` to the export password as environment variables of the API process. Outside Development the API reads neither `.env` nor user-secrets (`Program.cs` adds both only in Development), so a value there does not reach a Staging or Production start. Never commit the PFX or its password, and keep both outside the repository folder.

The user that runs the API needs read and write rights on `KeysPath`, for example the owner of a Docker volume. Data Protection writes the first key on first use and a new key about every 90 days, so the API checks both rights at start and does not start without them.

- Keep the same PFX for as long as the key directory exists. A different certificate cannot decrypt the existing keys, and every stored TOTP secret becomes unreadable. Certificate rotation is not supported yet, see `docs/components/identity/IDN-02_TOTP_MFA.md`, section "Zamena sertifikata".
- Tests need nothing: `backend/Directory.Build.props` compiles `backend/TestShared/MfaTestKeyRing.cs` into every project whose name ends in `Tests`, and its module initializer sets `Identity__DataProtection__*` once per test process (a temp key folder and a self-signed PFX). Variables you already set are kept.
- Upgrading a `KeysPath` that was used without a certificate: empty it first. A key written without the certificate stops the start, and secrets stored with it have to be enrolled again.
- The `openssl` commands above write `keyring.key` and `keyring.pfx` to the current folder; run them outside the repository. `.gitignore` ignores `*.pfx`, `*.p12` and `*.key` as a second line of defence.

## Session timeouts (US-14)

Every session has an absolute lifetime and an inactivity timeout, both checked on the server clock. A session that is past either one gets `401 session_invalid` on its next request; a session past its inactivity timeout that has not yet reached its absolute lifetime is also revoked. An `MfaPending` session (password accepted, TOTP code not yet given) has its own, shorter inactivity timeout.

| Setting | Environment variable | Default | Meaning |
|---|---|---|---|
| `Session:AbsoluteLifetimeMinutes` | `Session__AbsoluteLifetimeMinutes` | `480` (8 hours) | Lifetime of an `Active` session from login; activity does not extend it. |
| `Session:ActivityTimeoutMinutes` | `Session__ActivityTimeoutMinutes` | `45` | An `Active` session without a request for this long ends. |
| `Session:MfaPendingTimeoutMinutes` | `Session__MfaPendingTimeoutMinutes` | `5` | Lifetime and inactivity timeout of an `MfaPending` session. |

- `appsettings.Development.json` sets the same values as the defaults. Outside Development there is no `Session` section, so the defaults in `Platform.Identity/Options/Sessions/SessionOptions.cs` apply unless the environment variables above are set.
- The API does not start with an invalid combination: every value must be positive, `MfaPendingTimeoutMinutes` must be less than `ActivityTimeoutMinutes`, and `ActivityTimeoutMinutes` must not exceed `AbsoluteLifetimeMinutes` (`SessionOptionsValidator`).
- A changed inactivity timeout applies to existing sessions on their next request, because it is checked at request time. A changed absolute lifetime applies only to new sessions, because `expires_at` is stored at login.
