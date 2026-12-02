# Project component: IDN-02 Secure login and logout, IDN-06 MFA for selected user groups

**Team:** 1
**Student:** Denis Đuriš / PR 14/2023
**Specification requirements:** IDN-02 (primary), IDN-06, ACC-05, SEC-01, SEC-03, AUD-01, AUD-03. Consumers: IDN-03, IDN-07. Depends on IDN-01 (user entity), IDN-05 (attempt limiting), AUD (Audit module contract, AUD-01) and ADM-02 (migrations).

## Responsibilities and current status

- **Login (IDN-02): implemented.** The API accepts e-mail and password, checks credentials and account status, creates a database-backed session, and sends the opaque session token only in an HttpOnly cookie.
- **Logout (IDN-02): implemented.** The API revokes the session identified by the presented cookie and deletes the cookie. Calling logout without a usable session is idempotent.
- **Session validation (IDN-02): implemented.** Protected endpoints validate the cookie against the session store; revoked, expired, unknown, or missing sessions receive `401`. Last activity is updated on successful validation.
- **Identity context: implemented.** `IIdentityContext.Current` is populated from the session validated by middleware. A `MfaPending` identity is not authenticated, but middleware itself does not restrict it to MFA endpoints.
- **MFA (IDN-06): enrollment, verification and role policy are implemented (US-17, US-18, US-19, US-32).** A user with an `Active` session can enroll TOTP (`POST /api/auth/mfa/enroll`, `.../enroll/confirm`) after re-entering the current password (step-up, #252: the same `ICredentialVerifier` as login, so a wrong password counts toward the IDN-05 lockout). A role listed in `Identity:Mfa:RequiredForRoles` (`IMfaPolicy`) must use MFA: an account of such a role without MFA enrolls through `POST /api/auth/mfa/enroll/required` and `.../required/confirm` with a `MfaPending` session only. Login of an account with MFA enabled, or of such a role, creates a `MfaPending` session, which `POST /api/auth/mfa/verify` replaces with a new `Active` session (new token, IDN-11) after a valid code. On each later validation, US-32 revokes an `Active` session for a required role without MFA and returns `401`. Replay protection and the MFA lockout are enforced with conditional `UPDATE`s. Details: [IDN-02_TOTP_MFA.md](IDN-02_TOTP_MFA.md), [ADR-US-19-mfa-role-policy.md](ADR-US-19-mfa-role-policy.md).

### Contracts and integrations

| Contract / module | Direction | Current state |
|-|-|-|
| `IIdentityContext` | we provide | Implemented by `SessionIdentityContext`; see [contract](../../contracts/IIdentityContext.md). |
| `ISessionManager` | we provide | Database-backed validation, revocation, and listing; see [contract](../../contracts/ISessionManager.md). |
| `ISessionCreator` / `ISessionStore` | internal application-to-persistence contracts | `StoreSessionCreator` issues sessions through `SessionStore`; only SHA-256 token hashes are persisted. |
| `IMfaService` | API uses | `MfaService` implements optional enrollment, mandatory-role enrollment, confirmation, and verification flows. |
| `IMfaPolicy` | we use | `RoleMfaPolicy` applies the configured `Identity:Mfa:RequiredForRoles` policy during login, mandatory enrollment, and validation of existing `Active` sessions (US-32). Outside Development, the role list must be configured explicitly; an empty list is valid. |
| `IMfaCredentialsStore` | application-to-persistence contract | `EfMfaCredentialsStore` persists protected TOTP credentials and atomic enrollment/verification updates. |
| Audit (`ITrustedAuditWriter`, `ITransactionalAuditWriter`) | we use, owned by AUD | `IdentityAuditProducer` maps login, logout, MFA and session-revocation outcomes to the Audit catalog (`auth.login`, `auth.logout`, `auth.mfa.*`, `auth.session.revoked`) in `audit.audit_events`. MFA enabled and MFA verified are written in the identity transaction: no record, no commit. US-32 policy revocation records a service actor, the target account and `revocationCause=mfa_policy`, never a session identifier or token. |
| Account status | we use, owned by IDN-03 | `LoginService` denies non-active accounts. IDN-03 writes the status to `identity.accounts` and revokes all sessions of a blocked or archived account in the same transaction (`EfAccountStatusStore`). |
| Access control | we use, owned by ACC-05 | Every endpoint declares an action (`RequireAccess`); MFA uses `identity.mfa.enroll`, `identity.mfa.enroll.confirm`, the required-role enrollment actions, and `identity.mfa.verify`. |
| Attempt limiting | we use, owned by IDN-05 | Per-account lockout runs inside `CredentialVerifier`, see [IDN-05 lockout](IDN-05-lockout.md). |
| User credentials | we use, owned by IDN-01 | `ICredentialVerifier`/`EfCredentialStore` read the account and password hash; passwords are checked with the configured BCrypt hasher. ASP.NET Core Identity is not used. |

Not our responsibility: user registration (IDN-01), account status rules (IDN-03), session list screen (IDN-07), shared attempt limiting (IDN-05), and audit persistence (AUD).

### Implementation status

| Part | Story | State |
|-|-|-|
| Identity/session contracts and API wiring | US-01 | Implemented; contracts have evolved from the initial proposals. |
| Identity DbContext, schema, and migrations | US-02 | Implemented. |
| Session entity, token generation, and database store | US-03 | Implemented. Raw tokens are returned only for the cookie; SHA-256 hashes are stored. |
| Login, logout, and request session check | US-04, US-05, US-06 | Implemented. |
| MFA enrollment and verification | US-17, US-18 | Implemented (`MfaService`, `identity.mfa_credentials`). |
| Mandatory MFA policy for selected groups | US-19 | Implemented (`IMfaPolicy`, `RoleMfaPolicy`, `Identity:Mfa:RequiredForRoles`; password and OIDC login). |
| MFA policy for existing sessions | US-32 | Implemented in `SessionManager.ValidateAsync`; policy revocations are audited as `auth.session.revoked` (`mfa_policy`). |

## Implemented component architecture

```mermaid
flowchart TB
  Browser["User browser"]

  subgraph FRONT["Frontend layer"]
    SPA["React SPA: login, MFA enrollment/verification, session UI"]
    AuthClient["Auth API client: credentials, TOTP, cookies, CSRF token"]
    SPA --> AuthClient
  end

  subgraph API["API layer"]
    Routes["Identity HTTP routes: login, logout, me, MFA, sessions"]
    Pipeline["Request pipeline: CSRF, session validation, access policies, rate limits"]
    IdentityContext["Validated request identity: IIdentityContext"]
  end

  subgraph APP["Application layer - use-case flows"]
    Login["Password / OIDC login and MFA policy decision"]
    Logout["Logout and session revocation"]
    Session["Session validation, listing and revocation"]
    Enrollment["Optional MFA enrollment and confirmation"]
    Required["Required-role enrollment and confirmation"]
    Verify["MFA verification and session promotion"]
    Audit["Identity audit event production"]
  end

  subgraph PERSIST["Persistence layer"]
    Ports["Persistence contracts and adapters: credential, session and MFA stores"]
    AccountStore["EfCredentialStore / account status store"]
    SessionStore["SessionStore"]
    MfaStore["EfMfaCredentialsStore"]
    IdentityDB[("PostgreSQL: identity.accounts, identity.sessions, identity.mfa_credentials")]
    Ports --> AccountStore
    Ports --> SessionStore
    Ports --> MfaStore
    AccountStore --> IdentityDB
    SessionStore --> IdentityDB
    MfaStore --> IdentityDB
  end

  AuditStore["Audit module: audit.audit_events"]

  Browser --> SPA
  AuthClient -->|"HTTPS requests; session cookie and CSRF header"| Routes
  Routes --> Pipeline
  Pipeline --> Login
  Pipeline --> Logout
  Pipeline --> Session
  Pipeline --> Enrollment
  Pipeline --> Required
  Pipeline --> Verify
  Login --> Ports
  Logout --> Ports
  Session --> Ports
  Enrollment --> Ports
  Required --> Ports
  Verify --> Ports
  Login -->|"Active or MfaPending session"| Routes
  Verify -->|"revoke pending token; issue new Active cookie"| Routes
  Session -->|"validated session"| Pipeline
  Login --> Audit
  Logout --> Audit
  Enrollment --> Audit
  Required --> Audit
  Verify --> Audit
  Session --> Audit
  Audit --> AuditStore
  Pipeline --> IdentityContext
  IdentityContext --> Consumers["Other API use cases"]
```

The diagram is organized by runtime layer, not by controller. Application boxes describe user-facing flows; persistence contracts are shown at the application/persistence boundary, with their database adapters and PostgreSQL in the persistence layer. The raw session token is returned only as an HttpOnly cookie and is never included in a response body.

### Session state and transitions

```mermaid
flowchart LR
  Start((No session))
  Active["Active"]
  Pending["MfaPending"]
  Revoked["Revoked"]
  Expired["Expired"]

  Start -->|"password or OIDC login; MFA not required"| Active
  Start -->|"password or OIDC login; MFA enabled or required"| Pending
  Pending -->|"valid TOTP; revoke pending session, issue new Active session"| Active
  Active -->|"logout, explicit revocation, account blocked/archived, US-32 MFA policy violation"| Revoked
  Pending -->|"logout, explicit revocation, account blocked/archived, MFA lockout"| Revoked
  Active -->|"absolute lifetime or inactivity timeout"| Expired
  Pending -->|"pending lifetime or inactivity timeout"| Expired
```

`AuthLevel` has only two values: `Active` and `MfaPending`. `Revoked` and `Expired` are lifecycle outcomes determined by `revoked_at` and the session deadlines, not additional `AuthLevel` values. Required-role enrollment confirmation and an invalid TOTP below the lockout threshold leave the session `MfaPending`; optional enrollment leaves it `Active`. These events do not change session state, so they are not drawn as self-loops. See the [DFD flows and contracts](./IDN-02_IDN-06_DFD.md).

`SessionCookie` centralizes cookie name and options: HttpOnly, Secure, SameSite Strict, path `/`, and the session expiration. `StoreSessionCreator` issues `Active` sessions with the configured absolute lifetime (8 hours by default) and `MfaPending` sessions with the configured pending timeout (5 minutes by default). Successful MFA verification replaces the pending session with a new `Active` session using the same configured absolute lifetime. Active sessions expire after 45 minutes of inactivity by default; `MfaPending` sessions expire after 5 minutes by default. Validation lazily revokes an inactive session. `SessionStore` generates a new token and stores its SHA-256 hash with the session. `SessionCheckMiddleware` reads the cookie, bypasses endpoints marked `AllowAnonymous`, and otherwise calls `ISessionManager.ValidateAsync`.

The middleware places a `ValidateSession` in `HttpContext.Items`; `SessionIdentityContext` maps it to `CallerIdentity`. `IsAuthenticated` is true only for `Active`. Middleware accepts a valid `MfaPending` session as a validated session and does not apply endpoint-specific MFA policy.

`Program.cs` registers a single `ISessionManager`, `SessionManager`. The older `StoreSessionManager` stub (no-op list/revocation) has been deleted. `SessionManager.ValidateAsync` refuses a session whose account is not `Active`, so a blocked or archived account is refused on its very next request (IDN-03, SEC-03). It reads account status, role and `MfaEnabled` in one query. If the `Active` session's role requires MFA and MFA is disabled, it persists the revocation before writing `auth.session.revoked` with `revocationCause=mfa_policy`, then returns invalid. The event identifies the service actor and target account, not the session. `MfaPending` sessions are not revoked by this check.

## Data flow and trust boundary

Everything received from the browser, including credentials and cookies, is untrusted. Identity and account status are established server-side.

1. Login validates request lengths/presence, normalizes e-mail, verifies the password, and rejects non-active accounts using the same public `invalid_credentials` response as other credential failures.
2. On success, the session store creates a fresh random token and stores only its hash, user id, level, timestamps, and public handle. The token is returned in the cookie, never the response body.
3. On a protected request, middleware validates the token against the database, rejects missing/unknown/revoked/expired sessions with `401`, checks the current MFA role policy for `Active` sessions, revokes and audits a policy-violating session, updates last activity for a valid session, and makes it available to the identity context.
4. Logout looks up and revokes the session presented in the cookie before deleting the cookie. The old token is rejected on the next protected request.
5. Session revocation/listing for other modules uses `ISessionManager`; logout uses `ISessionStore.RevokeByTokenAsync`.

The cookie token and its hash, passwords, and password hashes are not included in login/logout audit events. The public session handle is not a token.

## Security behavior and gaps

### Implemented

- Login fails with the same public credential response for unknown e-mail, wrong password, missing password hash, and inactive account. Credential verification checks the password even for an unknown e-mail to reduce timing-based account discovery.
- A new token is created on login; cookie flags are configured centrally as HttpOnly, Secure, and SameSite Strict.
- Only a SHA-256 token hash is stored in the database. Session validation checks revocation and expiry on each protected request.
- US-32 checks role and MFA state on every `Active` session validation; a newly privileged account without MFA is immediately revoked and receives `401`. The audit identifies the system service and target account, not the session.
- `MfaPending` maps to `IsAuthenticated == false` in `IIdentityContext`.
- Session revocation by public handle checks both owner id and handle; `false` is returned for both unknown and foreign handles.
- Login, logout and MFA audit records do not include passwords, tokens, hashes, TOTP secrets or codes.
- MFA (US-17, US-18): TOTP secrets are stored protected with ASP.NET Core Data Protection; a step is accepted once (also under parallel requests); wrong codes are counted atomically and lock the second factor at the threshold; a locked second factor refuses even a correct code with the same `401 invalid_mfa`.
- A `MfaPending` session gives no authenticated Access subject. ACC-05 allows only the intended MFA routes for it: verification and, when the role requires MFA and no authenticator is enrolled, required-role enrollment and confirmation. Other protected actions are denied.
- CSRF (SEC-03): state-changing requests require a session-bound antiforgery token; see [`IDN-02_CSRF.md`](./IDN-02_CSRF.md).

### Not implemented or not enforced by this component yet

- `SessionCheckMiddleware` validates sessions but does not itself enforce the authentication level; that is intentionally delegated to the central ACC-05 endpoint policies (`RequireAccess`).
- `ISessionManager.RevokeAllForUser` accepts `reason` but currently does not use or audit it.

## Test evidence and local verification

Identity tests cover login, logout, credential checking, session validation and middleware behavior, identity mapping (including `MfaPending` being unauthenticated) and MFA (unit tests of `MfaService` in `Services/Mfa/`: enroll, confirm, verify, lockout and audit; the PostgreSQL tests in `Integration/Mfa/`: enrollment, verification, lockout, audit, writes racing a block or revocation, the end-to-end flow, and US-32 role changes on existing sessions). Tests are in `backend/Platform.Identity.Tests`.

From the repository root:

```powershell
dotnet build backend\Platform.Api\Platform.Api.csproj
dotnet test backend\Platform.Identity.Tests\Platform.Identity.Tests.csproj
```

## Next steps

1. Keep this document and the contract docs synchronized with code and tests.
