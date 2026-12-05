# Data flow diagram: IDN-02 Secure login and logout, IDN-06 MFA

**Team:** 1 (IDN-02 + IDN-06)

**Student:** Nikola Jovanović / PR3-2023 (story US-10, reviewed by the whole team)

**Specification requirements:** IDN-02, IDN-06 (primary), SEC-02, SEC-03, SEC-04, AUD-01, AUD-03, AUD-04, ACC-05, UC-05. Depends on IDN-03 (account status), IDN-05 (attempt limiting) and AUD (audit).

## Responsibilities and boundaries

- Processes and user scenarios:
  - A user logs in with e-mail and password and receives a server-side session in `identity.sessions` (IDN-02, implemented).
  - Every protected request is checked against the session store by `SessionCheckMiddleware`; logout and revocation take effect on the next request (IDN-02, UC-05, implemented).
  - On each validation, US-32 also checks the current role/MFA policy for `Active` sessions. If the role requires MFA but the account has none enabled, the session is revoked and an `auth.session.revoked` event is written; `MfaPending` sessions are not revoked by this policy.
  - A user with MFA enabled receives a `MfaPending` session first, replaced by a new `Active` session with a new token only after a valid TOTP code (IDN-11), and enrolls an authenticator by QR code from an `Active` session (IDN-06, US-17 and US-18, implemented). A role listed in `Identity:Mfa:RequiredForRoles` (US-19, implemented) gets a `MfaPending` session at login even without MFA, enrolls through the required-role enrollment routes, then verifies a code to become `Active`.
  - In Development only, the API applies the identity migrations and seeds four known accounts (US-09, implemented).
  - Every state-changing request that carries the session cookie, and every login, must carry a valid CSRF token (US-15, SEC-03, implemented).
- Contracts with other modules:
  - Provided: `IIdentityContext` (implemented by `SessionIdentityContext`), `ISessionManager` (implemented by `SessionManager`), `IMfaPolicy` (implemented by `RoleMfaPolicy`, US-19).
  - Used: the Audit module contract (AUD-01) through `IdentityAuditProducer` (`ITrustedAuditWriter`, `ITransactionalAuditWriter`), account status from IDN-03, per-account lockout from IDN-05 (inside `CredentialVerifier`), ACC-05 actions for every endpoint.
- Implementation status: see [Implementation status](#implementation-status). P1 to P8 are implemented.

This file documents the data flows and contracts. The layered component architecture and session-state diagram are in [IDN-02_IDN-06_ARCHITECTURE.md](./IDN-02_IDN-06_ARCHITECTURE.md).

## Data flow diagram

```mermaid
flowchart LR
  E1["E1 User - browser, React SPA"]
  E2["E2 Authenticator app - user's phone"]
  E4["E4 Developer - local .env or user-secrets"]
  E5["E5 IDN-05 HTTP rate limiter"]

  subgraph APP["Application zone: server enforces every check - TB1 is its outer edge"]
    subgraph IDM["Identity module - IDN-02 and IDN-06 - TB3"]
      P1(("1 Login"))
      P2(("2 MFA verify"))
      P5(("5 MFA enroll"))
      P8(("8 Required-role MFA enrollment"))
      P3(("3 Session check"))
      P4(("4 Logout and revoke"))
      P6(("6 Dev migrate and seed - Development only - TB4"))
      P7(("7 CSRF token and check"))
    end
    OM["E3 Other modules: IDN-03 status change, IDN-01 registration - in-process, via contracts"]
  end

  subgraph DATA["Data zone: PostgreSQL, protected key files, memory and log - TB2 is its outer edge"]
    D1[("D1 identity.accounts: email, status, role, password_hash, failed_login_count, lockout_end")]
    D2[("D2 identity.sessions: token_hash, auth_level, expiry, revoked_at")]
    D3[("D3 audit.audit_events - Audit module (AUD-01)")]
    D6[("D6 identity.mfa_credentials: protected TOTP secret, pending enrollment, last step, MFA attempts, MFA lockout")]
    D7[("D7 Data Protection key ring: Identity:DataProtection:KeysPath, encrypted with certificate at Identity:DataProtection:CertificatePath")]
  end

  E1 <-->|"F1 email, password / session cookie or generic error"| P1
  E1 <-->|"F2 TOTP code / new Active cookie or error"| P2
  E1 <-->|"F3 enroll request with current password / otpauth URI once, confirm code"| P5
  E1 <-->|"F24 required-role enroll or confirm / URI once or result"| P8
  E1 <-->|"F4 every protected request with cookie / 401 or result"| P3
  E1 <-->|"F5 logout request / 204, cookie cleared"| P4
  E1 <-->|"F21 token request / two CSRF cookies and token; X-CSRF-TOKEN on every state-changing request"| P7
  P7 -->|"F22 only requests with a valid token, or exempt"| P1
  P7 -->|"F22"| P3
  P7 -->|"F22"| P2
  P7 -->|"F22"| P5
  P7 -->|"F22"| P8
  E1 -.-|"F14 QR scan and typed code, out-of-band"| E2
  E1 <-->|"F31 over per-client MFA quota: 429"| E5
  E5 -.->|"F31 applies before this handler"| P2
  E5 -.->|"F31 applies to confirmation"| P5
  E5 -.->|"F31 applies to confirmation"| P8

  P1 <-->|"F6 reserve attempt atomically, read hash and status, write failed_login_count and lockout_end, reset on success - no password sent, hash stays in P1"| D1
  P1 -->|"F23 read mfa_enabled"| D6
  P8 -->|"F25 read account role and apply required-role policy"| D1
  P2 <-->|"F7 read TOTP secret and lockout, consume step, count failures"| D6
  P5 <-->|"F8 read MFA state, write pending secret, enable on confirmation"| D6
  P8 <-->|"F8 read MFA state, write pending secret, enable on confirmation"| D6

  P1 -->|"F9 create session"| D2
  P2 -->|"F10 replace with a new Active session or revoke"| D2
  P8 <-->|"F26 validate and lock the MfaPending session"| D2
  P3 <-->|"F11 lookup by token hash, update last activity"| D2
  P3 <-->|"F27 read account status, role and MFA state"| D1
  P3 <-->|"F27 read MFA enabled state"| D6
  P3 -->|"F28 revoke policy-invalid Active session"| D2
  P3 -->|"F29 auth.session.revoked audit event"| D3
  P4 <-->|"F12 revoke by token, revoke all, revoke one, list"| D2
  P2 & P5 & P8 & P7 <-->|"F30 Data Protection protect/unprotect"| D7

  P1 & P2 & P4 & P5 & P8 -->|"F13 audit event, no secrets"| D3

  P3 -->|"F15 IIdentityContext: UserId, Level"| OM
  OM -->|"F16 ISessionManager: revoke all, revoke one, list"| P4

  E4 -->|"F17 connection string, seed password"| P6
  P6 -->|"F18 apply migrations, upsert 4 dev accounts"| D1

  OM <-->|"F19 lock account, write status, revoke sessions, write Audit record - one transaction"| D1
  OM -->|"F19 revoke all sessions"| D2
  OM -->|"F19 account.status.changed"| D3
  OM -->|"F20 create account"| D1

  classDef planned stroke-dasharray: 5 3,fill:#f5f5f5,color:#000;
  classDef stub fill:#fff3cd,color:#000;
  classDef implemented fill:#d4edda,color:#000;
  classDef neighbour fill:#e2e3f3,color:#000;
  class P1,P2,P3,P4,P5,P6,P7,P8,D1,D2,D6,D7 implemented;
  class OM,D3,E5 neighbour;
```

Legend: circle = process, rectangle = external actor or module, cylinder = data store, double-headed arrow = request and response of one named flow, dotted line = out-of-band channel or planned flow. Dashed grey = planned, not implemented yet. Green = implemented. Blue-grey = owned by another module, shown because it touches our data or contracts (D3 is owned by the Audit module).

## Elements

### External actors

| ID | Actor | Notes |
|-|-|-|
| E1 | User (browser) | Student, teacher or administrator, using the React SPA (`frontend/src/auth/authApi.ts`). Untrusted input. Mandatory MFA is determined by `Identity:Mfa:RequiredForRoles` (US-19). |
| E2 | Authenticator app | On the user's phone. Receives the TOTP secret from the QR code, shows a 6-digit code. Outside our control. Used by IDN-06 (US-17, US-18). |
| E3 | Other modules | In-process consumers: IDN-03 `ChangeAccountStatus` and `AdminAccountsController`, IDN-01 `AccountEndpoints` and `AccountRegistrationService`. They should use only our contracts. |
| E4 | Developer | Provides `ConnectionStrings__Identity` and `Seed__DevelopmentPassword` through the git-ignored `.env` or user-secrets. Exists only in Development. |
| E5 | IDN-05 HTTP rate limiter | Per-client `identity-mfa-verify` policy at the API boundary, applied to MFA verification and the two enrollment-confirmation routes. Owned by IDN-05, not an Identity process. Over-quota requests receive `429` before reaching the MFA service. |

### Processes

| ID | Process | Entry point | Status |
|-|-|-|-|
| P1 | Login | `POST /api/auth/login` (`AuthController.Login` -> `LoginService`) | implemented, see [`IDN-02_LOGIN.md`](./IDN-02_LOGIN.md) |
| P2 | MFA verify | `POST /api/auth/mfa/verify` (`AuthController.MfaVerify` -> `MfaService.VerifyAsync`, ACC-05 action `identity.mfa.verify`) | implemented (US-18), see [`IDN-02_TOTP_MFA.md`](./IDN-02_TOTP_MFA.md) |
| P5 | MFA enroll | `POST /api/auth/mfa/enroll` and `.../enroll/confirm` (`MfaService.EnrollAsync`, `ConfirmEnrollAsync`, ACC-05 actions `identity.mfa.enroll`, `identity.mfa.enroll.confirm`) | implemented (US-17), see [`IDN-02_TOTP_MFA.md`](./IDN-02_TOTP_MFA.md) |
| P8 | Required-role MFA enrollment | `POST /api/auth/mfa/enroll/required` and `.../required/confirm` (`MfaService.EnrollRequiredAsync`, `ConfirmEnrollRequiredAsync`); only a valid `MfaPending` session for a role requiring MFA and an account without MFA is accepted | implemented (US-19), see [`IDN-02_TOTP_MFA.md`](./IDN-02_TOTP_MFA.md) |
| P3 | Session check | `SessionCheckMiddleware` on every non-anonymous endpoint; `SessionManager.ValidateAsync` validates session/account status and enforces US-32 for `Active` sessions | implemented; see F11 and F27-F29 |
| P4 | Logout and revoke | `POST /api/auth/logout` (`LogoutService`), `ISessionManager.RevokeAllForUser`, `RevokeSession`, `ListForUser` (`SessionManager`) | logout implemented, see [`IDN-02_LOGOUT.md`](./IDN-02_LOGOUT.md). Revoke all, revoke one and list are implemented; IDN-07 exposes list and revoke one as `GET /api/auth/sessions` and `DELETE /api/auth/sessions/{handle}` |
| P6 | Dev migrate and seed | `DevelopmentDatabase.ApplyIdentityMigrationsAsync`, `DevelopmentAccountSeeder.SeedDevelopmentAccountsAsync` at API startup | implemented, Development only, see [`DEVELOPMENT.md`](../../DEVELOPMENT.md) |
| P7 | CSRF token and check | `GET /api/auth/csrf` (`AuthController.Csrf`), `CsrfProtectionMiddleware` right after routing, before every session check, Access and rate limiting | implemented, see [`IDN-02_CSRF.md`](./IDN-02_CSRF.md) |

Process numbers follow the team work plan (P5 is listed after P2 only for layout).

### Data stores

| ID | Store | Content | Status |
|-|-|-|-|
| D1 | `identity.accounts` (`PlatformIdentityDbContext`, entity `UserAccount`) | `id`, `email` (unique, lower-case), `status` (`Active`, `Blocked`, `Archived`), `role` (`Student`, `Teacher`, `Administrator`), `password_hash` (BCrypt, nullable), `failed_login_count`, `lockout_end` (IDN-05). MFA data is in D6, not here | implemented. Read and written by login (F6, `EfCredentialStore`, the writes touch only `failed_login_count` and `lockout_end`), written by the seeder (P6) and IDN-01 registration (F20). Migrations `InitialIdentity`, `AddAccountPasswordHash`, `AddAccountRole`, `AddAccountLockout` |
| D2 | `identity.sessions` (entity `Session`) | `id`, `user_id` (FK to D1, cascade), `token_hash` (SHA-256, unique, never the token), `session_handle` (public, unique), `auth_level` (`MfaPending` or `Active`), `created_at`, `expires_at`, `last_activity_at`, `revoked_at` (concurrency token). Revoked/expired are lifecycle outcomes, not `AuthLevel` values | implemented (migration `AddSessions`), accessed through `ISessionStore` and `SessionManager` |
| D3 | `audit.audit_events` (Audit module, AUD-01) | event type, outcome, actor kind and id, resource, correlation ID, server UTC time, `reasonCode` and other catalog details | Login, logout and MFA refusals: `IdentityAuditProducer` through `ITrustedAuditWriter`. MFA enabled and MFA verified: `ITransactionalAuditWriter` in the same transaction as D6 and D2. US-32 writes `auth.session.revoked` with service actor, account resource and `revocationCause=mfa_policy` after persisting the session revocation; no session identifier is recorded. IDN-03 status changes and IDN-05 unlock: `ITransactionalAuditWriter`, in the same transaction as D1 and D2 |
| D4 | (removed) | `InMemoryAccountRepository` no longer exists | IDN-03 writes to D1 |
| D6 | `identity.mfa_credentials` (entity `MfaCredentials`) | `user_id` (PK, FK to D1, cascade), `mfa_enabled`, `totp_secret_ciphertext` and `totp_secret_key_version` (Data Protection), `pending_totp_secret_ciphertext`, `pending_totp_secret_key_version`, `pending_enrollment_expires_at`, `last_totp_time_step`, `mfa_failed_attempts`, `mfa_locked_until` | implemented (US-17, US-18), accessed through `IMfaCredentialsStore` (`EfMfaCredentialsStore`) |
| D7 | Protected local filesystem (`Identity:DataProtection:KeysPath`) | ASP.NET Core Data Protection key ring, encrypted at rest with the certificate at `Identity:DataProtection:CertificatePath`; outside the repository and backed up with the database | implemented (US-22); used by MFA secret protection and antiforgery |

## Data flows

| Flow | Direction | Data | Endpoint or contract | Store / table | Status |
|-|-|-|-|-|-|
| F1 | E1 <-> P1 | E-mail and password in, with `X-CSRF-TOKEN` (US-15, `403 csrf_invalid` without it). Session cookie `SecurityLab.Session` (`HttpOnly`, `Secure`, `SameSite=Strict`) and `{ userId, mfaRequired, mfaEnrollmentRequired }` (`mfaRequired` is true for a `MfaPending` session; `mfaEnrollmentRequired` is true when the role requires enrollment), and a CSRF token for the new session (F21), or one generic `401 invalid_credentials`. `400 invalid_request`, `503 login_unavailable`. The token is never in the body. `Cache-Control: no-store`. IDN-11 (Team 09): a session cookie sent with a successful login is revoked and audited as `session.rotated` (trigger `login`, no token or handle) before the new cookie is written; if that record cannot be written, the new session is revoked too and the answer is `503 login_unavailable` | `POST /api/auth/login`, `IPreviousSessionRetirement` | none | implemented |
| F2 | E1 <-> P2 | 6-digit TOTP code in, requires a `MfaPending` cookie and its `X-CSRF-TOKEN` (F22). `200` (a new cookie with the token of a new `Active` session; the `MfaPending` cookie is rejected afterwards, and a CSRF token for the new session (F21); the token of the `MfaPending` session gets `403 csrf_invalid` afterwards), one generic `401 invalid_mfa` (wrong, replayed or expired code, locked second factor, invalid session), `400 invalid_request`, `429` when the IDN-05 per-client quota is exceeded (F31), `503 mfa_unavailable`. `Cache-Control: no-store` | `POST /api/auth/mfa/verify` | none | implemented |
| F3 | E1 <-> P5 | Enroll request from an `Active` session with the current password (step-up, #252; checked through `ICredentialVerifier`, charged to the IDN-05 lockout, never logged or returned). `otpauth://` URI shown once. Confirmation code. `409` when MFA is already enabled or an enrollment is pending; `429` on the confirmation route when the IDN-05 per-client quota is exceeded (F31). The enrollment-start route is not covered by this policy. IDN-11 / IDN-18 (Team 09): a successful confirmation rotates the session (trigger `reauth_for_sensitive_change`) in the same transaction as MFA and its audit record: `200` with a new session cookie and a CSRF token for it, the old cookie gets `401` afterwards; if the rotation is refused (for example its audit record is not written), everything is rolled back, MFA stays off, the old cookie stays valid and the answer is `503 mfa_unavailable` | `POST /api/auth/mfa/enroll`, `.../enroll/confirm`, `ISensitiveChangeSessionRotation` | none | implemented |
| F4 | E1 <-> P3 | Cookie on every request. `401` without reason, or the normal response. Endpoints with `[AllowAnonymous]` skip the check. A state-changing request also needs `X-CSRF-TOKEN` (F21, F22), `SameSite=Strict` is a second layer | any protected endpoint, e.g. `GET /api/auth/me`, `PUT /api/admin/accounts/{id}/status`, `POST /api/admin/accounts` | none | implemented |
| F5 | E1 <-> P4 | Logout request with the cookie. `204` and the cleared cookie. Always the same answer. No CSRF token needed (documented exception, US-15) | `POST /api/auth/logout` (`[AllowAnonymous]`) | none | implemented |
| F6 | P1 <-> D1 | E-mail normalized. In order: (1) `ReserveAttemptAsync` charges the attempt in one atomic `UPDATE` before the hash check, and an attempt that finds the limit already charged writes `lockout_end` and restarts `failed_login_count`. (2) `FindByEmailAsync` reads id, status, `password_hash`, `failed_login_count` and `lockout_end`. (3) The hash is checked with BCrypt inside P1 (also for unknown e-mails and locked accounts, dummy hash when there is none). (4) A correct password on an unlocked account calls `TryClearFailuresAsync`, one atomic `UPDATE` that resets `failed_login_count`, clears `lockout_end` and refuses the login if the account locked during the hash. (5) Every other attempt calls `LockIfLimitReachedAsync`, which writes `lockout_end` and restarts the counter at the limit, then reads `lockout_end` back. Locked accounts and unknown e-mails change no row. The reset in (4) also runs for blocked and archived accounts, but `LoginService` lets only `Active` continue, so it gives no access (accepted by the IDN-02 owner). No secrets leave: only the normalized e-mail, the account id and the counter and lockout values go to D1, the password never does, and the hash is read but never written, returned or logged. The counter and `lockout_end` are never returned to E1, a locked account gets the same `401` as in F1 | `ICredentialVerifier`, `ICredentialStore` (`EfCredentialStore`: `ReserveAttemptAsync`, `FindByEmailAsync`, `TryClearFailuresAsync`, `LockIfLimitReachedAsync`), `IPasswordHasher` | `identity.accounts` | implemented for password, status and lockout. MFA state is read from D6 (F23) |
| F7 | P2 <-> D6 | Protected secret and `mfa_locked_until` read. A correct, newer step is consumed by one conditional `UPDATE` (newer than `last_totp_time_step`, not locked; clears the counter and lockout). A wrong code is counted by one atomic `UPDATE` that sets `mfa_locked_until` at the threshold | `IMfaCredentialsStore` (`RecordFailedAttemptAsync`, `BeginAsync` -> `IMfaUnitOfWork.TryConsumeTimeStepAsync`) | `identity.mfa_credentials` | implemented |
| F8 | P5, P8 <-> D6 | MFA state read, protected pending secret written (10 minutes). Optional enrollment locks an `Active` session; required-role enrollment locks a `MfaPending` session. Confirmation moves the pending secret to the active secret in one conditional `UPDATE` (MFA still disabled, same unexpired pending enrollment). An enabled secret is never overwritten; required-role confirmation leaves the session `MfaPending` until a later verification | `IMfaUnitOfWork` (`TryLockActiveSessionAsync`, `TryCreatePendingAsync`, `TryConfirmEnrollmentAsync`) | `identity.mfa_credentials` | implemented |
| F9 | P1 -> D2 | New session with a fresh random token and handle (session fixation protection). Before the new cookie is written, the session of the incoming cookie (of any account) is revoked by `IPreviousSessionRetirement` (IDN-11, Team 09). `Active` sessions use `Session:AbsoluteLifetimeMinutes` (default 480 minutes); `MfaPending` sessions use `Session:MfaPendingTimeoutMinutes` (default 5 minutes). Values are validated at startup. | `ISessionCreator` -> `StoreSessionCreator` -> `ISessionStore.CreateForActiveAccountAsync` | `identity.sessions` | implemented |
| F10 | P2 -> D2 | In the same transaction as F7 and the F13 record, the `MfaPending` session (only one that is not revoked or expired) is revoked and a new `Active` session with a new token and handle is stored with the configured Active absolute lifetime (IDN-11, session fixation protection), or the pending session is revoked at the threshold or while the second factor is locked | `IMfaUnitOfWork.TryReplaceWithActiveSessionAsync`, `ISessionStore.RevokeByTokenAsync` | `identity.sessions` | implemented |
| F11 | P3 <-> D2 | Lookup by token hash on every request. Missing, unknown, revoked, expired, inactive (configured activity timeout; 45 minutes by default, 5 for `MfaPending`) or an account that is not `Active` means `401`. An inactivity timeout detected before absolute expiry is lazily revoked; absolute expiry leaves `revoked_at` unset. For `MfaPending`, both deadlines are five minutes by default, so absolute expiry takes precedence. `last_activity_at` is updated for a valid session | `ISessionManager.ValidateAsync` (`SessionManager`) | `identity.sessions` | implemented |
| F12 | P4 <-> D2 | Logout revokes the session of the cookie. Revoke all and revoke one set `revoked_at`. List returns public handles of `Active` sessions only that are within the activity timeout (an `MfaPending` session gives no access; an inactive one is left out but not revoked) | `ISessionStore.RevokeByTokenAsync` (logout), `ISessionManager.RevokeAllForUser`, `RevokeSession`, `ListForUser` | `identity.sessions` | implemented; list and revoke one also over HTTP (IDN-07, `SessionController`) |
| F13 | P1, P2, P4, P5, P8 -> D3 | `auth.login` (Success, Failure with `reasonCode`), `auth.logout`, `auth.mfa.enrollment.started` (Success, Failure with `invalid_password` or `account_locked`), `auth.mfa.enabled` (Success, Failure with `reasonCode`) and `auth.mfa.verified` (Success, Failure with `reasonCode`, Denied with `attempt_limit`). `session.rotated` (IDN-11, Team 09) with the trigger `login` (session of the incoming cookie revoked at login) or `reauth_for_sensitive_change` (MFA turned on), without token, hash or handle. Never e-mail, password, hash, token, TOTP secret, URI or code. Correlation ID from the server (`CorrelationMiddleware`, also in `HttpContext.TraceIdentifier`) | `IdentityAuditProducer` -> `ITrustedAuditWriter`; MFA enabled and verified through `ITransactionalAuditWriter` (no record, no commit, `503`) | `audit.audit_events` | implemented. Logout of an unknown or already revoked session writes no event. A login whose record fails revokes the new session and answers `503` |
| F14 | E1 - E2 | QR code scanned with the phone, 6-digit code typed back. Outside the server | none | none | not a server flow |
| F15 | P3 -> E3 | `CallerIdentity`: `IsAuthenticated`, `UserId`, `Level`, `CurrentSessionHandle`. Never token, hash or cookie | `IIdentityContext.Current` (`SessionIdentityContext`, reads the result of the middleware) | none | implemented |
| F16 | E3 -> P4 | Revoke all sessions of a user when IDN-03 blocks or archives the account. Revoke one and list reserved for IDN-07 | `ISessionManager.RevokeAllForUser` (`SessionManager`) | `identity.sessions` | implemented, called by `ChangeAccountStatus` |
| F17 | E4 -> P6 | Connection string and seed password from `.env` or user-secrets. Not in the repository | `Seed:DevelopmentPassword`, `ConnectionStrings:Identity` | none | implemented, Development only |
| F18 | P6 -> D1 | Pending migrations applied. Four accounts upserted (administrator, student, teacher, blocked student), BCrypt hash set only if missing | `ApplyIdentityMigrationsAsync`, `SeedDevelopmentAccountsAsync` | `identity.accounts`, creates `identity.sessions` | implemented. Outside Development, seeding returns `NotDevelopment` and migrations return `false`; neither touches the database |
| F19 | E3 <-> D1, D2, D3 | IDN-03 locks the account row, writes the new status, revokes all sessions (Blocked, Archived) and writes the `account.status.changed` Audit record in one transaction. Rolled back as a whole if any step fails | `ChangeAccountStatus`, `IAccountStatusStore` (`EfAccountStatusStore`), `ITransactionalAuditWriter` | `identity.accounts`, `identity.sessions`, `audit.audit_events` | implemented. Login and the session check read the same status |
| F20 | E3 -> D1 | IDN-01 creates an account for the administrator-only endpoint | `POST /api/admin/accounts`, `IAccountRegistration` | `identity.accounts` | implemented by IDN-01. Stores normalized email, BCrypt password hash, status `Active` and role `Student`. |
| F21 | E1 <-> P7 | Token request. Out: HttpOnly cookie `__Host-SecurityLab.Csrf` (only when missing), readable cookie `__Host-SecurityLab.CsrfToken` and `{ token }`, `no-store`. The request token is bound to the session cookie sent with it (SHA-256 inside the encrypted token); login sets a new readable token for the new session, logout removes both cookies. In, on every state-changing request: header `X-CSRF-TOKEN` and the HttpOnly cookie | `GET /api/auth/csrf`, `IAntiforgery` | D7 (Data Protection key ring) | implemented |
| F22 | P7 -> P1, P2, P3, P5, P8 and every other endpoint | A state-changing request with a valid session, or a login, passes only with a valid token for that session. Otherwise `403 csrf_invalid` before any session check, Access decision, rate limit or audit, so nothing changes, not even `last_activity_at`. Whether the session is valid is read without recording activity. `GET`, logout, the OIDC callback and requests without a valid session are not checked; an invalid session still gets `401` from P3 | `CsrfProtectionMiddleware` | none | implemented |
| F23 | P1 -> D6 | After successful password or OIDC authentication for an `Active` account: is MFA enabled? Together with the account role and `IMfaPolicy` (`Identity:Mfa:RequiredForRoles`), decides the level in F9 and `mfaRequired` / `mfaEnrollmentRequired` in F1. Nothing is written. A database error gives `503 login_unavailable` and no session (`auth.login` Failure, `mfa_unavailable`) | `IMfaCredentialsStore.GetAsync`, `IMfaPolicy` | `identity.mfa_credentials` and validated configuration | implemented |
| F24 | E1 <-> P8 | Required-role enrollment request or confirmation using the `MfaPending` cookie. Start returns a one-time `otpauth://` URI; confirmation enables MFA but does not promote the session. A later valid code must use F2. Both requests require the session-bound CSRF token; confirmation returns `429` when the IDN-05 per-client quota is exceeded (F31). The enrollment-start route is not covered by this policy | `POST /api/auth/mfa/enroll/required`, `POST /api/auth/mfa/enroll/required/confirm` | none | implemented (US-19) |
| F25 | P8 -> D1 | Read the account role/status and require a configured role (`Identity:Mfa:RequiredForRoles`); the MFA state is checked through F8. Reject other accounts without changing state | `IMfaPolicy`, account lookup | `identity.accounts` and validated configuration | implemented |
| F26 | P8 <-> D2 | Require the caller's unexpired, unrevoked `MfaPending` session and recheck/lock it with the account in the enrollment transaction. It remains pending after confirmation | `IMfaUnitOfWork.TryLockActiveSessionAsync` with expected level `MfaPending` | `identity.sessions` | implemented |
| F27 | P3 <-> D1, D6 | For a valid session, read account status, role and MFA-enabled state. Reject a non-`Active` account. For an `Active` session, apply `IMfaPolicy` to the current role and MFA state; `MfaPending` sessions are not revoked by US-32. Outside Development, configure `RequiredForRoles` explicitly; an empty list is valid as `Identity__Mfa__RequiredForRoles=` or `[]`. An indexed empty entry such as `Identity__Mfa__RequiredForRoles__0=` is rejected as an unknown role (see [ADR-US-19](./ADR-US-19-mfa-role-policy.md)) | `SessionManager.ValidateAsync`, `IMfaPolicy` | `identity.accounts`, `identity.mfa_credentials`, validated configuration | implemented (US-32) |
| F28 | P3 -> D2 | If an `Active` session belongs to a role that requires MFA but has no MFA enabled, persist its revocation and refuse the request with `401`. Revocation is persisted before audit is attempted | `SessionManager.ValidateAsync` | `identity.sessions` | implemented (US-32) |
| F29 | P3 -> D3 | After F28, write `auth.session.revoked` (`Success`) with service actor, target account and `revocationCause=mfa_policy`; do not include the session id, handle, token or hash | `IdentityAuditProducer.SessionRevokedByMfaPolicyAsync` -> `ITrustedAuditWriter` | `audit.audit_events` | implemented (US-32) |
| F30 | P2, P5, P8, P7 <-> D7 | ASP.NET Core Data Protection uses the local key ring to protect and unprotect TOTP secrets and antiforgery tokens. Key material is encrypted at rest with the configured certificate; outside Development, startup requires both paths (US-22) | `ITotpSecretProtector`, ASP.NET Core Data Protection / `IAntiforgery` | `Identity:DataProtection:KeysPath`, certificate at `Identity:DataProtection:CertificatePath` | implemented |
| F31 | E1 <-> E5; E5 -> P2, P5, P8 | IDN-05's `identity-mfa-verify` per-client policy covers `mfa/verify`, `mfa/enroll/confirm` and `mfa/enroll/required/confirm`. Requests within quota reach the handlers; over-quota requests receive `429` before `MfaService` and do not increment the per-account MFA failure counter | `[EnableRateLimiting(RateLimitPolicies.MfaVerify)]` on `AuthController` actions | none | implemented; owned by IDN-05 |

## Session states and contracts

The lifecycle diagram is in [the component architecture](./IDN-02_IDN-06_ARCHITECTURE.md#session-state-and-transitions). The following transitions are material to these data flows:

| Current state | Event | Result |
|-|-|-|
| No session | Login without MFA requirement | New `Active` session |
| No session | Login with MFA enabled or required for the role | New `MfaPending` session |
| `MfaPending` | Valid TOTP through F2 | Revoke pending session and issue a new `Active` session with a new token and handle |
| `MfaPending` | Required-role enrollment confirmed through F24 | Remains `MfaPending`; a valid TOTP through F2 is still required |
| `MfaPending` | Invalid code below the lockout threshold | Remains `MfaPending`; attempt is counted |
| `Active` | Optional enrollment confirmed through F3 | Remains `Active`; later logins require MFA |
| `Active` or `MfaPending` | Logout, explicit revocation, or account blocked/archived | Revoked; subsequent validation refuses the token |
| `Active` | On validation, role requires MFA but account has no MFA enabled | Revoked and audited (`auth.session.revoked`, `revocationCause=mfa_policy`); request receives `401` |
| `MfaPending` | On validation while the role requires MFA and no MFA is enabled | Not revoked by US-32; unrelated protected endpoints are still denied until authentication is completed |
| `Active` | Absolute lifetime reached | Expired; `revoked_at` remains unset and validation refuses the token |
| `MfaPending` | 5-minute absolute pending lifetime reached | Expired; `revoked_at` remains unset and validation refuses the token |
| `Active` | Inactivity timeout detected before absolute expiry on validation | Revoked lazily by setting `revoked_at`; validation refuses the token |

These flows use the following contracts; raw session tokens and token hashes never cross a module boundary:

| Contract | Purpose | Implementation / data |
|-|-|-|
| `IIdentityContext` | Exposes the validated caller and auth level to in-process consumers; `MfaPending` is not authenticated. `CurrentSessionHandle` is a public handle, not a token | `SessionIdentityContext`, populated by session middleware |
| `ISessionManager` | Validate, revoke, and list sessions; validation enforces the current MFA role policy for `Active` sessions | `SessionManager`, `identity.sessions` |
| `ISessionCreator` / `ISessionStore` | Create and persist sessions; support token-hash lookup and revocation | `StoreSessionCreator` / `SessionStore`, `identity.sessions` |
| `IMfaService` | Execute optional/required enrollment, confirmation, and verification use cases | `MfaService` |
| `IMfaPolicy` | Decide whether a role requires MFA | `RoleMfaPolicy`, `Identity:Mfa:RequiredForRoles` |
| `IMfaCredentialsStore` / `IMfaUnitOfWork` | Read MFA state and perform atomic, transactional enrollment/verification updates | `EfMfaCredentialsStore`, `identity.mfa_credentials` |
| Audit writer contracts | Write trusted refusals and transactional MFA success events | `IdentityAuditProducer`, Audit module |

## Trust boundaries

| ID | Boundary | Crossed by | Rule |
|-|-|-|-|
| TB1 | Internet / browser and server | F1 to F5, F21, F24, F31 | Everything from E1 is untrusted and validated on the server. The cookie carries only an opaque random token. Hiding screens in the UI is not a control; the IDN-05 rate limit is an API-boundary control. |
| TB2 | Server and persistent stores / memory / log | F6 to F13, F18 to F20, F23, F25-F30 | Only the Identity module touches `identity.accounts`, `identity.sessions` and `identity.mfa_credentials`. Other modules go through contracts (F15, F16). Data Protection keys are stored in the configured protected local key-ring directory. Secrets come from the local `.env`, user-secrets or environment, never from code. |
| TB3 | Identity module and other modules (logical, in-process) | F15, F16 | Contracts only. `IIdentityContext` never exposes passwords, raw tokens, token hashes or cookie values; it may expose the public session handle. `ISessionManager` does not decide who may call it, the caller checks permission first. |
| TB4 | Development and every other environment | F17, F18 | Migrations and seeding run only when `IsDevelopment()`. Outside Development, seeding returns `NotDevelopment` and migrations return `false` without database access. The seed password is never in the repository. Without a connection string or password the seed is skipped. |

The phone (E2) is outside all boundaries. The TOTP secret leaves the server once per enrollment, in F3 or F24, over HTTPS, and the QR code is drawn locally in the browser (no third-party service).

## Negative flows

| Scenario | Flow | Expected result |
|-|-|-|
| MFA verification or enrollment confirmation exceeds the per-client quota | F2, F3, F24, F31 | IDN-05 `identity-mfa-verify` returns `429` for `mfa/verify`, `mfa/enroll/confirm` or `mfa/enroll/required/confirm` before `MfaService`; the per-account MFA failure counter is not incremented |
| Wrong password, unknown account, account without password | F1 | Same `401 invalid_credentials`, no session, `auth.login` Failure (`invalid_credentials`) |
| Blocked or archived account in `identity.accounts` | F1, F6 | Same `401`, no session, `auth.login` Failure with the real reason (`account_blocked`, `account_archived`). A correct password still resets the counter in F6, which gives no access |
| Locked account, also with the correct password | F1, F6 | Same `401`, no session, `auth.login` Failure (`account_locked`). The attempt changes no row, so it does not extend the lockout |
| Parallel attempts on one account | F6 | Each attempt is charged by one atomic `UPDATE`, so a burst cannot exceed the limit. A correct password that finishes after the lock is refused by `TryClearFailuresAsync` |
| Empty or too long e-mail or password | F1 | `400 invalid_request`, no database read |
| Session cannot be stored (database error) | F1, F9 | `503 login_unavailable`, no cookie (fails closed) |
| Old cookie after logout, expired, revoked or unknown token, no cookie | F4 | `401` without the reason (IDN-02 criterion) |
| Logout without a session or with an unknown cookie | F5 | `204`, cookie cleared, no audit event, does not reveal session state |
| Two requests revoke the same session at once | F12 | Only one succeeds (`revoked_at` is a concurrency token) |
| Account blocked or archived through IDN-03 | F16 | All sessions of that user in D2 are revoked at once |
| Revoking another user's session handle | F16 | Returns false, indistinguishable from an unknown handle |
| Seeding outside Development | F18 | `InvalidOperationException`, nothing written |
| Cookie captured before the second factor (network, logs, shared machine) | F2, F10 | The verification revokes the `MfaPending` session and issues a new `Active` session with a new token, so the old cookie gets `401` afterwards (IDN-11) |
| `MfaPending` cookie sent to a protected endpoint (UI bypassed) | F4 | `IsAuthenticated` is false and there is no authenticated Access subject until `Active`; ACC-05 denies unrelated protected actions and allows only the intended verification/required-enrollment actions (IDN-06 criterion) |
| Required-MFA role logs in without an enrolled authenticator | F1, F24-F26 | Login creates a `MfaPending` session, required-role enrollment enables MFA without promoting the session, and only a subsequent valid TOTP through F2 creates an `Active` session |
| An account's active session predates promotion to a role that requires MFA | F27-F29 | The next validation detects missing MFA, revokes the active session, writes the service-attributed `auth.session.revoked` event, and returns `401`; a later login creates a `MfaPending` session with enrollment required |
| Wrong TOTP code | F2, F7 | `401 invalid_mfa`, session stays `MfaPending`, the attempt is counted atomically. At `Identity:Mfa:Lockout:MaxFailedAttempts` the second factor is locked for `Identity:Mfa:Lockout:LockoutMinutes` (separate from the IDN-05 password lockout) and the pending session is revoked |
| Correct code while the second factor is locked, also after a new password login | F2, F7 | Same `401 invalid_mfa`, the code is not checked, the pending session is revoked, `auth.mfa.verified` Denied (`attempt_limit`) |
| Replayed or older TOTP code, also the same code from two parallel requests | F2, F7 | Refused (`step <= last_totp_time_step`). In parallel only one request consumes the step; the other matches no row after the row lock and gets `401` |
| Audit record of MFA enabled or verified cannot be written | F8, F10, F13 | `503 mfa_unavailable`, the transaction is rolled back: MFA stays disabled, the session stays `MfaPending` |
| Enrollment when MFA is already enabled | F3 | `409 mfa_already_enabled`, existing secret not overwritten |
| Two parallel confirmations of one enrollment | F3, F8 | Only one enables MFA |
| State-changing request without a valid CSRF token (missing, forged, from another browser, issued for another session, without its cookie), also on login | F1, F4, F22 | `403 csrf_invalid` before any other check, nothing changes, the session is not extended (US-15) |
| CSRF token of the `MfaPending` session used after the second factor | F2, F22 | `mfa/verify` issues a new token for the new `Active` session; the old one is bound to the revoked session and gets `403 csrf_invalid` (US-15, IDN-11) |

## Sensitive data

| Data | Where it travels | Handling |
|-|-|-|
| Password | F1 only | HTTPS only, BCrypt check (work factor 12, SHA-384 pre-hash), never logged or stored in plain text. Seed password only in `.env` or user-secrets (F17) |
| Session token | cookie, F1, F4, F5 | Generated with a cryptographically secure generator. Only its SHA-256 hash is stored in D2. Never in a response body, `IIdentityContext` or logs |
| `SessionHandle` | F12, F15, F16 | Public identifier, not a secret, safe to list and to put in the `auth.logout` audit event |
| Password hash | D1, F6 | Read only inside `CredentialVerifier`, never written by login, never returned, never logged |
| `failed_login_count`, `lockout_end` | D1, F6 | Not secret, but they reveal account state. Never returned to E1 and never put in an audit event, which carries only the account id and the detail `account locked` |
| TOTP secret | F3 or F24 once per enrollment, D6 | Shown once at enrollment (in the `otpauth://` URI), stored protected with ASP.NET Core Data Protection (`SecurityLab / Identity / MfaTotpSecret / v1`, only through `ITotpSecretProtector`), never logged, audited or returned again. The keys are kept in `Identity:DataProtection:KeysPath` (outside the repository, backed up with the database), encrypted at rest with the certificate from `Identity:DataProtection:CertificatePath`; outside Development the API does not start without both (US-22, IDN-02_TOTP_MFA.md, "Ključevi") |
| TOTP code | F2, F3, F24 | Never logged or audited. Each step is accepted once; wrong codes are limited by the MFA lockout |
| Data Protection key ring and certificate | D7, F30 | Key ring is outside the repository at `Identity:DataProtection:KeysPath`, encrypted at rest with the certificate at `Identity:DataProtection:CertificatePath`, and backed up with the database. Both paths are required outside Development |
| CSRF token pair | F21, F22, D7 | Made and checked by ASP.NET Core antiforgery (Data Protection), no custom cryptography. Bound to the session by the SHA-256 of the session cookie, inside the encrypted token. Cookies `__Host-`, `Secure`, `SameSite=Strict`; the cookie token is `HttpOnly`. Never logged |

## Security requirements

- Server-side access checks: every request to an endpoint without `[AllowAnonymous]` goes through P3 and gets `401` without a valid session. Administrator-only actions are decided on the server (`AdminOnlyAccountAdministrationDecision`, `CreateAccountPolicy`). Endpoints without an explicit policy are denied by default (ACC-05).
- Input validation and sensitive data: length limits and generic error messages on login, no secrets in logs or API responses (SEC-02, AUD-03).
- Negative scenarios: see [Negative flows](#negative-flows). Unit tests exist for `LoginService`, `LogoutService`, `MfaService`, `IdentityAuditProducer`, `SessionStore`, `StoreSessionCreator`, `SessionManager`, `SessionCheckMiddleware`, `DevelopmentAccountSeeder` and `TestUsers`. HTTP-level tests against PostgreSQL (Testcontainers) cover login, logout, `me`, sessions and MFA (`Integration/Mfa/`, including parallel requests and audit rows).

## Known deviations

- **Administrator checks are configuration-based.** `ConfigAdminDirectory` reads `Stub:AdminIds` for account administration checks. For IDN-01 account creation, `CreateAccountPolicy` uses `Identity:AdminAccountIds`. The caller of `POST /api/admin/accounts` is resolved from the server-side session because `identity.account.create` belongs to `IdentityAccessActions.SessionBound`. The account role alone does not grant permission to create accounts.

## Implementation status

Present in the repository now:

- Contracts: `IIdentityContext` (`CallerIdentity`), `ISessionManager`, `IAccountAdministrationDecision`, `AuthLevel` (`MfaPending`, `Active`, from `Platform.Identity.Enums`). Audit through the Audit module contract (`IdentityAuditProducer`); the old Identity `IAuditWriter` / `LoggerAuditWriter` is removed.
- Identity module: `backend/Platform.Identity` with `PlatformIdentityDbContext` (`identity.accounts`, `identity.sessions`, `identity.mfa_credentials`), `AddIdentityModule(configuration)`, BCrypt `IPasswordHasher`, `ICredentialVerifier`, `ISessionStore`, `IMfaCredentialsStore`, migrations `InitialIdentity`, `AddAccountPasswordHash`, `AddSessions`, `AddAccountRole` and the MFA credentials migration.
- US-17 and US-18 MFA: `POST /api/auth/mfa/enroll`, `.../enroll/confirm`, `.../verify` (`MfaService`). Details in [`IDN-02_TOTP_MFA.md`](./IDN-02_TOTP_MFA.md).
- US-19 mandatory MFA: `POST /api/auth/mfa/enroll/required` and `.../required/confirm`; the session remains `MfaPending` until `POST /api/auth/mfa/verify`.
- US-32 existing-session policy: each `Active` session validation checks the current role and MFA state; a policy violation revokes and audits the session. `MfaPending` sessions are left pending.
- US-04 login: `POST /api/auth/login` (`AuthController`, `LoginService`), cookie `SecurityLab.Session`. Details in [`IDN-02_LOGIN.md`](./IDN-02_LOGIN.md).
- US-03 session store: `identity.sessions`, `SessionStore`, `StoreSessionCreator`.
- US-05 logout: `POST /api/auth/logout` (`LogoutService`). Details in [`IDN-02_LOGOUT.md`](./IDN-02_LOGOUT.md).
- US-06 session check: `SessionCheckMiddleware`, `SessionManager.ValidateAsync` (also updates last activity), `SessionIdentityContext` as the registered `IIdentityContext`, `GET /api/auth/me`.
- Session revocation: `SessionManager.RevokeAllForUser`, `RevokeSession` and `ListForUser` work against `identity.sessions`. `ChangeAccountStatus` (IDN-03) calls `RevokeAllForUser` when it blocks or archives an account.
- US-09 development seed: `DevelopmentDatabase` and `DevelopmentAccountSeeder` (four accounts, Development only), test helper `TestUsers` in `Platform.Identity.Tests`.
- Frontend: `frontend/src/auth/authApi.ts` calls `/api/auth/me`, `/api/auth/login` and `/api/auth/logout`, `frontend/src/api/accounts.ts` calls `POST /api/admin/accounts`.
- The unused `StubIdentityContext` and `AnonymousIdentityContext` and the old `StoreSessionManager` stub have been deleted.

Open decisions that can change this diagram (to confirm with the assistant): when `AccountDbContext` is removed (IDN-04 still depends on it).

## Evidence of work

- Changed files / commit / pull request: `docs/components/identity/IDN-02_IDN-06_DFD.md` ([PR link])
- Run instructions: open this file on GitHub, the Mermaid diagram renders in the page.
- Tests and results: not applicable to documentation. Each flow is linked to an endpoint, contract or table in [Data flows](#data-flows).
- Team review: [ ] reviewed by the whole team
- Next steps: update flow status as US-12 (MFA ADR), IDN-05, US-15 and ADM-02 land, final update in US-28 for KT2.