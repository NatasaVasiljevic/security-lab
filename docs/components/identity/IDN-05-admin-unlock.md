# Project component: IDN-05, Administrator unlock of a locked account

**Team:** 4

**Student:** milanmilosev1 / [student ID]

**Specification requirements:** IDN-05 (administrator unlock of the temporary lockout), with support for ACC-05 (central access check), AUD-01 and AUD-03 (audit of a privileged change)

> *Kao administrator, želim da ručno otključam zaključan nalog, kako bih pomogao korisniku koji je legitimno blokiran.*

## Responsibilities and boundaries

- **Processes and user scenarios:**
  - An administrator clears the lockout of one account that [the IDN-05 lockout](IDN-05-lockout.md) has locked. An Active account can log in again right away, instead of waiting up to `LockoutMinutes`.
  - The unlock clears whichever lockout is active: the password lockout (`failed_login_count = 0`, `lockout_end = NULL` on `identity.accounts`), the MFA lockout (`mfa_failed_attempts = 0`, `mfa_locked_until = NULL` on `identity.mfa_credentials`, #270), or both. It does not change `status` (a lockout is separate from Blocked/Archived), and it does not create or revoke sessions. An account that is also Blocked or Archived therefore still cannot log in after the unlock.
  - The unlock and its audit record are committed in one transaction. Either both are stored or neither is, the same way IDN-03 status changes work.
  - Backend only. There is no frontend form in this component.
- **Contracts with other modules:**
  - **Access (ACC-05):** the route requires the action `account.unlock`. REV-05 (#85) already registers this action (System scope, privileged) with `RevisionActionPolicy` → `RevisionPermissions` → `IAdminDirectory`. This component reuses that single action id (`IdentityAccessActions.AccountUnlock = RevisionActions.UnlockAccount`) and does not register a second action or policy.
  - **Identity session:** `account.unlock` is in `IdentityAccessActions.IdentityOwned` and `SessionBound`. The subject comes from the validated session cookie (`IdentitySessionSubjectProvider`), and a missing or bad session gets the stable `401 session_invalid` from `SessionCheckMiddleware`.
  - **Audit:** a new catalog event type, `account.unlocked` (see [CONTRACTS.md](../audit/CONTRACTS.md)). It is written with `ITransactionalAuditWriter` in the same database transaction as the change.
  - **Persistence:** `IAccountStatusUnitOfWork.ClearLockoutAsync` and `ClearMfaLockoutAsync` (#270) in the IDN-03 store (`EfAccountStatusStore`). `ClearLockoutAsync` works on the row that `FindForUpdateAsync` reads with `SELECT … FOR UPDATE`. `ClearMfaLockoutAsync` then reads the account's `identity.mfa_credentials` row with `SELECT … FOR NO KEY UPDATE`, in the same transaction.
  - **Login (IDN-02 / IDN-05 lockout):** `ICredentialStore.ReserveAttemptAsync` now reports whether the attempt was charged, and `CredentialVerifier` refuses an attempt that was not charged (see the last rule below).
- **Implementation status:** done on branch `feature/IDN-05-admin-unlock`. Clearing the MFA lockout (#270) is done on branch `feature/IDN-05-unlock-mfa-lockout`.

## Component architecture

```mermaid
flowchart LR
  C[Administrator client] -->|POST /api/admin/accounts/id/unlock + session cookie + X-CSRF-TOKEN| CS[CsrfProtectionMiddleware US-15]
  CS -->|valid session, no valid token: 403 csrf_invalid| C
  CS --> SC[SessionCheckMiddleware]
  SC --> AC[Access middleware ACC-05]
  AC -->|account.unlock| P[RevisionActionPolicy -> RevisionPermissions -> IAdminDirectory]
  AC -->|allowed| CT[AdminAccountsController.Unlock]
  CT --> UC[UnlockAccount]
  UC -->|second-line check| AD[AdminOnlyAccountAdministrationDecision -> IAdminDirectory]
  UC --> ST[EfAccountStatusStore]
  ST --> D[(identity.accounts: failed_login_count, lockout_end)]
  ST --> M[(identity.mfa_credentials: mfa_failed_attempts, mfa_locked_until)]
  UC -->|same transaction| AU[ITransactionalAuditWriter]
  AU --> A[(audit.audit_events)]
  AC -->|denied| AW[Central access.denied writer]
  AW --> A
```

## Data flow diagram

![DFD: IDN-05 administrator unlock](diagrams/idn05-admin-unlock-dfd.png)

[Open the SVG to zoom or edit](diagrams/idn05-admin-unlock-dfd.svg).

How to read it:

- The rectangle outside the dashed frame is the external actor, circles are processes and cylinders are logical stores. Arrows show the data and the direction it moves.
- P1 is the central ACC-05 access check for `account.unlock`. P2 checks again that the caller is an administrator (second line) before it touches D2.
- `account.unlocked` carries the actor, the account id and `lockoutKind` (`password`, `mfa` or `both`) with `lockoutEnd` on success, or a `reasonCode` on a refusal, never an e-mail. A successful unlock and its record commit in one transaction; a refusal changes nothing and its record is written in a separate short transaction. P1 writes `access.denied` through the central ACC-05 writer, P2 writes `account.unlocked` through `ITransactionalAuditWriter`; both end in the same Audit log (D3).
- The stores are logical: D1 stands for the session and administrator data that ACC-05 and `IAdminDirectory` read. D2 holds both lockouts that the unlock clears: the password lockout in `identity.accounts` and the MFA lockout in `identity.mfa_credentials` (#270).

Trust boundary: the client is untrusted. The caller's identity comes only from the server-side session. Whether the caller is an administrator, whether the account exists and whether it is locked are all decided on the server.

## Behaviour (contract)

`POST /api/admin/accounts/{id:guid}/unlock`, no body, session cookie and `X-CSRF-TOKEN` required (US-15, see [`IDN-02_CSRF.md`](IDN-02_CSRF.md)).

| Case | HTTP | Body `code` | Audit (`account.unlocked`) |
|-|-|-|-|
| Admin unlocks an account with an active password lockout, MFA lockout or both, whatever its status (see the first rule) | 200 `{ id, unlocked: true }` | – | Success, actor = admin, `lockoutKind` = `password`, `mfa` or `both` (#270), `lockoutEnd` = the latest cleared value (UTC, ISO 8601 ending with `Z`, with up to 7 fractional digits when the value has a fraction) |
| Valid session, but no valid CSRF token | 403 | `csrf_invalid` | none: refused before the session check and Access, so there is no `access.denied` row either, also for a non-administrator |
| No or invalid session | 401 | `session_invalid` | none (stopped before Access) |
| Valid administrator session with `AuthLevel.MfaPending` | 401 | Access ProblemDetails: `application/problem+json`, title `Unauthorized`, `correlationId`, `Cache-Control: no-store`; no `code` field | no `account.unlocked` row; this regression does not assert a persisted `access.denied` row |
| Caller is not an admin (with a valid CSRF token) | 403 | Access default | `access.denied` (central ACC-05 writer), no `account.unlocked` row |
| Unknown account id | 404 | `account_not_found` | Failure, `reasonCode=account_not_found` |
| Neither the password lockout nor the MFA lockout is active (`lockout_end` and `mfa_locked_until` both null or ≤ now) | 409 | `account_not_locked` | Failure, `reasonCode=not_locked` |
| Admin targets their own account | 409 | `self_change_not_allowed` | Failure, `reasonCode=self_change` |
| DB error or audit not recorded | 503 | `unavailable` | rolled back, nothing stored |

Rules:

- `unlocked: true` means only that the lockout was cleared. It does **not** mean that the user can log in: the unlock does not look at `status`, so a locked account that is also Blocked or Archived gets the same 200, keeps its status, and its login is still refused with the same generic 401. The response does not carry the status. An administrator who wants to restore access must check the status too and, if needed, change it with IDN-03 (`PUT /api/admin/accounts/{id}/status`).
- "Not locked" returns 409 instead of an idempotent 200. This matches IDN-03 (`invalid_transition`), so the administrator sees that nothing changed.
- Self-unlock is refused, as in IDN-03. Otherwise an administrator whose account is under a guessing attack could reopen the guess budget from an existing session.
- `UnlockAccount` repeats the admin check as a second line (`IAccountAdministrationDecision.CanUnlockAccount`). If that line ever refuses, the answer is `401 unauthenticated` or `403 forbidden` with a Denied `account.unlocked` record (`reasonCode` `unauthenticated` or `not_administrator`).
- The row lock from `FindForUpdateAsync` serializes administrator writes to the account (unlock, IDN-03 status change). It does **not** hold back logins during an unlock: the committed row is still locked, and the login `UPDATE`s (`ReserveAttemptAsync`, `LockIfLimitReachedAsync`, `TryClearFailuresAsync`) match only unlocked rows, so in PostgreSQL READ COMMITTED they skip the row without waiting and charge nothing. Such an in-flight login can then read the account after the unlock commits and see it unlocked. In-flight logins are therefore handled by the charge check: `ReserveAttemptAsync` returns whether it charged the attempt, and `CredentialVerifier` treats an attempt that was not charged as locked, whatever the password. Otherwise every login in flight during an unlock would be a free guess (lockout rule 2: only a charged attempt may use the password result).
- An attempt that sets the lockout itself is not charged either. When interrupted requests have left the counter at `MaxFailedAccessAttempts`, the next attempt finds the account unlocked, so its `UPDATE` does match the row, but it only sets `lockout_end` and restarts the counter. An unlock can then clear that lockout before the attempt reads the account. `ReserveAttemptAsync` therefore reports a charge only when the counter it wrote is above 0 (`UPDATE … RETURNING failed_login_count`), not whenever a row was updated. It is still the same single statement on every path, unknown e-mails included, so the timing stays as it was.
- After an unlock the counter is 0, so a full run of `MaxFailedAccessAttempts` failures is needed before the account locks again. The same holds for the MFA lockout: after an unlock that cleared it, a full run of `MaxFailedAttempts` wrong codes (`Identity:Mfa:Lockout`) is needed again.
- MFA-only lockout (#270): the MFA lockout already revoked the pending session that reached it, and the unlock does not create sessions. After the unlock the user logs in with the password again and enters a fresh code.
- Lock order and a wrong MFA code in flight during the unlock (#270): the unlock locks the account row first (`FOR UPDATE`), then the MFA row (`FOR NO KEY UPDATE`). MFA verification and enrollment in a unit of work also take the account row first (`FOR SHARE` in `TryLockActiveSessionAsync`), so they wait behind the unlock. `RecordFailedAttemptAsync` is one `UPDATE` outside a transaction that matches only unlocked MFA rows and never waits on the account row, so there is no lock cycle. A wrong code in flight during the unlock skips the still-locked committed row, is not counted and is refused as locked, so it is not a free guess. After the commit the next code is checked against the cleared row.

## Security requirements

- **Server-side access checks:**
  - First line: the central Access middleware with `account.unlock` (System scope, privileged, admin-only through `IAdminDirectory`). A non-administrator never reaches the controller.
  - Second line: `UnlockAccount` checks the same `IAdminDirectory` again and refuses a self-unlock.
- **Input validation and sensitive data:**
  - The only input is the account id in the path, constrained by the `{id:guid}` route. There is no body.
  - Audit records carry the actor id, the account id, `lockoutKind` and `lockoutEnd` (Success) or a short `reasonCode` (Denied/Failure). They never contain the e-mail, the password or a token. The catalog rejects any other detail key.
  - Responses carry only a code, never account details.
- **Negative scenarios:** see the tables below.

| Threat | Control | Test |
|-|-|-|
| A non-administrator unlocks an account (elevation of privilege) | Access denies `account.unlock` before the handler; the use case checks again | `AccountUnlockIntegrationTests.Student_CannotUnlock_NothingChanges_DenialIsAuditedByAccess`, `UnlockAccountTests.Student_IsForbidden_NothingChanges_DenialIsAudited` |
| An anonymous caller or a stale session (unknown token, revoked administrator session) | `401 session_invalid` (`no-store`, rejected cookie expired) from `SessionCheckMiddleware`; the use case refuses a caller without a full session | `WithoutSession_Returns401SessionInvalid_NothingChanges`, `InvalidSession_Returns401SessionInvalid_ClearsCookie_NothingChanges` (unknown and revoked), `Anonymous_IsUnauthenticated_NothingChanges_DenialIsAuditedWithoutActor`, `SessionWithoutFullAuthentication_IsUnauthenticated` |
| Cross-site request forgery: another site makes the administrator's browser send the body-less `POST` (a "simple" request, so no CORS preflight) | US-15: `CsrfProtectionMiddleware` requires `X-CSRF-TOKEN`, bound to the session, before every other check; without it `403 csrf_invalid`, nothing changes and no audit row is written. As a second layer the session cookie is `SameSite=Strict` (`SessionCookie.Options`), so a cross-site request carries no session and gets `401 session_invalid`; the cookie is also `HttpOnly` and `Secure` | `CsrfProtectionIntegrationTests.AdminUnlock_WithoutToken_IsRefused_KeepsTheLockout_AndRecordsNoUnlock`, `LoginIntegrationTests.Login_WithValidCredentials_ShouldSetSessionCookieAndReturnUserId` (asserts `samesite=strict`), `WithoutSession_Returns401SessionInvalid_NothingChanges` |
| An administrator under attack reopens their own guess budget | Self-unlock refused and audited as Failure `self_change` | `Admin_CannotUnlockOwnAccount`, `Admin_CannotUnlockOwnAccount_Returns409_LockoutStays` |
| An unlock without an audit trail (repudiation) | Change and audit in one transaction; no audit record, no unlock | `AuditNotRecorded_RollsBackTheUnlock`, `AuditFailure_RollsBackTheUnlockAndTheAuditRow` (3 failure points) |
| A database failure leaves a half-done change | Rollback and `503 unavailable` | `DatabaseFailure_ReturnsUnavailable_AndStoresNothing`, `AuditFailure_RollsBackTheUnlockAndTheAuditRow` |
| A silent no-op hides that nothing changed (never locked, or the lockout already expired) | `409 account_not_locked` with a Failure record; the counter is not touched | `AccountThatIsNotLocked_ReturnsNotLocked_NothingChanges` (null, expired, ends exactly now), `AccountThatIsNotLocked_Returns409_AndFailureIsAudited`, `ExpiredLockout_Returns409_CounterUnchanged_AndFailureIsAudited` |
| `unlocked: true` for a Blocked or Archived account is taken as restored access, or the unlock reopens it | The unlock changes neither the status nor the sessions; login still refuses an account that is not Active. The meaning of `unlocked` is documented above | `AccountUnlockIntegrationTests.InactiveAccount_IsUnlocked_StatusAndSessionsStay_LoginIsStillRefused` (Blocked, Archived) |
| A login in flight during the unlock gets a free guess (its attempt found the account locked and was not charged, then it reads the account already unlocked) | `ReserveAttemptAsync` reports whether it charged the attempt; `CredentialVerifier` refuses an uncharged attempt as locked, whatever the password | `AccountLockoutTests.Login_in_flight_during_an_admin_unlock_is_refused_whatever_the_password` (the real unlock commits between the charge and the read; failed before the fix), `PasswordAndCredentialTests.Verifier_AttemptThatWasNotCharged_IsRefused_EvenIfTheAccountNowLooksUnlocked` |
| The same, but the attempt finds the counter at the limit and sets the lockout itself (the account was not locked before it) | Setting the lockout is not a charge: `ReserveAttemptAsync` returns false, so the attempt is refused as locked, whatever the password | `AccountLockoutTests.Login_that_sets_the_lockout_itself_is_refused_when_an_admin_unlock_lands_before_the_read` (starts from a counter at the limit, not from a locked account; failed before the fix), `AccountLockoutTests.Attempt_that_only_sets_the_lockout_is_not_reported_as_charged` |
| Defence in depth: the counter is not 0 when the unlock runs | The unlock sets the counter to 0 together with `lockout_end`. A real lockout already restarts the counter at 0, so this guards against an arranged or future state, not a known path | `AfterUnlock_AFullRunOfFailuresIsNeededToLockAgain` (arranged with `failed_login_count = MaxFailedAccessAttempts - 1`) |
| Personal data in the audit log | Account id and fixed codes only; the catalog allows only `lockoutKind`, `lockoutEnd` and `reasonCode` | `AuditRecords_NeverContainTheEmail`, `Unlock_LockedAccount_ShouldReturn200_AndAllowLogin_AndAuditSuccess` |
| A misleading audit record (a refusal that reports a cleared lockout, a success with a refusal reason, a course, or no account) | The `account.unlocked` schema: `lockoutEnd` only for Success, `reasonCode` only for Denied/Failure, no course, an Account resource, a UTC timestamp | `AuditDraftValidatorTests.Validate_WhenLockoutEndIsGivenOnRefusedUnlock_RejectsUnknownKey`, `Validate_WhenReasonCodeIsGivenOnSuccessfulUnlock_RejectsUnknownKey`, `Validate_WhenCourseIsGivenForUnlock_RejectsCourseNotAllowed`, `Validate_WhenAccountIsMissingForUnlock_RejectsResource`, `Validate_WhenUnlockResourceIsNotAnAccount_RejectsResource`, `Validate_WhenLockoutEndIsNotAUtcTimestamp_RejectsValue` |
| An account locked only on the MFA step cannot be helped by an administrator (#270) | The unlock also clears an active MFA lockout (`mfa_failed_attempts = 0`, `mfa_locked_until = NULL`); the user then logs in again and the correct code works | `AccountUnlockIntegrationTests.Unlock_MfaLockedOnly_ShouldReturn200_AndClearMfaLockout_AndAuditKindMfa`, `Unlock_MfaLockedOnly_ShouldReturn200_AndCorrectCodeWorksAgain` (both failed with 409 before the fix), `UnlockAccountTests.Execute_OnlyMfaLocked_ClearsMfaLockout_AndAuditsKindMfa` |
| A half-done unlock: the password lockout is cleared, but clearing the MFA lockout or writing the audit record fails | Both clears and the audit record are in one transaction; rollback and `503 unavailable` | `Execute_MfaClearFailsAfterPasswordClear_ReturnsUnavailable_AndStoresNothing`, `Execute_OnlyMfaLocked_AuditNotRecorded_RollsBackTheMfaClear`, `Unlock_MfaLocked_AuditUnavailable_ShouldReturn503_AndKeepMfaLockout` |
| A silent no-op on an expired MFA lockout | `409 account_not_locked` with a Failure record; the MFA counter is not touched | `Unlock_ExpiredMfaLockout_ShouldReturn409_AndKeepMfaCounter_AndAuditFailure`, `Execute_MfaLockoutExpiredOrEndsNow_ReturnsNotLocked_NothingChanges` (expired, ends exactly now) |
| A misleading audit kind (an unlock of both lockouts recorded as one, or the earlier end recorded) | `lockoutKind` is `password`, `mfa` or `both` from what was actually cleared, and `lockoutEnd` is the latest cleared end; an MFA counter without a lockout is not reset | `Execute_PasswordAndMfaLocked_ClearsBoth_AndAuditsKindBothWithLatestEnd` (both orders), `Unlock_PasswordAndMfaLocked_ShouldReturn200_AndClearBoth_AndAuditKindBoth`, `Execute_OnlyPasswordLocked_KeepsMfaCounter_AndAuditsKindPassword` |
| A refusal turns into an error when audit is down | A refusal changes nothing, so it stays a refusal | `RefusalStaysRefused_WhenAuditIsUnavailable` |
| The route is not covered by exactly one registered policy | Endpoint metadata test | `RevisionEndpointMetadataTests.AuthRoutes_RequireExactlyOneRegisteredPolicy_WithoutMigrationMarkers` (`api/admin/accounts/{id:guid}/unlock`), `ApiEndpointCoverageTests.ACC05_Every_real_route_has_exactly_one_access_requirement` |

### Traceability (spec §8.1)

| Requirement ID | Precondition | Action | Expected | Evidence |
|-|-|-|-|-|
| IDN-05 | A student account is locked; the caller is an administrator | `POST /api/admin/accounts/{id}/unlock` | 200; `failed_login_count = 0`, `lockout_end` null; the correct password logs in | `Admin_UnlocksLockedAccount_LoginWorksAgain_AndSuccessIsAudited` (Testcontainers Postgres) |
| IDN-05 | The caller is a student | Unlock another account | 403; the lockout stays | `Student_CannotUnlock_NothingChanges_DenialIsAuditedByAccess` |
| SEC-03 (US-15) | A student account is locked; the caller is an administrator without a CSRF token | Unlock | 403 `csrf_invalid`; `lockout_end` and `failed_login_count` stay, no `account.unlocked` row; with a token the same unlock works | `CsrfProtectionIntegrationTests.AdminUnlock_WithoutToken_IsRefused_KeepsTheLockout_AndRecordsNoUnlock` |
| IDN-05 | The account is not locked (never locked, or the lockout expired) | Unlock | 409 `account_not_locked`; nothing changes, the counter included | `AccountThatIsNotLocked_Returns409_AndFailureIsAudited`, `ExpiredLockout_Returns409_CounterUnchanged_AndFailureIsAudited` |
| IDN-05 | The locked account is Blocked or Archived | Unlock, then login with the correct password | 200; the status and the sessions stay; the login is refused | `InactiveAccount_IsUnlocked_StatusAndSessionsStay_LoginIsStillRefused` |
| IDN-05 | A login is in flight while the unlock commits | Login with any password | Refused as locked; not counted; the next login works | `Login_in_flight_during_an_admin_unlock_is_refused_whatever_the_password` |
| IDN-05 | The counter is at the limit, the account is not locked; a login sets the lockout and an unlock commits before it reads the account | Login with any password | Refused as locked; not counted; the next login works | `Login_that_sets_the_lockout_itself_is_refused_when_an_admin_unlock_lands_before_the_read` |
| AUD-01 / AUD-03 | Admin unlock | Unlock | One `account.unlocked` Success record, actor = admin, no e-mail | `Admin_UnlocksLockedAccount_LoginWorksAgain_AndSuccessIsAudited`, `AuditRecords_NeverContainTheEmail` |
| AUD-01 | The audit write fails | Unlock | 503; the lockout and the audit log are unchanged | `AuditFailure_RollsBackTheUnlockAndTheAuditRow` |
| IDN-05 (#270) | The student is locked only on the MFA step; the password is not locked | Unlock, then login and the correct code on `POST /api/auth/mfa/verify` | 200; `mfa_failed_attempts = 0`, `mfa_locked_until` null; the password lockout is untouched; the new session is Active | `Unlock_MfaLockedOnly_ShouldReturn200_AndClearMfaLockout_AndAuditKindMfa`, `Unlock_MfaLockedOnly_ShouldReturn200_AndCorrectCodeWorksAgain` |
| IDN-05 (#270) | Both the password and the MFA lockout are active | Unlock | 200; both are cleared in one transaction | `Unlock_PasswordAndMfaLocked_ShouldReturn200_AndClearBoth_AndAuditKindBoth` |
| IDN-05 (#270) | The MFA lockout has expired; the password is not locked | Unlock | 409 `account_not_locked`; the MFA counter and end stay | `Unlock_ExpiredMfaLockout_ShouldReturn409_AndKeepMfaCounter_AndAuditFailure` |
| AUD-01 (#270) | Password, MFA or both lockouts are active | Unlock | One Success record with `lockoutKind` = `password`, `mfa` or `both` and `lockoutEnd` = the latest cleared end | `Execute_PasswordAndMfaLocked_ClearsBoth_AndAuditsKindBothWithLatestEnd`, `Unlock_PasswordAndMfaLocked_ShouldReturn200_AndClearBoth_AndAuditKindBoth`, `Execute_OnlyMfaLocked_ClearsMfaLockout_AndAuditsKindMfa` |
| ACC-05 | – | Route metadata | Exactly one `RequireAccess(account.unlock)`, System scope, registered policy | `RevisionEndpointMetadataTests` |

### Residual risks

- **`unlocked: true` does not show the status.** The response is the same for an Active, Blocked and Archived account (see Behaviour), so an administrator can take it as restored access. A future form should show the status next to the result.
- **No frontend.** The administrator calls the endpoint directly (for example with the session cookie from the browser). A form is a separate change.
- **The deliberate lockout of a victim still works.** Anyone who knows a victim's e-mail can still lock the account. The unlock only shortens the outage, and a new run of failures locks the account again.
- **The administrator list comes from configuration** (`Stub:AdminIds` through `ConfigAdminDirectory`), the same source IDN-03 and REV-05 use.

## Evidence of work

- **Changed files:**
  - `Platform.Identity`: `UserAccount.ClearLockout()`; `ICredentialStore.ReserveAttemptAsync` returns whether it charged the attempt (`EfCredentialStore`, `UPDATE … RETURNING`), and `CredentialVerifier` refuses an uncharged attempt.
  - `Platform.Api`: `IAccountStatusUnitOfWork.ClearLockoutAsync` and `EfAccountStatusStore`, `IAccessDecision.CanUnlockAccount` and `AdminOnlyAccessDecision` (renamed to `IAccountAdministrationDecision` and `AdminOnlyAccountAdministrationDecision` in #265), `UnlockAccountOutcome`, `UnlockAccount`, `AdminAccountsController.Unlock`, `IdentityAccessActions.AccountUnlock`, `Program.cs` (registration).
  - `Platform.Audit`: `AuditEventTypes.AccountUnlocked`, the `account.unlocked` schema in `AuditEventCatalog`.
  - Tests: `UnlockAccountTests`, `AccountUnlockIntegrationTests`, the in-flight unlock tests and the charge report test in `AccountLockoutTests`, the uncharged-attempt test in `PasswordAndCredentialTests`, a test case in `RevisionEndpointMetadataTests`, an example in `AuditDraftExamples`, the `account.unlocked` negative tests in `AuditDraftValidatorTests`.
  - No migration: the columns come from `AddAccountLockout`.
  - #270 (clearing the MFA lockout): `IAccountStatusUnitOfWork.ClearMfaLockoutAsync`, `EfAccountStatusStore`, `UnlockAccount` (both clears with one `now`, `lockoutKind`); tests in `UnlockAccountTests` and `AccountUnlockIntegrationTests`, `MfaTestData.LockAsync`; `PostWithSessionAsync` and `SessionTokenFrom` moved from `MfaIntegrationTestBase` to `IntegrationTestBase`. No migration: the MFA columns already exist.
- **Run instructions:**
  - `dotnet test backend/Platform.Identity.Tests/Platform.Identity.Tests.csproj --filter "TestCategory=IDN-05|TestCategory=IDN-03"`. Docker is required for the Testcontainers tests.
  - Manual check in Development: lock a seeded student with N wrong `POST /api/auth/login`, log in as the dev admin (`11111111-1111-1111-1111-111111111111`), get a CSRF token with `GET /api/auth/csrf` and the admin cookie, then `POST /api/admin/accounts/{studentId}/unlock` with the admin cookie, the `__Host-SecurityLab.Csrf` cookie and the token in `X-CSRF-TOKEN` (200; without the token 403 `csrf_invalid`), log in as the student (200), repeat the unlock (409 `account_not_locked`), try it with the student's cookie (403).
  - Manual check of the MFA-only lockout (#270): enroll MFA for a student, log in with the password and send `MaxFailedAttempts` wrong codes to `POST /api/auth/mfa/verify` (the MFA lockout starts), unlock as the admin (200, the `account.unlocked` record has `lockoutKind=mfa`), log in as the student again and send the correct code (200), repeat the unlock (409 `account_not_locked`).
- **Tests and results:** 2026-11-24: `Platform.Identity.Tests` with `TestCategory=IDN-05|TestCategory=IDN-03` 110 passed, 0 failed (22 in `UnlockAccountTests`, 15 in `AccountUnlockIntegrationTests`, 4 in-flight unlock cases and the charge report test in `AccountLockoutTests`; Testcontainers Postgres). The whole `Platform.Identity.Tests` project: 484 passed. `Platform.RateLimiting.Tests` 38 passed. `Platform.Audit.Tests` 308 passed, 36 skipped (Postgres tests that run only under `scripts/audit/test-postgres.ps1`). `Platform.Tests` (`RevisionAuthorization`) 101 passed. `Platform.Access.Tests` 232 passed. Both cases of `Login_in_flight_during_an_admin_unlock_...` failed before the `CredentialVerifier` fix: the correct password logged in, and the wrong password came back as a plain invalid attempt. Both cases of `Login_that_sets_the_lockout_itself_...` failed the same way while `ReserveAttemptAsync` returned true for every updated row, and so did the charge report test. With `lockoutEnd` allowed for every outcome on purpose, `Validate_WhenLockoutEndIsGivenOnRefusedUnlock_RejectsUnknownKey` failed for Denied and Failure.
  - 2026-12-05 (#270, clearing the MFA lockout): `Platform.Identity.Tests` with `TestCategory=IDN-05|TestCategory=IDN-03` 248 passed, 0 failed (39 in `UnlockAccountTests`, 20 in `AccountUnlockIntegrationTests`; Testcontainers Postgres). The whole `Platform.Identity.Tests` project: 1885 passed, 0 failed, 0 skipped. With `UnlockAccount` as before the fix, `Unlock_MfaLockedOnly_ShouldReturn200_AndClearMfaLockout_AndAuditKindMfa` and `Unlock_MfaLockedOnly_ShouldReturn200_AndCorrectCodeWorksAgain` failed with 409 instead of 200.
- **Next steps:**
  - An administrator form in the frontend.
  - REV-05 (`KT2-STATUS.md`, "Stvarna operacija otključavanja") can now point to this endpoint. That row belongs to the REV-05 owner.


## MFA-pending administrator: HTTP regression (#285)

An administrator role does not complete MFA. A real MfaPending session must not reach the unlock handler. PendingAdminUnlockIntegrationTests uses IntegrationTestBase, the shared PostgreSQL fixture and existing UserTestData, SessionTestData and AuditTestData helpers. It creates a recognised administrator and a locked student, then sends POST /api/admin/accounts/{id}/unlock with the pending session cookie.

The current host returns 401 application/problem+json with title Unauthorized, status 401, a correlationId and Cache-Control: no-store. This is the Access ProblemDetails response, not the session_invalid response for a missing or invalid session. The test also verifies the unchanged lockout end, failed counter and account status, that the session remains MfaPending, and that no account.unlocked record exists.

This regression adds no production behavior, configuration, exception handling or MFA-unlock implementation. It covers #285 independently of the remaining MFA lockout-clearing work in #270. Existing CSRF test-client support supplies the request protection; no authorization or unlock service is replaced.

Run from the repository root with Docker running:

    dotnet test backend/Platform.Identity.Tests/Platform.Identity.Tests.csproj --configuration Release --filter FullyQualifiedName~PendingAdminUnlockIntegrationTests
