# IDN-02 Login with e-mail and password (US-04)

**Team:** 1 (IDN-02). **Specification requirements:** IDN-02, IDN-03 (new logins refused), SEC-02, SEC-03, AUD-01, AUD-03, AUD-04, OPS-07. Data flow: process P1 in [`IDN-02_IDN-06_DFD.md`](./IDN-02_IDN-06_DFD.md).

## Endpoint

`POST /api/auth/login`, body `{ "email": "...", "password": "..." }`

| Result | Status | Body | Cookie |
|-|-|-|-|
| Success | `200` | `{ "userId": "<guid>", "mfaRequired": false, "mfaEnrollmentRequired": false }`; `mfaRequired` is `true` when the session is `MfaPending`, so the client asks for the TOTP code (`POST /api/auth/mfa/verify`, IDN-06); `mfaEnrollmentRequired` is `true` when the role requires MFA (US-19) and the account has none yet, so the client starts enrollment (`POST /api/auth/mfa/enroll/required`) instead | `SecurityLab.Session` is set |
| Wrong password, unknown e-mail, account without password, blocked or archived account | `401` | `{ "code": "invalid_credentials" }` (identical for all of them) | none |
| Missing, empty or too long input (e-mail over 320, password over 128 characters), or not valid JSON | `400` | `{ "code": "invalid_request" }` (invalid JSON gets the standard ASP.NET problem details) | none |
| Session could not be stored, or the MFA state could not be read (database error), or the session of the cookie sent with the login was revoked but its `session.rotated` audit record could not be written (IDN-11, the new session is revoked too) | `503` | `{ "code": "login_unavailable" }` | none |
| No valid CSRF token in `X-CSRF-TOKEN` (US-15, see [`IDN-02_CSRF.md`](./IDN-02_CSRF.md)) | `403` | `{ "code": "csrf_invalid" }` | none |

Cookie `SecurityLab.Session`: `HttpOnly`, `Secure`, `SameSite=Strict`, `Path=/`, expires with the session. The session token is **never** in the response body. A successful login also sets a new readable CSRF token `__Host-SecurityLab.CsrfToken` for the new session, because the CSRF token is bound to the session (US-15). Responses carry `Cache-Control: no-store`.

## Frontend MFA flow (US-21)

When login returns `mfaRequired: true`, the frontend keeps the user on `/login` and displays the six-digit authenticator-code form instead of treating the password step as a completed sign-in. It sends the code to `POST /api/auth/mfa/verify`; only after a successful response does it refresh `/api/auth/me` and navigate. It returns to the requested protected path only when that path is present in the router's `from` state and is a valid local path; otherwise it defaults to `/access-demo`. The code is held only in the form state and is not persisted. The pending state remains visible until the session refresh finishes.

If a login response includes `mfaEnrollmentRequired: true`, the login screen shows **Set up authenticator** and starts required enrollment with `POST /api/auth/mfa/enroll/required`. The request has no password because login has just verified it, and the session is `MfaPending`. The response URI is displayed as a QR code and a manual Base32 key; the user confirms with `POST /api/auth/mfa/enroll/required/confirm`. After confirmation, the frontend moves to the normal code-verification step. The session remains `MfaPending` until `POST /api/auth/mfa/verify` succeeds. Confirmation consumes that TOTP time step, so the same code cannot be reused for verification; the user must wait for the next 30-second code. The enrollment secret exists only in component state and is never stored.

A `401 session_invalid` returns the user to the password form. Other `401` responses are shown as errors. If enrollment is already pending (`409 mfa_enrollment_pending`, for example after refreshing and signing in again), the server does not show the key again, but confirmation still accepts a code from the authenticator app if the key was already added. Otherwise, the user can restart sign-in or wait for the pending enrollment to expire.

An OIDC login has no JSON response, so for a `MfaPending` session the backend redirects to `/login?mfa=enroll` or `/login?mfa=verify` instead. The login page uses that value only to open the same enrollment or verification step described above. It never renders it, and it removes `?mfa=` with a history replace when the step ends. The server still decides: without a `MfaPending` session, the first MFA request gets `401 session_invalid` and the user returns to the password form. See "MFA posle OIDC prijave" in [IDN-01-IDN-08.md](IDN-01-IDN-08.md).

The verification endpoint deliberately returns the same `401 invalid_mfa` for an invalid code and an exceeded-attempt lockout. The UI allows the user to enter another code and gives a message that also explains how to recover from an attempt lockout. A `401 session_invalid` returns the user to password sign-in, and `403 csrf_invalid` has a distinct security-check message. Verification errors clear the entered digits so the code can be re-entered on devices whose keyboards do not report digits through `keydown`.

The verification-in-progress state and its error are kept above the login route. If the user navigates away from `/login` and returns before a verification request finishes, the code fields and submit button remain disabled, preventing a duplicate request; its eventual response is still handled. After successful verification, the frontend refreshes `/api/auth/me` before navigating. If the user has left the login route by then, the response updates authentication state without forcing navigation from the unmounted route. An authenticated user who later returns to `/login` is redirected according to the same `from`-state rule above, usually to `/access-demo` when no path was carried. Restarting sign-in returns to the password form even if logout fails; the UI reports that failure and prevents duplicate restart requests. Refreshing the page also returns to password sign-in because the pending UI state is held only in memory, except after an OIDC login: while `?mfa=` is still in the URL, a refresh reopens the same MFA step, which is correct because the session is still `MfaPending`. A route guard is only a navigation aid; protected API actions must continue enforcing authorization on the server.

Authentication API operations return structured results rather than relying on rejected promises. A `401` from `/api/auth/me` means there is no active session; other failures are surfaced and prevent navigation after login or MFA until the session can be verified. A failed logout leaves the local user authenticated and displays an error. In `dev:mock` mode, `/api/auth/me` and `/api/auth/logout` are sent to the real backend so the mock feature APIs do not replace the server-owned authentication session.

```
curl -i -X POST https://localhost:5080/api/auth/login -H "Content-Type: application/json" -d "{\"email\":\"student@example.com\",\"password\":\"<password>\"}"
```

## How it works

1. `LoginService` (`Platform.Identity/Services/Login`) validates the input and calls `ICredentialVerifier` (`Platform.Identity/Interfaces/Credentials`, implemented by `CredentialVerifier` in `Platform.Identity/Services/Credentials`).
2. The verifier trims and lower-cases the e-mail, reads `identity.accounts` and checks the password with BCrypt (`IPasswordHasher`, work factor 12, SHA-384 pre-hash so long passwords are not cut at 72 bytes). The hash check also runs for unknown e-mails (dummy hash), so timing does not show which e-mails exist.
3. Only an `Active` account gets a session. Blocked and archived accounts get the same `401` as a wrong password; the real reason is only in the audit event.
4. `ISessionCreator.CreateAsync(userId, level)` creates a new session every time (session fixation protection). The level is `MfaPending` when the account has MFA enabled (`identity.mfa_credentials`, IDN-06) or its role requires MFA (`Identity:Mfa:RequiredForRoles`, US-19), otherwise `Active`. `StoreSessionCreator` stores it through `ISessionStore` in `identity.sessions`; its absolute lifetime comes from `Session:AbsoluteLifetimeMinutes` for `Active` sessions and `Session:MfaPendingTimeoutMinutes` for `MfaPending` sessions.
5. An audit event `auth.login` is written to the Audit module through `IdentityAuditProducer` (Success, or Failure with a `reasonCode` such as `invalid_credentials`, `account_locked`, `account_blocked`), with the server correlation id. It never contains the e-mail, password, hash or token. If the success record cannot be written, the new session is revoked and the answer is `503`.
6. IDN-11 (Team 09, session fixation): on a successful login `AuthController.Login` calls `IPreviousSessionRetirement` (`Platform.Api/Modules/SessionSecurity/Rotation`) before it writes the new cookie. The session of the cookie that came with the request, of any account (for example one planted by an attacker), is revoked and audited as `session.rotated` with the trigger `login` on the account that logged in, without token, hash or handle (AUD-03). This applies to every `Success`, also when the new session is `MfaPending`. Without a cookie, or with an unknown, expired or revoked one, nothing is written. If the `session.rotated` record cannot be written, the new session is revoked as well and the answer is `503 login_unavailable` (AUD-10, fail-closed). Details: [IDN-11_IDN-22.md](IDN-11_IDN-22.md).

## Database

Column `identity.accounts.password_hash` (`varchar(100)`, nullable), migration `AddAccountPasswordHash`. A null hash means the account cannot log in. Accounts must be stored with a **lower-case, trimmed** e-mail (`CredentialVerifier.NormalizeEmail`), because the unique index is case-sensitive and the lookup uses the normalized form.

To create a hash for a seed user or a test: `new BCryptPasswordHasher().Hash(password)` (`Platform.Identity.Services`, also resolvable as `IPasswordHasher` from `Platform.Identity.Interfaces`). Use only invented `example.com` accounts and throwaway passwords.

## What other stories need to know

| Story | What it needs from this change |
|-|-|
| US-03 session store | Done. `StoreSessionCreator` connects login to `ISessionStore`. The two level enums have different numeric values, so `StoreSessionCreator` maps them by name. |
| US-05 logout, US-06 session check | Use `SessionCookie.Name` and `SessionCookie.Options(...)` so the cookie name and attributes stay in one place. Logout must clear the cookie with the same attributes and revoke with `ISessionStore.RevokeByTokenAsync`. `ISessionStore.FindByTokenAsync` also returns revoked and expired sessions; `SessionManager.ValidateAsync` refuses them. |
| US-07, US-08 frontend | Send the request with credentials included. Read only the status code and `code`; show one generic message for `401`. |
| US-09 seed users | Done. `DevelopmentAccountSeeder` seeds four accounts into `identity.accounts` with a BCrypt hash and lower-case e-mails (see [`DEVELOPMENT.md`](../../DEVELOPMENT.md)). |
| IDN-03 | Done. Login reads the status from `identity.accounts`, and `PUT /api/admin/accounts/{id}/status` writes to the same table (`EfAccountStatusStore`), so a blocked or archived account cannot log in. Blocking also revokes its sessions in the same transaction. See [`IDN-03_ACCOUNT_STATUS.md`](../../IDN-03_ACCOUNT_STATUS.md). |
| US-13 tests | Use an `ISessionCreator` mock (Moq) as in `Platform.Identity.Tests/Services/Login/LoginTests.cs`. |

## Known limitations

- Per-account lockout (IDN-05) is in `CredentialVerifier`, see [IDN-05 lockout](IDN-05-lockout.md).
- An account with MFA enabled, or whose role is listed in `Identity:Mfa:RequiredForRoles` (US-19), gets a `MfaPending` session and must pass `POST /api/auth/mfa/verify` ([IDN-02_TOTP_MFA.md](IDN-02_TOTP_MFA.md)). A role that requires MFA, for an account without it, first enrolls through `POST /api/auth/mfa/enroll/required` and `.../required/confirm`. Decisions: [ADR-US-19-mfa-role-policy.md](ADR-US-19-mfa-role-policy.md).
- Account registration (IDN-01): administrators create accounts through `POST /api/admin/accounts` in the same `identity.accounts` table used by login. Public registration is not available.
- The login revokes the session that was sent with the request (IDN-11, step 6), so an old or planted cookie is rejected after the login.
- `SessionCheckMiddleware` validates the session and `SessionIdentityContext` derives the caller identity from it.
- The DFD said "ASP.NET Core Identity" for the hash check. This implementation uses BCrypt (`BCrypt.Net-Next`) directly, as decided by the team member working on US-04. Confirm with the team (US-12 ADR).

## Tests

`Platform.Identity.Tests/Services/Login/LoginTests.cs` (login use case and audit content, collaborators replaced by Moq mocks), `StoreSessionCreatorTests.cs` (level mapping, database failure), `SessionStoreTests.cs` (hash only, revocation) and `PasswordAndCredentialTests.cs` (BCrypt, verifier with a mocked `ICredentialStore`). The controller, status codes and cookie flags are not covered by these unit tests; they belong to HTTP-level tests (US-13). `Migrations_MatchTheModel` covers the migration. The revocation of the incoming session (step 6) is covered over HTTP by `Platform.Identity.Tests/Integration/Login/SessionFixationIntegrationTests.cs` (planted cookie of another account, cookie of an earlier login, MFA login with `mfa/verify`, audit without token or handle, `503` when the audit fails).
