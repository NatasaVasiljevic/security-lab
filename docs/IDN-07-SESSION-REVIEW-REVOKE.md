# Project component: IDN-07, Session review and revocation

**Team:** 2

**Specification requirements:** IDN-07 (primary), IDN-02 (session validation and storage)

**User story:** As an authenticated user, I want to review my active sessions and revoke any of them one by one, so that I know from which sessions I currently have access to the system and can end the ones I do not recognize.

## Responsibilities and boundaries

- Processes and user scenarios:

  - An authenticated user requests their sessions with `GET /api/auth/sessions`.
  - `SessionCheckMiddleware` validates the session cookie before the controller is executed.
  - `SessionController` obtains the caller identity from `IIdentityContext` and requests sessions for that identity only.
  - `SessionManager` excludes revoked, expired, inactive (past the configured activity timeout) and `MfaPending` sessions and filters by the authenticated user's identifier.
  - The response contains the session handle, creation time, last-activity time, and expiration time.
  - Missing, invalid, or unauthenticated sessions are rejected with `401 Unauthorized`.
  - An authenticated user revokes one of their own sessions with `DELETE /api/auth/sessions/{handle}`, using a handle from the list response. The caller is always taken from the validated session, never from client input.
  - A handle that belongs to another user and a handle that does not exist both return `404 session_not_found` with the same body, so the response does not reveal that another user's session exists.
  - A revoke writes `auth.session.revoked`: `Success` with `revocationCause=user_request` and `revokedHandle`, or `Failure` with `reasonCode=not_found`; the actor is the caller from the validated session, the resource is the caller's account, and the correlation ID comes from `ICorrelationContext` (or a generated ID if its value is invalid), not a caller-controlled header. The event never contains a session cookie, token, password, or other secret. If an audit write fails, `IdentityAuditProducer` logs it and returns `Unavailable`; `SessionController` ignores that result, so the response remains `204` for a successful revoke or `404 session_not_found` for an unknown or foreign handle. See [the Audit contract](components/audit/CONTRACTS.md).
  - Revocation on account block or deactivation (IDN-03) is audited through `account.status.changed`.
  - The next request that carries a revoked or expired session is rejected by `SessionCheckMiddleware` with `401` and the stable code `session_invalid`. The rejected cookie is cleared and the response is `no-store`. This holds for the revoked session itself too, so revoking the current session ends it immediately.
  - Revoking one session leaves the user's other sessions valid.
  - 401 and 403 stay separate: no valid session is `401`, a valid session without permission is `403`. A session that was revoked gets `401` on the next request, not `403`, even on a permission-checked route.
  - Since US-15 there are two kinds of `403`, with different bodies. A valid session without permission gets Access's `403` (`ProblemDetails`). A state-changing request (`DELETE /api/auth/sessions/{handle}`) with a valid session but without a valid CSRF token gets `403` with `{ "code": "csrf_invalid" }`, before the session check and Access, and before any handle is looked up, so it cannot probe for other sessions. A revoked or expired session without a token still gets `401 session_invalid` (cookie cleared), because the CSRF check leaves requests without a valid session to the session check. See [`IDN-02_CSRF.md`](components/identity/IDN-02_CSRF.md).

- Contracts with other modules:

  | Contract | Direction | State |
  |---|---|---|
  | `IIdentityContext` | provides the caller identity derived from the validated session | implemented by `SessionIdentityContext` |
  | `ISessionManager` | validates sessions, lists sessions for a user and revokes one session of its owner | implemented by `SessionManager` |
  | `PlatformIdentityDbContext` | persists and queries identity sessions | implemented with EF Core and PostgreSQL at runtime |
  | `SessionInfo` | transfers safe session metadata to the API response | implemented; excludes token and hash data |
  | `SessionCheckMiddleware` | validates the session cookie before controller execution | implemented in the API pipeline |

- Implementation status:

  - `SessionController`, `GET /api/auth/sessions` and `DELETE /api/auth/sessions/{handle}` are implemented. Since ACC-05 both actions are gated by the central Access middleware: `[RequireAccess("identity.session.list")]` and `[RequireAccess("identity.session.revoke")]`, both with `SessionSelfServicePolicy` (an active signed-in account, no resource). The subject comes from the server-side session (`IdentitySessionSubjectProvider`), so the policy can only ever apply to the caller's own sessions; the controller still repeats the `401` check and ownership is still enforced by `ISessionManager.RevokeSession`. The routes are no longer `[DelegatedAuthorization]` and are not in the delegated route inventory of `ApiEndpointCoverageTests`.
  - `SessionCheckMiddleware` also runs ahead of the Access middleware for the routes of this module (`UseWhen` in `Program.cs`, recognised by their `RequireAccess` action). Without it Access would answer a bad session with its generic `401`, and the stable `session_invalid` code and the cleared cookie would be lost. A valid session without permission keeps Access's `403` (`ProblemDetails`). The later `SessionCheckMiddleware` pass reuses the validated session from `HttpContext.Items`.
  - `SessionManager.ListForUser` filters by user ownership, authentication level (`Active` only), revocation, expiration, and inactivity (US-14). The first four are applied in the database query; inactivity is checked afterwards with `Session.IsActiveAt`. Listing does not revoke an inactive session.
  - `SessionManager.RevokeSession` revokes one session only when it belongs to the given owner. `Session.IsActiveAt` is the single definition of session activity: not revoked, not expired, and not inactive. Validation lazily revokes inactive sessions; there is no schema change and no migration.
  - `SessionManager` takes an optional `TimeProvider`. Validation, listing and both revoke methods read it, so expiry and revocation times are tested with a mocked clock (`SessionManagerValidationTests`).
  - Development bypass: in the `Development` environment `SessionCheckMiddleware` lets `/api/laboratories`, `/api/labs` (except `student-view` and `preview`), `/api/kt1`, `/api/courses`, `/api/materials` and `/api/access/demo-deny` through when the request carries **no** session cookie, because those modules authenticate callers themselves or are anonymous demos. A request that does present the session cookie is validated like any other, so a revoked or expired session gets `401` there too (and the cookie is cleared). In `Production` the bypass does not exist and every route that runs the middleware refuses a revoked session.
  - `SessionControllerTests` cover controller behavior with a mocked `ISessionManager`.
  - `SessionManagerTests` and `SessionManagerValidationTests` cover the real query implementation on the shared PostgreSQL host (`IntegrationTestBase`), with only the clock replaced by a Moq mock.
  - `SessionCheckMiddlewareTests` cover the middleware branches with a mocked `ISessionManager`.
  - `SessionReviewRevokeIntegrationTests` cover the real HTTP pipeline end to end (routing, `SessionCheckMiddleware`, the real `SessionManager`, PostgreSQL in a Testcontainers container), in the `Development` and `Production` environments for the revoke scenario.

## Component architecture

```mermaid
%%{init: {'themeVariables': {'fontSize': '32px'}, 'flowchart': {'nodeSpacing': 160, 'rankSpacing': 220, 'diagramPadding': 80}}}%%
flowchart TB
    classDef default font-size: 32px;

    subgraph CLIENT["Client zone"]
        Client["Authenticated user<br/>Browser or API client"]
    end

    subgraph APP["Application zone: Platform.Api"]
        Check["SessionCheckMiddleware"]
        Controller["SessionController<br/>GET /api/auth/sessions"]
        Context["SessionIdentityContext<br/>IIdentityContext"]
        Contract["ISessionManager"]
        Manager["SessionManager"]
        DTO["SessionInfo"]
    end

    subgraph DATA["Data zone"]
        Sessions[("PostgreSQL<br/>identity.sessions")]
    end

    Client -->|GET plus session cookie| Check
    Check -->|ValidateAsync| Contract
    Contract --> Manager
    Manager -->|read and validate| Sessions
    Check -->|valid request| Controller
    Controller -->|read Current| Context
    Context -->|CallerIdentity| Controller
    Controller -->|ListForUser userId| Contract
    Manager -->|filtered metadata| DTO
    DTO -->|JSON response| Controller
    Controller -->|200 plus no-store| Client
    Check -->|401 invalid or missing session| Client
```

The controller does not accept a `userId` from a route, query string, or request body. It reads the caller identity through `IIdentityContext` and passes that identity's `UserId` to `ISessionManager`. `SessionIdentityContext` is a service used when the controller accesses `IIdentityContext.Current`; it is not a separate middleware stage.

## Data flow diagram

```mermaid
%%{init: {'themeVariables': {'fontSize': '32px'}, 'flowchart': {'nodeSpacing': 160, 'rankSpacing': 220, 'diagramPadding': 80}}}%%
flowchart TB
    classDef default font-size: 32px;

    subgraph UNTRUSTED["Untrusted zone"]
        Actor["Authenticated user or other caller"]
    end

    subgraph APPLICATION["Application zone: server enforces every check"]
        P1(("1 Validate session cookie"))
        P2(("2 Resolve caller identity"))
        P3(("3 List caller sessions"))
        P4(("4 Filter active sessions"))
        P5(("5 Serialize safe response"))
    end

    subgraph DATAFLOW["Data zone"]
        D1[("Identity sessions")]
        D2[("Request session context")]
    end

    Actor -->|GET endpoint plus session cookie| P1
    P1 -->|ValidateAsync token| D1
    D1 -->|validated session or null| P1
    P1 -->|validated session| D2
    D2 -->|CallerIdentity and UserId| P2
    P2 -->|authenticated UserId| P3
    P3 -->|ListForUser| P4
    P4 -->|UserId, Active, not revoked, not expired| D1
    D1 -->|handle and session timestamps| P4
    P4 -->|SessionInfo list| P5
    P5 -->|200 JSON and no-store| Actor
    P1 -->|401 missing or invalid cookie| Actor
    P2 -->|401 unauthenticated caller| Actor
```

Trust boundary: cookie and HTTP request data comes from the untrusted client zone. Session validation, caller identity, ownership filtering, and response construction are enforced in the application zone. The identity database is a separate data zone. The raw token is not stored; only its hash is persisted for validation.

Data-isolation rule: `SessionManager.ListForUser` applies `session.UserId == userId`, `AuthLevel == Active`, `RevokedAt == null`, and `ExpiresAt > now`, and then drops sessions past the activity timeout (`Session.IsActiveAt`, US-14). The endpoint has no client-controlled user identifier, so a caller cannot select another user's sessions by changing a request parameter.

## Security requirements

- Server-side access checks:

  - `SessionCheckMiddleware` rejects requests without a session cookie or with an invalid, revoked, expired, or inactive session. Inactive sessions are lazily revoked by `ValidateAsync`; a concurrent revocation is handled as an invalid session.
  - `SessionIdentityContext` derives the caller identity from the validated session stored in `HttpContext.Items`.
  - `SessionController` rejects a missing, unauthenticated, or user-less caller before calling the session manager.

- Input validation and sensitive data:

  - Empty identifiers return safe empty outcomes: `ListForUser` returns an empty list,
    `RevokeSession` returns `false`, and `RevokeAllForUser` returns `0`.
  - `SessionInfo` exposes only the session handle and timestamps.
  - Raw session tokens and token hashes are not included in the response.
  - Successful responses use `Cache-Control: no-store`.

- Negative scenarios:

  | Misuse or scenario | Control | Test |
  |---|---|---|
  | Request without a caller | `401`; session manager is not called | `NoCaller_Returns401` |
  | Caller is not authenticated | `401`; session manager is not called | `UnauthenticatedCaller_Returns401` |
  | Caller has no user identifier | `401`; session manager is not called | `CallerWithoutUserId_Returns401` |
  | User has no sessions | `200` with an empty list | `ActiveCaller_WithNoSessions_ReturnsEmptyList` |
  | User requests their sessions | manager receives the caller's `UserId` and cancellation token | `ActiveCaller_ReturnsOwnSessions` |
  | Revoked session belongs to the user | `RevokedAt == null` filter | `ListForUser_RevokedExpiredAndForeignSessions_ShouldReturnOnlyTheActiveSessionOfTheUser` |
  | Expired session belongs to the user | `ExpiresAt > now` filter | `ListForUser_RevokedExpiredAndForeignSessions_ShouldReturnOnlyTheActiveSessionOfTheUser` |
  | Session is inactive | shared activity-timeout rule filters it from the list; validation lazily revokes it | `ListForUser_SessionPastItsActivityTimeout_IsLeftOut_AndNotRevoked` (`SessionManagerListForUserTests`, PostgreSQL), `ValidateAsync_ActiveSessionPastItsActivityTimeout_ShouldReturnNull_AndRevokeIt`, `ValidateAsync_MfaPendingSessionJustBeforeItsTimeout_ShouldReturnSession`, `ValidateAsync_MfaPendingSessionAtExactlyItsTimeout_ShouldReturnNull`, `ValidateAsync_MfaPendingSessionPastItsTimeout_ShouldReturnNull` |
  | `MfaPending` session belongs to the user (IDN-06) | `AuthLevel == Active` filter | `ListForUser_MfaPendingSession_ShouldLeaveItOut` |
  | Active session belongs to another user | `UserId == userId` filter | `ListForUser_RevokedExpiredAndForeignSessions_ShouldReturnOnlyTheActiveSessionOfTheUser` |
  | Response contains credential material | `SessionInfo` has no token, hash, or cookie property | `SessionInfo_Properties_ShouldExposeNoTokenOrHash`, `ListSessions_ReturnsOnlyTheCallersActiveSessions_WithoutCredentialMaterial` |
  | Request without a session cookie | `401 session_invalid`, no cookie to clear | `ProtectedRoute_WithoutCookie_Returns401SessionInvalid_AndHasNoCookieToClear` |
  | Request with an unknown token | `401 session_invalid`, cookie cleared | `ProtectedRoute_WithUnknownToken_Returns401SessionInvalid_AndClearsTheCookie` |
  | Valid session without permission | `403` (Access `ProblemDetails`), nothing changed, session stays valid | `ProtectedRoute_ValidSessionWithoutPermission_Returns403_AndChangesNothing` |
  | Revoked session is used again | `401 session_invalid` on the next request (not `403`), cookie cleared | `RevokedSession_Gets401OnTheNextRequest_WhilePermissionDenialStays403` |
  | Revoked or expired session, revoke request without a CSRF token | `401 session_invalid` (not `403 csrf_invalid`), cookie cleared | `InvalidSession_WithoutToken_GetsSessionInvalid_NotTheCsrfAnswer` (`CsrfProtectionIntegrationTests`, 2 cases) |
  | Forged revoke request (valid session, no CSRF token) | `403 csrf_invalid`, no session is revoked, the caller's session is not extended | `CsrfAttack_RevokeWithSessionCookieButNoToken_Returns403_AndTheSessionStaysValid`, `RefusedRequest_DoesNotExtendTheSession` |
  | User revokes another of their sessions | `204`; the revoked one is refused at once, the caller's session stays valid | `RevokeOtherSession_RejectsItImmediately_AndKeepsTheCallersSessionValid` |
  | User revokes the session they are using | `204`; the same cookie is refused on the next request | `RevokeCurrentSession_RejectsTheSameCookieOnTheNextRequest` |
  | Revoke with another user's handle (IDOR, SEC-01) | `404 session_not_found`, same body as an unknown handle, nothing revoked | `RevokeSessionOfAnotherUser_Returns404_IndistinguishableFromUnknown_AndRevokesNothing` |
  | Successful revoke | `auth.session.revoked` is `Success` with `revocationCause=user_request` and the revoked handle | `RevokeSession_OwnedSession_Returns204AndUsesCallerId` (`SessionControllerTests`), `SessionRevoked_UsesSuccessCauseHandleAccountResourceAndUserActor` (`IdentityAuditProducerTests`), `LoginAndRevokeHttpFlow_ValidSession_PersistsSessionRevokedWithRequestCorrelation` (`IdentityAuditIntegrationTests`) |
  | Unknown or foreign handle | Audited as `Failure` with `reasonCode=not_found`; still returns `404 session_not_found` | `RevokeSession_UnknownOrForeignHandle_ReturnsSame404` (`SessionControllerTests`), `SessionRevokeFailed_UsesFailureReasonAndAccountResource` (`IdentityAuditProducerTests`) |
  | Audit event contains credentials or secrets | No session cookie, token, password, or other credential material is accepted or written | `ProducerMethods_EveryMethodCalled_ShouldNotAcceptOrWriteCredentialMaterial` (`IdentityAuditProducerTests`) |

## Evidence of work

- Changed files / commit / pull request:

  - `backend/Platform.Api/Controllers/Identity/SessionController.cs`
  - `backend/Platform.Api/Middleware/SessionCheckMiddleware.cs`
  - `backend/Platform.Identity/Services/Sessions/SessionManager.cs`
  - `backend/Platform.Identity/Entities/Session.cs`
  - `backend/Platform.Api/Security/IdentityAccess/` (`IdentityAccessActions.cs`, `IdentitySessionAccessRegistration.cs`, `IdentitySessionSubjectProvider.cs`, `SessionSelfServicePolicy.cs`) and `backend/Platform.Api/Program.cs` (ACC-05 alignment, #185 and #200)
  - `backend/Platform.Identity.Tests/Controllers/SessionControllerTests.cs`
  - `backend/Platform.Identity.Tests/Services/Audit/IdentityAuditProducerTests.cs`
  - `backend/Platform.Identity.Tests/Integration/Audit/IdentityAuditIntegrationTests.cs`
  - `docs/components/audit/CONTRACTS.md`
  - `backend/Platform.Identity.Tests/Middleware/SessionCheckMiddlewareTests.cs`
  - `backend/Platform.Identity.Tests/Integration/Persistence/Sessions/SessionManagerTests.cs`
  - `backend/Platform.Identity.Tests/Integration/Persistence/Sessions/SessionManagerValidationTests.cs`
  - `backend/Platform.Identity.Tests/Integration/Persistence/Sessions/SessionManagerListForUserTests.cs` (US-14)
  - `backend/Platform.Identity.Tests/Services/Accounts/ChangeAccountStatusTests.cs`
  - `backend/Platform.Identity.Tests/Integration/Sessions/SessionReviewRevokeIntegrationTests.cs`
  - `docs/IDN-07-SESSION-REVIEW-REVOKE.md`
  - Pull request: [#129](https://github.com/owlCoder/security-lab/pull/129).

- Run instructions (the integration tests start PostgreSQL with Testcontainers, so Docker must be running):

  ```bash
  dotnet test backend/Platform.Identity.Tests/Platform.Identity.Tests.csproj \
    --filter "FullyQualifiedName~SessionControllerTests|FullyQualifiedName~SessionCheckMiddlewareTests|FullyQualifiedName~SessionManagerTests|FullyQualifiedName~SessionManagerValidationTests|FullyQualifiedName~SessionManagerListForUserTests|FullyQualifiedName~SessionReviewRevokeIntegrationTests|FullyQualifiedName~IdentityAuditProducerTests|FullyQualifiedName~IdentityAuditIntegrationTests"
  ```

- Tests and results:

  - `SessionControllerTests` use a mocked `ISessionManager` to test controller behavior and authorization branches.
  - `IdentityAuditProducerTests` verify session-revoke audit event shape and that producer methods do not accept or write credential material.
  - `IdentityAuditIntegrationTests` cover the real login-and-revoke HTTP flow and persistence of `auth.session.revoked` with the request correlation ID, using the shared PostgreSQL Testcontainers database and restricted Audit runtime role.
  - `SessionManagerTests` and `SessionManagerValidationTests` use the real `SessionManager` on the shared PostgreSQL host, with a mocked clock, to test ownership, revocation, expiration, inactivity and projection behavior.
  - `SessionCheckMiddlewareTests` test the middleware branches with a mocked `ISessionManager`.
  - `SessionReviewRevokeIntegrationTests` send real HTTP requests through the whole pipeline to the real `SessionManager` and PostgreSQL. They confirm that no session is `401 session_invalid`, a valid session without permission is `403`, a revoked session is `401` on its next request (also in the `Production` environment) while the caller's other sessions stay valid, and another user's handle is `404`. `ProtectedRoute_AccountBlockedWhileInactiveSessionIsRevoked_Returns401SessionInvalid` deterministically races a real IDN-03 status-store transaction against inactivity revocation and verifies the request remains `401`. The `403` route is the IDN-03 admin endpoint `PUT /api/admin/accounts/{id}/status`.
  - To check that these tests can fail, `Session.IsActiveAt` was temporarily changed to ignore revocation; four of the nine tests failed, and the change was reverted.
  - `Platform.Identity.Tests` (`dotnet test backend/Platform.Identity.Tests/Platform.Identity.Tests.csproj`) on 2026-11-29 (US-14 after merging US-19 #291, with Docker): 835 passed, 0 failed, 0 skipped; `dotnet build backend/SecurityLab.slnx` passed.
  - The runtime application and the `SessionManager` integration tests both use PostgreSQL; the tests replace only the clock.

- Scope of the end-to-end evidence:

  - The integration tests cover the routes of this component (`/api/auth/*`) and the IDN-03 admin route. Routes guarded by the ACC-05 `[RequireAccess]` middleware (for example REV-05 revision approval) resolve the caller through `RevisionSessionSubjectProvider`, which calls the same `ISessionManager.ValidateAsync`. Their 401 and 403 behavior is covered by `ReviewAuthorizationTests` (REV-05), which uses a test session manager, so it was run but not changed here.

- Decision on `MfaPending` sessions (IDN-06):

  - The list shows only `Active` sessions. The user story asks for the sessions the user currently has access from, and an `MfaPending` session (password accepted, TOTP code not yet given) has no access to any protected route. `SessionInfo` and the frontend stay unchanged.
  - US-19 adds one exception to "no access to any protected route": for a role that must use MFA, an `MfaPending` session may call `mfa/enroll/required`, `mfa/enroll/required/confirm` and `mfa/verify` to set up and confirm the second factor. See `docs/components/identity/ADR-US-19-mfa-role-policy.md`.
  - Such a session is not listed and cannot be revoked from the list. It ends when it expires, when its shorter MFA-pending inactivity timeout passes (US-14), when the user completes the second factor (it becomes `Active` and is listed), or when the MFA lockout revokes it after too many wrong codes.
