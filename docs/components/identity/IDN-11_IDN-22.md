# Project component: IDN-11 session identifier rotation, IDN-22 personal login history search

**Team:** 09

**Students:** David Blagojević, Luka Suković, Stefan Grujić, Filip Milošević, Vojin Čakan, Luka Jeremić, Filip Novaković (contributions in [Evidence of work](#evidence-of-work))

**Specification requirements:** IDN-11 (core), IDN-22 (extended). Related: SEC-01, SEC-03, SEC-04, SEC-05, AUD-01, AUD-03, AUD-04, AUD-10, AUD-11, AUD-19, OPS-07, OPS-09. Depends on IDN-02 and IDN-06 (Team 1: login, session check, MFA), IDN-03 and IDN-07 (Team 2: account status, session review) and AUD-01 (Team 12: audit records).

| ID | Level | Requirement | Acceptance criterion | State |
|-|-|-|-|-|
| IDN-11 | core | Session identifier rotation | After a login or a change of the privilege level the session identifier changes; the previous identifier is rejected. | implemented and integrated (password login and MFA; OIDC login see [Known limitations](#known-limitations)) |
| IDN-22 | extended | Search of the personal login history | Only the caller's own events are filtered, with sensitive data masked. | implemented and integrated |

## Responsibilities and boundaries

- Processes and user scenarios:
  - **IDN-11, login:** a successful `POST /api/auth/login` always creates a new session (Team 1). Before the new cookie is written, `PreviousSessionRetirement` revokes the session of the cookie the browser brought, whoever owned it (a planted cookie of an attacker too), and audits it as `session.rotated` with the trigger `login`. Without a written audit record the new session is revoked too and the login answers `503` (AUD-10).
  - **IDN-11, privilege change:** when MFA is turned on with the password step-up (`POST /api/auth/mfa/enroll/confirm`, IDN-18 interpretation), Team 1's `MfaService.ConfirmEnrollAsync` calls `ISensitiveChangeSessionRotation` inside its transaction, and `SensitiveChangeSessionRotation` asks `SessionRotationService` to replace the token of the current session there. MFA, its audit record, the rotation and `session.rotated` are committed together (#485, #498). The old cookie is rejected, the new one gets a fresh CSRF token, and the absolute expiry is kept. A refused rotation rolls everything back: `503 mfa_unavailable`, MFA stays off and the old cookie stays valid. After the second factor at login (`mfa/verify`) Team 1's `MfaService` replaces the `MfaPending` session itself (see [Decisions](#decisions)).
  - **IDN-22:** a signed-in user opens "Istorija prijava" (`/login-history`), filters their own logins by period and outcome and pages through them. `GET /api/auth/login-history` takes the subject only from the server session, validates the filter before any read, reads only that account's `auth.login` events from the audit store and returns the time, the outcome and a masked source address.
- Contracts with other modules:

  | Contract | Direction | Implementation |
  |-|-|-|
  | `IRotateSessionUseCase` | we provide | `SessionRotationService`; called by `SensitiveChangeSessionRotation` and the privilege change hook |
  | `ISearchLoginHistoryUseCase` | we provide | `LoginHistoryService`; called by `LoginHistoryController` |
  | `IPreviousSessionRetirement` | we provide (host) | `PreviousSessionRetirement`; called by `AuthController.Login` (Team 1, agreed in #425) |
  | `ISessionPrivilegeChangeRotation` | we provide (host) | `SessionPrivilegeChangeRotation`: rotation in its own transaction; no HTTP caller since #498, kept for a future password or role change |
  | `ISensitiveChangeSessionRotation` (in `Platform.Identity`) | we provide (host) | `SensitiveChangeSessionRotation`: rotation in the caller's transaction, returns `RotatedSession` or `null` (#485); called by `MfaService.ConfirmEnrollAsync` (Team 1, #498) |
  | `ISessionRotationStore` | we use | `IdentitySessionRotationStore` over `identity.sessions` (Team 1), no schema change; `InMemorySessionRotationStore` for unit tests |
  | `ISessionTokenGenerator` | we use | `CryptoSessionTokenGenerator`: `RandomNumberGenerator`, 32 bytes, Base64Url, SHA-256 hash (same token format as `Platform.Identity`) |
  | `ISessionSecurityAuditWriter` | we use | `AuditSessionSecurityAuditWriter` -> `ITrustedAuditWriter` (Team 12), event `session.rotated`; in a caller's transaction `ITransactionalAuditWriter` (#485) |
  | `ILoginHistorySource` | we use | `AuditLoginHistorySource` -> `IAccountLoginEventReader` (our reader in `Platform.Audit`, agreed with Team 12 in #326) |
  | `IIdentityContext`, `ISessionStore` | we use | Team 1: the caller from the validated session; revocation of the incoming session on login |

  `Platform.SessionSecurity` references no other `Platform.*` module (checked by a test). Adapters, DI registration, the controller, the Access policy and the rate limit live in the API host, in `backend/Platform.Api/Modules/SessionSecurity/`.
- Implementation status: everything in the table above is implemented, registered in the API host and merged into `main`, including the React page. Remaining limitations are listed in [Known limitations](#known-limitations).

## Component architecture

```mermaid
flowchart LR
  subgraph FE["Frontend - React, Team 09"]
    UI["LoginHistoryPage - /login-history"]
  end

  subgraph HOST["Platform.Api - host"]
    AC["AuthController - login, mfa/enroll/confirm - Team 1"]
    SCM["SessionCheckMiddleware, Access - Team 1, Team 3"]
    MFA["MfaService - VerifyAsync replaces MfaPending session, ConfirmEnrollAsync - Team 1"]
    subgraph SSH["Modules/SessionSecurity - Team 09"]
      RET["PreviousSessionRetirement"]
      SCR["SensitiveChangeSessionRotation - caller transaction"]
      HOOK["SessionPrivilegeChangeRotation - no caller yet"]
      HC["LoginHistoryController - GET /api/auth/login-history"]
      POL["LoginHistoryReadPolicy, rate limit 30/min"]
      SA["IdentitySessionRotationStore"]
      AA["AuditSessionSecurityAuditWriter"]
      HA["AuditLoginHistorySource"]
    end
  end

  subgraph CORE["Platform.SessionSecurity - Team 09, no Platform references"]
    RS["SessionRotationService"]
    LH["LoginHistoryService"]
    PORTS["Ports: ISessionRotationStore, ISessionTokenGenerator, ISessionSecurityAuditWriter, ILoginHistorySource"]
    DOM["Domain: Result, codes, LoginHistoryQueryValidator, SourceAddressMasker"]
    GEN["CryptoSessionTokenGenerator"]
  end

  subgraph T1["Platform.Identity - Team 1"]
    SESS[("identity.sessions")]
    ACC[("identity.accounts")]
  end

  subgraph T12["Platform.Audit - Team 12"]
    TW["ITrustedAuditWriter, ITransactionalAuditWriter"]
    RD["PostgresAccountLoginEventReader - Team 09"]
    AUD[("audit.audit_events")]
  end

  UI -->|"filter, no userId"| SCM --> HC
  HC --> POL
  HC --> LH --> HA --> RD --> AUD
  AC -->|login| RET
  AC -->|"mfa/verify, mfa/enroll/confirm"| MFA
  MFA -->|"MFA turned on, same transaction"| SCR --> RS
  HOOK --> RS
  RS --> PORTS
  RS --> GEN
  LH --> DOM
  SA -->|implements| PORTS
  AA -->|implements| PORTS
  HA -->|implements| PORTS
  SA --> SESS & ACC
  RET --> SESS
  RET --> AA
  AA --> TW --> AUD
  MFA --> SESS
  SCM --> SESS
```

Layers inside `backend/Platform.SessionSecurity`:

- `Contracts/`: ports and public records (`IRotateSessionUseCase`, `ISearchLoginHistoryUseCase`, `ISessionRotationStore`, `ISessionTokenGenerator`, `ISessionSecurityAuditWriter`, `ILoginHistorySource`, requests and results).
- `Domain/`: pure rules and constants (`Result`, `Result<T>`, `ResultCodes`, `RotationTrigger`, `SessionPrivilegeLevel`, `SessionRotationCodes`, `LoginHistoryCodes`, `LoginHistoryLimits`, `LoginHistoryQueryValidator`, `SourceAddressMasker`).
- `Application/`: `SessionRotationService`, `LoginHistoryService`. They depend only on `Contracts` and `Domain`.
- `Infrastructure/`: `CryptoSessionTokenGenerator`, and `InMemorySessionRotationStore` and `InMemoryLoginHistorySource` for unit tests.

Host part (`backend/Platform.Api/Modules/SessionSecurity/`): `Sessions/` (store adapter, hash and level mapping), `Audit/` (audit adapter and code mapping), `LoginHistory/` (controller, request parser, Access action and policy, rate limit, source adapter), `Rotation/` (login retirement, privilege change hook), `SessionSecurityModule.AddSessionSecurity()` (one call in `Program.cs`).

Frontend part (`frontend/src/`): `pages/LoginHistoryPage.tsx`, `components/loginHistory/` (filters, table, fixed Serbian messages), `api/loginHistory.ts`, `types/loginHistory.ts`; link "Istorija prijava" in `AppShell`.

## Data flow diagram

Owners: login, session check, MFA and the session and account stores belong to Team 1; the audit store belongs to Team 12; rotation and history search belong to Team 09.

```mermaid
flowchart LR
  E1["E1 User - browser"]
  E2["E2 Attacker - knows or planted an old session ID"]

  subgraph TB1["TB1 Server zone - every check on the server; cookie, CSRF token and filter from the browser are untrusted"]
    P1(("1 Login - Team 1"))
    P2(("2 Session check and Access - Team 1, Team 3"))
    P3(("3 Rotate session - Team 09"))
    P4(("4 Search login history - Team 09"))
    P5(("5 MFA enrollment confirm - Team 1"))
  end

  subgraph TB2["TB2 Data zone - PostgreSQL"]
    D1[("D1 Accounts: password hash, status - Team 1")]
    D2[("D2 Sessions: token hash, level, absolute expiry, revoked at - Team 1")]
    D3[("D3 Audit events - Team 12")]
  end

  E1 -->|"F1 e-mail, password, old cookie, CSRF token"| P1
  P1 -->|"F2 new ID only in the cookie: HttpOnly, Secure, SameSite=Strict"| E1
  P1 <-->|"F3 password hash and status"| D1
  P1 -->|"F4 revoke the session of the old cookie"| D2
  P1 -->|"F5 auth.login with source address; session.rotated trigger login"| D3
  E1 -->|"F6 TOTP code after password step-up"| P5
  P5 -->|"F7 privilege changed, in the enrollment transaction"| P3
  P3 <-->|"F8 replace token hash in the same row, same absolute expiry"| D2
  P3 <-->|"F9 account FOR SHARE - a blocked account is not rotated"| D1
  P3 -->|"F10 session.rotated in the same transaction - no token, hash or handle"| D3
  P5 -->|"F11 new cookie and CSRF token, or 503 and the old cookie unchanged"| E1
  E1 -->|"F12 request with cookie"| P2
  E2 -->|"F13 request with old or planted ID"| P2
  P2 <-->|"F14 lookup by token hash"| D2
  P2 -->|"F15 401 - revoked or unknown ID, no content"| E2
  P2 -->|"F16 identity of the confirmed user"| P4
  E1 -->|"F17 filter: from, to, outcome, page, pageSize - no userId"| P4
  P4 <-->|"F18 auth.login events of this account only, at most 50 per page"| D3
  P4 -->|"F19 time, outcome, masked address"| E1
```

Trust boundaries:

| Boundary | Rule |
|-|-|
| TB1, browser and server | The cookie, the CSRF token and the history filter are untrusted. The subject never comes from the request (`?userId=` is ignored); the filter is parsed and validated on the server; the new token goes only into the session cookie (`HttpOnly`, `Secure`, `SameSite=Strict`, owned by Team 1). An old or planted session ID gets a generic `401` without content. Every error carries only a stable `code`. |
| TB2, server and stores | Only the SHA-256 hash of a token is stored. The account filter of the history is part of the SQL query, before sorting and paging. Audit records hold no token, hash, handle or chain ID; the full source address stays in the audit store and is masked before it leaves the server. |

### Order of checks: rotation (IDN-11, `SessionRotationService`)

1. Missing token, subject or correlation ID, unknown trigger, or a new level of `PreAuthentication`: `InvalidRequest`, nothing is read or audited. A cancelled request: `Cancelled`.
2. Session not found by the token hash: `SessionNotFound`.
3. Session revoked: `SessionRevoked`. Session at or past its absolute expiry: `SessionExpired`.
4. Subject check: a `Login` may start from a pre-authentication session or a session of the same subject; every other trigger needs a session of the same subject. Otherwise `SubjectMismatch`.
5. New token from the CSPRNG, then the atomic rotation in the store. The Identity adapter locks the account (`FOR SHARE`) before the session (`FOR UPDATE`), checks the session again (another rotation, revocation, absolute or inactivity expiry) and replaces the token hash in the same row. The handle, `CreatedAt` and `ExpiresAt` stay, so a rotation never extends the lifetime and a handle listed in IDN-07 still revokes the session.
6. The rotation is audited; only then is the new token returned. If the audit fails, the session is revoked and the result is `AuditFailed`; the new token never leaves the server.

Every rejection after step 1 except `Cancelled` is audited with its code as the outcome. The client gets the same generic answer for every rejection.

### Order of checks: login history (IDN-22)

1. Access (`identity.loginhistory.read`, `LoginHistoryReadPolicy`): missing, unknown, revoked, expired or `MfaPending` session, or a blocked or archived account: `401`.
2. Rate limit: more than 30 requests per minute from one client address: `429` (SEC-04). `UseIdentityRateLimiting()` runs after `UseAccessControl()`, so only requests with a valid session count.
3. Request parser: a value that is not ISO 8601 or a small number, or an unknown outcome: `400 invalid_request`.
4. Missing bounds are filled in on the server: `to = now`, `from = to - 30 days` (OPS-09).
5. `from > to`: `400 invalid_time_range`. Range over 90 days: `400 range_too_large`. `page < 1`: `400 invalid_page`. `pageSize` outside 1 to 50: `400 invalid_page_size`.
6. The source is called with the account from the session; results are newest first; addresses are masked. A valid filter without matches is `200` with an empty list.

In steps 1 to 5 the audit store is never read.

## Security requirements

- Server-side access checks: the history subject comes only from `IIdentityContext` (the validated session); `SearchLoginHistoryQuery` has no user field and the endpoint has no user parameter (SEC-01, IDOR). The route has its own Access action and policy (default deny, ACC-05). The privilege change hook accepts only an `Active` session and only the triggers `ReauthenticatedForSensitiveChange` and `RoleChanged`, so it cannot be used to skip the second factor. `ISensitiveChangeSessionRotation` also rotates only an `Active` session of the given user, and only in the transaction of the caller's database context.
- Input validation and sensitive data: the filter is parsed (format, length) and validated against `LoginHistoryLimits` before any read (SEC-04, SEC-05); the reader refuses more than 100 rows per call (#326). Tokens come only from `RandomNumberGenerator`; only their SHA-256 hash is stored. Records that hold a token, hash, chain ID or full address override `ToString()` (AUD-03). IPv4 addresses are masked to `203.0.113.*`, IPv6 to the first four groups, an invalid or non-canonical address to `*` (AUD-19). Audit is fail-closed (AUD-10). Responses carry `Cache-Control: no-store`.
- Negative scenarios: see the test scenarios below. Every requirement has positive and negative tests in unit, database and HTTP form.

### Threats, controls, tests and evidence

| Threat | Control | Tests | Evidence |
|-|-|-|-|
| Session fixation: an attacker plants a known session ID before the login | The session of the incoming cookie is revoked on login; the login always creates a new session | `Login_WithPlantedCookieOfAnotherAccount_ShouldRejectThePlantedCookie_AndAcceptTheNewOne`, `LoginWithMfa_WithPlantedCookie_ShouldRejectThePlantedAndPendingCookies_AndAcceptTheActiveOne` | HTTP + PostgreSQL, passed |
| Reuse of the old ID after a privilege change | New token after MFA is turned on; old one rejected | `MfaEnrollConfirm_AfterPasswordStepUp_ShouldRejectTheOldCookie_AndAcceptTheNewOne`, `RotateCurrentSession_AfterPrivilegeChange_ShouldRejectTheOldCookie_AndAcceptTheNewOne` | HTTP + PostgreSQL, passed |
| Two requests rotate the same old ID at once | Account and session row locks; exactly one wins | `RotateAsync_TwoRequestsWithSameOldToken_ShouldRotateExactlyOnce`, `RotateAsync_WhenTwoRequestsUseSameOldToken_ExactlyOneSucceeds` | PostgreSQL and unit, passed |
| A rotated session escapes logout or blocking | Same row and handle; block holds the account lock | `RotateCurrentSession_ThenLogoutOnTheNewCookie_ShouldRejectTheNewCookie`, `RotateCurrentSession_ThenAccountIsBlocked_ShouldRejectBothCookies`, `RotateAsync_AccountBlockedDuringRotation_ShouldLeaveNoActiveSession` | HTTP + PostgreSQL, passed |
| Endless session through repeated rotation | Absolute expiry kept; expired or inactive session not rotated | `RotateCurrentSession_WithAnOldSession_ShouldKeepItsAbsoluteExpiry`, `RotateAsync_ActiveSession_ShouldKeepAbsoluteExpiry`, `RotateAsync_SessionPastActivityTimeout_ShouldReturnExpired_AndRejectNewToken` | HTTP + PostgreSQL, passed |
| Rotation or retirement without an audit trail | Fail-closed: no record, no usable session | `Login_WhenTheRotationAuditFails_ShouldReturn503_AndLeaveNoUsableSession`, `MfaEnrollConfirm_WhenTheRotationAuditFails_ShouldReturn503_KeepTheCookie_AndChangeNothing`, `Rotate_AuditUnavailable_ShouldReturnAuditFailed_AndIssueNoToken` | HTTP + PostgreSQL, passed |
| Secrets in the audit trail or the response | No token, hash or handle in records; token only in the cookie | `Login_WithPlantedCookie_ShouldAuditTheRotationOfTheAccountThatLoggedIn_WithoutTokenOrHandle`, `Rotate_ActiveSession_ShouldStoreNoTokenHashOrHandleInAudit`, `RotateAsync_AuditEntriesAndResults_DoNotContainTokensHashesOrChainId` | PostgreSQL and unit, passed |
| Predictable session ID | CSPRNG, 256 bits | `Generate_ReturnsBase64UrlTokenWith256Bits`, `Generate_ThousandTokens_AreAllUnique` | unit, passed |
| IDOR on the login history | Subject from the session; account filter in SQL | `GetLoginHistory_QueryNamesUserB_ShouldStillReturnOnlyUserA`, `GetLoginHistory_UserAHasEvents_ShouldReturnOnlyOwnEventsNewestFirst`, `ReadAsync_AccountB_DoesNotSeeEventsOfAAtTheSameTime` | HTTP + PostgreSQL, passed |
| Leak of the full address or of the failure reason | Masking on the server; response allowlist | `GetLoginHistory_EventHasSourceAddress_ShouldReturnMaskedAddressOnly`, `GetLoginHistory_FailedAndAddressedEvents_ShouldReturnNoUserIdTokenOrReasonCode`, `SourceAddressMaskerTests` | HTTP + PostgreSQL and unit, passed |
| Query abuse (huge ranges or pages, flooding) | 90 days, 50 per page, 100 per read, 30 requests per minute | `GetLoginHistory_InvalidFilter_ShouldReturn400WithStableCode`, `GetLoginHistory_PageSizeAtOrAboveLimit_ShouldReturnExpectedStatus`, `GetLoginHistory_After30RequestsInAMinute_ShouldReturn429`, `ReadAsync_WithInvalidPaging_ReturnsInvalid` | HTTP + PostgreSQL, passed |
| History read without a valid session | Access policy before the controller | `GetLoginHistory_WithoutValidSession_ShouldReturn401_AndCallNoSource`, `GetLoginHistory_MfaPendingSession_ShouldReturn401_AndCallNoSource`, `GetLoginHistory_BlockedOrArchivedAccount_ShouldReturn401_AndCallNoSource` | HTTP + PostgreSQL, passed |

Evidence: run on 2026-12-04 against `main` `41ba45a` with #479 applied; results in [Tests and results](#tests-and-results).

### Test scenarios (specification 8.1)

| Requirement ID | Precondition | Action | Expected | Evidence (test) |
|-|-|-|-|-|
| IDN-11 #1 | Account A has a session cookie from an earlier login | Login again; send the earlier cookie | `200` with a new, different session cookie; earlier cookie `401` | `Login_WithCookieOfAnEarlierLogin_ShouldRejectThePreviousCookie_AndAcceptTheNewOne` |
| IDN-11 #2 | Attacker's valid cookie planted in A's browser | A logs in; the planted cookie is sent again | Planted cookie `401`, new cookie `200` | `Login_WithPlantedCookieOfAnotherAccount_ShouldRejectThePlantedCookie_AndAcceptTheNewOne` |
| IDN-11 #3 | A signed in, MFA enrollment started with the password | Confirm with a valid TOTP code; send the old cookie | `200` with a new cookie; old cookie `401` | `MfaEnrollConfirm_AfterPasswordStepUp_ShouldRejectTheOldCookie_AndAcceptTheNewOne` |
| IDN-11 #4 | Rotated session | Request with the new cookie | `200` | `RotateCurrentSession_AfterPrivilegeChange_ShouldRejectTheOldCookie_AndAcceptTheNewOne` |
| IDN-11 #5 | Rotated session | Logout, or the account is blocked | Neither cookie works | `RotateCurrentSession_ThenLogoutOnTheNewCookie_ShouldRejectTheNewCookie`, `RotateCurrentSession_ThenAccountIsBlocked_ShouldRejectBothCookies` |
| IDN-11 #6 | One active session | Two rotations with the same old token in parallel | Exactly one `Rotated` | `RotateAsync_TwoRequestsWithSameOldToken_ShouldRotateExactlyOnce` |
| IDN-11 #7 | Session created earlier, with absolute expiry E | Rotation | New cookie and session still end at E | `RotateCurrentSession_WithAnOldSession_ShouldKeepItsAbsoluteExpiry` |
| IDN-11 #8 | Audit store refuses `session.rotated` | Login with a planted cookie; MFA confirm | Login: `503`, no usable session. MFA confirm: `503`, everything rolled back, the old cookie still works | `Login_WhenTheRotationAuditFails_ShouldReturn503_AndLeaveNoUsableSession`, `MfaEnrollConfirm_WhenTheRotationAuditFails_ShouldReturn503_KeepTheCookie_AndChangeNothing` |
| IDN-11 #9 | Rotation done | Read the audit row | Trigger present; no token, hash or handle | `MfaEnrollConfirm_AfterPasswordStepUp_ShouldAuditTheReauthRotation_WithoutTokenOrHandle` |
| IDN-22 #1 | A and B have logins in the same period | A reads the history | Only A's events, newest first | `GetLoginHistory_UserAHasEvents_ShouldReturnOnlyOwnEventsNewestFirst` |
| IDN-22 #2 | As #1 | A sends `?userId=<B>` or `?subjectId=<B>` | Still only A's events | `GetLoginHistory_QueryNamesUserB_ShouldStillReturnOnlyUserA` |
| IDN-22 #3 | Events on and just outside the bounds | Filter by period and outcome | Exact subset, bounds inclusive | `GetLoginHistory_EventsOnAndJustOutsideBounds_ShouldReturnOnlyEventsOnBounds`, `SearchAsync_WhenPeriodAndOutcomeAreGiven_ReturnsExactSubset` |
| IDN-22 #4 | Signed in | Range over 90 days, `page=0`, `pageSize=51`, `from=yesterday` | `400` with a stable code | `GetLoginHistory_InvalidFilter_ShouldReturn400WithStableCode`, `GetLoginHistory_PageSizeAtOrAboveLimit_ShouldReturnExpectedStatus` |
| IDN-22 #5 | Event with source address `203.0.113.45` | Read the history | `203.0.113.*`; no user ID, token or reason code | `GetLoginHistory_EventHasSourceAddress_ShouldReturnMaskedAddressOnly`, `GetLoginHistory_FailedAndAddressedEvents_ShouldReturnNoUserIdTokenOrReasonCode` |
| IDN-22 #6 | No, unknown, revoked, expired or `MfaPending` session | Read the history | `401`, the audit store is not read | `GetLoginHistory_WithoutValidSession_ShouldReturn401_AndCallNoSource`, `GetLoginHistory_RevokedOrExpiredSession_ShouldReturn401_AndCallNoSource` |
| IDN-22 #7 | The only event is outside the range | Valid filter | `200`, empty list | `GetLoginHistory_OnlyEventIsOutsideRange_ShouldReturnEmptyList` |

All scenarios passed on 2026-12-05 (see below).

## Decisions

- **What a privilege change is** (the specification does not define it): login, completed second factor (IDN-06), re-authentication for a sensitive change (IDN-18) and a role change that affects the session (`RotationTrigger`). On the platform today: login (`PreviousSessionRetirement`), second factor at login (Team 1's `MfaService`), and turning MFA on after the password step-up (`MfaService.ConfirmEnrollAsync` through `ISensitiveChangeSessionRotation`, #498). There is no endpoint for a password change or a role change yet; when one is added, it calls `ISensitiveChangeSessionRotation` if it commits its change in a database transaction, otherwise the hook `ISessionPrivilegeChangeRotation` with `ReauthenticatedForSensitiveChange` or `RoleChanged`.
- **MFA at login is rotated by Team 1:** `MfaService.VerifyAsync` revokes the `MfaPending` session and issues a new `Active` session in the same transaction as its audit record. Calling our hook as well would rotate twice; the hook therefore refuses `MfaPending` sessions and the `MfaCompleted` and `Login` triggers.
- **Login retires the old session instead of rotating it:** Team 1 already creates a new session on every login, so only the session of the incoming cookie has to be revoked. It is audited on the account that logged in, whoever owned the old session.
- **Rotation in the same row:** `identity.sessions` has no chain column, so the chain is the session handle and a rotation replaces the token hash in place. "Pending activation" is logical: the new hash is stored, but the new token leaves the server only after the audit record is written; on any failure the session is revoked. `RevokeChainAsync` revokes only that session (IDN-07), `RevokeAllForSubjectAsync` all sessions of the subject (IDN-03).
- **Lock order:** account `FOR SHARE`, then session `FOR UPDATE`, as in Team 1's status change, so a rotation and a block cannot deadlock and no session outlives a block.
- **Rotation in a caller's transaction (#485):** a sensitive change confirmed by re-authentication (turning MFA on) must be committed together with its rotation. `SensitiveChangeSessionRotation` puts the caller's transaction into the scoped `SessionRotationTransaction` only while it runs. The store then opens and commits no transaction of its own, requires that transaction to be the context's current one and rotates only an `Active` session; the audit adapter writes `session.rotated` through `ITransactionalAuditWriter` in it. Every other rotation finds the holder empty and keeps its own transaction and the trusted writer. A refused rotation returns `null`; its rejection record is rolled back with the caller, who records the failure of its own change (`auth.mfa.enabled` Failure `session_rotation_failed`, Team 1). After a failed audit write in the caller's transaction (which PostgreSQL may have aborted), nothing else runs in it: later audit writes are skipped and the chain cleanup is left to the caller's rollback, so the port returns `null` instead of raising `current transaction is aborted`.
- **Absolute expiry:** never extended by a rotation; the new cookie gets the old absolute expiry. A session past its inactivity timeout (US-14) is treated as expired.
- **Concurrent rotations:** exactly one succeeds; the others get `RotationConflict` or `SessionNotFound`, and the client a generic `401`.
- **History limits:** at most 90 days per query (30 by default), at most 50 per page (20 by default) in `LoginHistoryLimits`; at most 100 per read in `IAccountLoginEventReader.MaxTake` (#326); 30 requests per minute per client address.
- **Source address:** the full address is stored in the `auth.login` record as the `sourceAddress` detail (#255) and masked only on read, so the audit stays complete and the user never sees it.
- **#323, no exceptions:** our code uses no `throw` and only one `catch`, described below. Failures are values (`Result`, `Result<T>`, typed results with stable codes), cancellation is the `Cancelled` code, and invalid input is `InvalidRequest`. An error raised by code of another team (EF Core, Npgsql, the Audit module) during a rotation is not intercepted: it reaches the host, which answers `500` without content. This stays fail-closed, because the database transaction is rolled back and a new token is returned only after its audit record was written. The one exception is the history read (#326): `AuditLoginHistorySource`, our adapter, catches a database error of Team 12's reader (`DbException`, which includes Npgsql's, `TimeoutException`, and the `InvalidOperationException` in which the EF Core execution strategy wraps either of them, as for a closed connection or a command timeout), as `RESULT-PATTERN.md` allows for technical errors of a dependency, and returns `LoginHistoryCodes.Unavailable`; the controller answers `503 login_history_unavailable` without detail, and only the error type is logged. A history that cannot be read is never shown as an empty one. Cancellation propagates, also when the database reports it as an error, and any other error still gives `500`. `Platform.Audit` itself is not changed. Tests simulate the database error with the exception the dependency raises.

## Evidence of work

- Pull requests (all into `main`):

  | PR | Author | Content |
  |-|-|-|
  | #131 | David Blagojević | Module skeleton and all contracts |
  | #180 | David Blagojević | IDN-11 rotation service, in-memory store, token generator |
  | #184 | Luka Suković | IDN-22 history service, validator, address masker |
  | #217 | Luka Suković | Style alignment of IDN-22 with the module conventions |
  | #229 | Vojin Čakan, David Blagojević | Registration of the module in the API host |
  | #254 | Stefan Grujić | `IdentitySessionRotationStore` over `identity.sessions`, PostgreSQL tests |
  | #255 | Filip Milošević | `session.rotated` and `sourceAddress` in the Team 12 catalog, audit adapter |
  | #220 | Filip Novaković | React page "Istorija prijava" |
  | #317 | Luka Jeremić | `IAccountLoginEventReader` in `Platform.Audit` |
  | #351 | Luka Jeremić | `GET /api/auth/login-history`, source adapter, Access policy, rate limit |
  | #424 | Vojin Čakan, Luka Suković | Login retirement, privilege change hook, absolute expiry in the cookie, HTTP tests |
  | #475 | David Blagojević | #323: `Result` types, no exceptions in the module, adapters and tests |
  | #479 | David Blagojević | Rotation after MFA enrollment (IDN-18), reader limit (#326) |
  | #222 | David Blagojević | This document and the IDN-11 parts of the Team 1 documents |
  | #514 | David Blagojević | #485: rotation and `session.rotated` in the caller's transaction (`ISensitiveChangeSessionRotation`) |
  | #515 | David Blagojević | #326: `503` when the login history cannot be read from the audit database |

- Run instructions:

  ```powershell
  # Build (warnings are errors) and run the tests
  dotnet build backend/SecurityLab.slnx --configuration Release
  dotnet test backend/Platform.Tests --configuration Release --filter "FullyQualifiedName~SessionSecurity"
  # Needs Docker (Testcontainers starts PostgreSQL)
  dotnet test backend/Platform.Identity.Tests --configuration Release --filter "FullyQualifiedName~SessionRotation|FullyQualifiedName~SessionFixation|FullyQualifiedName~LoginHistoryIntegration|FullyQualifiedName~LoginSourceAddress"
  # Reader tests need an isolated PostgreSQL (PowerShell 7.4, Docker)
  pwsh scripts/audit/test-postgres.ps1
  # Frontend
  cd frontend; npm ci; npx vitest run src/api/loginHistory.test.ts src/components/loginHistory
  ```

  Running the application: follow [DEVELOPMENT.md](../../DEVELOPMENT.md) (`.env`, `docker compose up -d db`, Audit database, `dotnet run --project backend/Platform.Api --urls http://localhost:5080`), then `cd frontend; npm run dev` (the dev server proxies `/api` to port 5080).

- Demo (reproducible, development accounts from `DEVELOPMENT.md`):
  1. Session fixation over HTTP with a real database: run the `Platform.Identity.Tests` command above with the filter `FullyQualifiedName~SessionFixation` and show the 17 passed tests (planted cookie, earlier login, MFA login, audit failure).
  2. In the browser, sign in as `student@example.com` and copy the value of the `SecurityLab.Session` cookie (developer tools, Application, Cookies).
  3. Open "Two-factor authentication" (`/account/mfa`), enter the password, scan the QR code and confirm with a code. The cookie value changes (IDN-11 / IDN-18).
  4. In the developer tools set the cookie back to the copied value and reload: the app answers `401` and returns to the login page. The old identifier is rejected.
  5. Sign in again (now with the code) and open "Istorija prijava" (`/login-history`): only own logins, newest first, the address masked (`127.0.0.*`, or `0:0:0:0::*` for `::1`); filter by period and outcome, page with "Sledeća".
  6. In the address bar call `/api/auth/login-history?userId=<another account id>`: still only own events. `?pageSize=51`: `400 invalid_page_size`. In a private window without a cookie: `401`.
  7. Show the `session.rotated` and `auth.login` rows in `audit.audit_events`: no token, hash or handle; the full address only in the audit store.
  8. Reset the demo account afterwards (MFA stays on): see "Reset the local identity database" in `DEVELOPMENT.md`.

### Tests and results

Run on 2026-12-05 (.NET 10 SDK), `main` `52812e6` (with #498) and the #326 `503` applied (the reader and frontend rows are from the run of 2026-12-04, their code did not change):

| Suite | Result |
|-|-|
| `Platform.Tests`, filter `SessionSecurity` (unit and host-level) | **374 passed**, 0 failed |
| whole `Platform.Tests` | 1096 passed, 33 skipped (other teams' database tests), 0 failed |
| our `Platform.Identity.Tests` (HTTP and PostgreSQL): `IdentitySessionRotationStoreTests` 34, `LoginHistoryIntegrationTests` 28, `SessionFixationIntegrationTests` 17, `SessionRotationAuditIntegrationTests` 7, `LoginSourceAddressIntegrationTests` 6, `SensitiveChangeSessionRotationIntegrationTests` 10 | **102 passed**, 0 failed |
| whole `Platform.Identity.Tests` | 1831 passed, 0 failed |
| `PostgresAccountLoginEventReaderTests` (isolated PostgreSQL) | **27 passed**, 0 failed |
| frontend `loginHistory.test.ts`, `LoginHistoryPage.test.tsx` (vitest) | **26 passed**, 0 failed |

`SessionSecurity` by class: IDN-11 `SessionRotationServiceTests` 34, `InMemorySessionRotationStoreTests` 25, `PreviousSessionRetirementTests` 10, `SessionPrivilegeChangeRotationTests` 10, `SensitiveChangeSessionRotationTests` 15, `AuditSessionSecurityAuditWriterTests` 25, `SessionRotationAuditMappingTests` 18, `SessionTokenHashConverterTests` 10, `SessionPrivilegeLevelMapperTests` 7, `CryptoSessionTokenGeneratorTests` 5; IDN-22 `LoginHistoryRequestParserTests` 41, `LoginHistoryServiceTests` 23, `SourceAddressMaskerTests` 20, `LoginHistoryQueryValidatorTests` 18, `LoginHistoryControllerTests` 18, `InMemoryLoginHistorySourceTests` 16, `AuditLoginHistorySourceTests` 21, `LoginHistoryReadPolicyTests` 13, `LoginHistorySessionSubjectTests` 2; shared `ContractsTests` 26, `ResultTests` 11, `SessionSecurityModuleTests` 6.

## Known limitations

- The privilege change hook `ISessionPrivilegeChangeRotation` has no HTTP caller since #498: the platform has no endpoint for a password change or a role change yet.
- Identity has no level above `Active`, so `SessionPrivilegeLevel.Elevated` is stored as `Active`.
- The rate limit of the history uses the client address as its key (the same partition as IDN-05), although it runs after the Access check and counts only requests with a valid session: users behind one NAT share 30 requests per minute.
- Only the password login (`POST /api/auth/login`) revokes the session of the incoming cookie. The OIDC login (IDN-08, `OidcLoginEvents`) writes a new session cookie without calling `IPreviousSessionRetirement`, so a cookie that was in the browser before an OIDC login stays valid.
- The history response has no total count; "Sledeća" stays enabled on a full last page and then shows an empty page.
- A database error of the rotation store gives `500` without content instead of a typed result (see [Decisions](#decisions)); the history read answers `503` (#326).
- `AuthController.Login` resolves `IPreviousSessionRetirement` through `HttpContext.RequestServices`; in the real host it is always registered, which the HTTP login tests (`Login_WithCookieOfAnEarlierLogin_...`, `Login_WithPlantedCookieOfAnotherAccount_...`) prove by running it.

## Next steps and external dependencies

- A future password change or role change endpoint (Team 1, ACC-03) calls `ISensitiveChangeSessionRotation` inside its transaction, or `ISessionPrivilegeChangeRotation` with `ReauthenticatedForSensitiveChange` or `RoleChanged`.
- The OIDC login (team for IDN-08) calls `IPreviousSessionRetirement` before it writes the session cookie, as `AuthController.Login` does.
- #326 is complete: Team 12 added the partial index for `auth.login` reads (`IndexAccountLoginEvents`, #374) and the reader fixture in `scripts/audit/test-postgres.ps1`; Team 09 added the read limit (`MaxTake = 100`, #479) and the `503` answer for a database error of the reader (in our adapter).
