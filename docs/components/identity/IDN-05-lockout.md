# Project component: IDN-05, Per-account lockout

**Team:** 4

**Student:** milanmilosev1 / [student ID]

**Specification requirements:** IDN-05 (Ј, "Ограничење броја покушаја пријаве"), with support for SEC-04 and AUD-03

## Responsibilities and boundaries

- **Processes and user scenarios:**
  - Temporary lockout after consecutive failed logins.
  - The failure counter resets after a successful login.
  - The same generic response whether the account doesn't exist, the password is wrong or the account is locked.
- **Contracts with other modules:**
  - `ICredentialVerifier` (IDN-02) applies the lockout. `CredentialResult.IsLockedOut` exists for the audit only.
  - `ICredentialStore` gains `ReserveAttemptAsync`, `LockIfLimitReachedAsync` and `TryClearFailuresAsync`.
- **Why not ASP.NET Identity's `lockoutOnFailure`:** the ticket named it, but login does not use ASP.NET Identity. IDN-02 checks passwords against `identity.accounts` (`UserAccount`, BCrypt), and `sessions` has a foreign key to that table. The lockout lives on `identity.accounts` and follows the same rules as Identity's: a failure limit, a lock window, a restart of the counter on lockout and a reset on success.
- **Relation to [IDN-05 rate limiting](IDN-05.md):** that component limits login requests per IP (SEC-04). This one adds the per-account lockout stored in the database, in place of the in-memory `ILoginAttemptLimiter` that document plans. A locked account gets **401**, not 429, so the response does not reveal that the account exists.
- **Administrator unlock:** a separate component, [IDN-05 administrator unlock](IDN-05-admin-unlock.md). It uses the single action id `account.unlock` that REV-05 (#85) registers.
- **Implementation status:** done on branch `feature/IDN-05-identity-lockout`, connected to the real IDN-02 login and sessions.

## Component architecture

```mermaid
flowchart LR
  C[Client] -->|POST /api/auth/login| L[AuthController]
  L --> UC[LoginService]
  UC --> V[CredentialVerifier]
  V --> H[BCryptPasswordHasher]
  V --> S[EfCredentialStore]
  S --> D[(identity.accounts: failed_login_count, lockout_end)]
  UC -->|session only when valid and active| SC[ISessionCreator]
  UC -->|auth.login| AU[IAuditWriter]
```

## Data flow diagram

![DFD: IDN-05 per-account lockout](diagrams/idn05-lockout-dfd.png)

[Open the SVG to zoom or edit](diagrams/idn05-lockout-dfd.svg).

How to read it:

- The rectangle outside the dashed frame is the external actor, circles are processes and cylinders are logical stores. Arrows show the data and the direction it moves.
- The dashed frame is the server trust boundary. The client is untrusted: every decision (counter, lockout window) is made on the server.
- P0 refuses a login without a valid CSRF token before P1, so such a request charges no attempt (rule 7 below).
- The stores are logical. P2 and D2 are the shared Audit writer and log, not a part of this component.

## Lockout rules

1. Every attempt is charged **before** the password is checked, in one atomic `UPDATE`. An attempt that finds `MaxFailedAccessAttempts` already charged (for example by interrupted requests) is not charged: it sets `lockout_end`, restarts the counter and gets no chance to log in. So at most that many attempts per lockout window can log in or fail, however many requests run in parallel. A failure stays charged, so an abandoned check is not a free guess.
2. The password hash is verified on **every** attempt, including unknown and locked accounts, but the result is only used for an attempt that was charged. `ReserveAttemptAsync` reports whether it charged the attempt: the `UPDATE` returns the counter it wrote, which is at least 1 after a charge and 0 when the attempt only set the lockout (rule 1). No returned row means that the account is locked or unknown. An attempt that was not charged is refused as locked even if the account reads as unlocked afterwards (an [administrator unlock](IDN-05-admin-unlock.md) can commit in between). `BCryptPasswordHasher` checks a missing, malformed or non-BCrypt-shaped stored hash against a dummy hash, so it costs a full BCrypt check and never matches. Before, a malformed hash failed in microseconds and showed that the account exists. The dummy hash is made when the hasher is created (a singleton), not on the first unknown e-mail, so the one-time cost falls on the first request that resolves it (normally the CSRF token request, `GET /api/auth/csrf`), not on an unknown e-mail. With several instances, the first login on an instance can still pay it, whatever the e-mail.
3. While `lockout_end` is in the future, the attempt is refused, even with the correct password. It is not counted and does not extend the lockout.
4. A correct password is accepted only by an atomic `UPDATE` that fails if the account locked during the hash. That update resets the counter and clears an expired lockout.
5. A wrong password that used the last charged attempt sets `lockout_end` and restarts the counter, so a full run of failures is needed after a lockout ends.
6. Unknown emails and locked accounts run the same statements as a wrong password. Those statements match no row or change nothing, so the failure paths cost the same database round trips.
7. A login without a valid CSRF token (US-15) is refused with `403 csrf_invalid` before it reaches `CredentialVerifier`. It does not charge an attempt, does not change the counter and cannot lock the account. See [`IDN-02_CSRF.md`](IDN-02_CSRF.md).

## Configuration

| Key | Default | Allowed | Meaning |
|-|-|-|-|
| `Identity:Lockout:MaxFailedAccessAttempts` | 5 | 1 to 20 | consecutive failures before the lockout |
| `Identity:Lockout:LockoutMinutes` | 15 | 1 to 1440 | length of the lockout |

The lockout values are validated by `IdentityLockoutOptionsValidator` with `ValidateOnStart`, so an invalid value stops the service from starting.

## Security requirements

- **Server-side access checks:**
  - The counter and the lockout window are stored in `identity.accounts` and enforced in `CredentialVerifier`.
- **Input validation and sensitive data:**
  - Audit events carry the account id (when known) and a short reason (`invalid credentials`, `account locked`). They never contain the email, the password or a token.
  - For a locked account the id is the audit target, not the actor, because the caller has not proven who they are.
- **Negative scenarios:** see the table below.

| Threat | Control | Test |
|-|-|-|
| Online password guessing | Lockout after N failures for T minutes | `AccountLockoutIntegrationTests.Verify_FailuresReachLimit_ShouldLockForConfiguredTime` |
| Guessing the password while locked | Refused even with the correct password | `AccountLockoutIntegrationTests.Verify_CorrectPasswordWhileLocked_ShouldReturnLockedOut` |
| Parallel requests slipping past the limit | Attempt charged before the hash; a correct password is accepted only if the account is still not locked | `AccountLockoutIntegrationTests.Verify_GuessesOverLimitWhileEarlierRunning_ShouldReturnLockedOut`, `Verify_CorrectPasswordInFlightWhenAccountLocks_ShouldReturnLockedOut` |
| Abandoned requests as free guesses | Attempt stays charged if the check never finishes | `AccountLockoutIntegrationTests.Verify_AbandonedChecks_ShouldCount_AndLockUntilLockoutEnds` |
| An attempt that only sets the lockout (the counter was already at the limit) uses its password result after an administrator unlock | Only a charged attempt counts; setting the lockout is not reported as a charge | `AccountLockoutIntegrationTests.ReserveAttempt_AtLimit_ShouldSetLockout_AndNotCharge`, `Verify_AdminUnlockAfterAttemptSetLockout_ShouldReturnLockedOut` |
| Lost counter updates | Atomic `UPDATE` | `AccountLockoutIntegrationTests.Verify_ParallelFailures_ShouldCountEveryAttempt` |
| Typos leading to a lockout | Counter resets on success | `AccountLockoutIntegrationTests.Verify_CorrectPasswordBelowLimit_ShouldResetFailureCounter`, `LoginLockoutIntegrationTests.Login_SuccessBetweenFailures_ShouldResetCounter_AndReturn200` |
| Account enumeration from the response | Identical 401 status, content type, cache header and body | `LoginLockoutIntegrationTests.Login_UnknownWrongOrLockedAccount_ShouldReturnIdenticalResponses` |
| Account enumeration from timing | Exactly one hash check and the same statements on every failure path; a missing or malformed stored hash costs a full check against the dummy hash, which is made up front | `AccountLockoutIntegrationTests.Verify_UnknownEmail_ShouldReturnInvalid_AndCheckHash_AndCreateNoAccount`, `Verify_LockedAccount_ShouldStillCheckHash`, `PasswordAndCredentialTests.Verifier_UnknownEmail_RunsTheSameStatements_SoTimingDoesNotReveal`, `Verifier_LockedAccount_IsRefused_EvenWithTheCorrectPassword_AndRunsTheSameStatements`, `CredentialVerifierTests.VerifyAsync_FailurePath_ShouldCheckOneHash_AndRunTheSameStatements`, `BCryptPasswordHasherTests.Verify_MalformedHash_ShouldTakeAsLongAsAWrongPassword`, `Constructor_WorkFactor10_ShouldHashTheDummyPasswordUpFront`, `LoginTimingIntegrationTests.Login_UnknownEmail_ShouldTakeAsLongAsAWrongPassword`, `Login_LockedAccount_ShouldTakeAsLongAsAWrongPassword`, `Login_AccountWithMalformedHash_ShouldTakeAsLongAsAWrongPassword` |
| Insecure configuration | Startup validation | `IdentityLockoutOptionsTests.Out_of_range_values_fail_startup_validation`, `LoginLockoutIntegrationTests.Startup_InvalidLockoutSetting_ShouldThrowOptionsValidationException` |
| Secrets in the audit log | Account id and reason only | `LoginTests.AuditEvents_NeverContainEmailPasswordOrToken` |

### Traceability (spec §8.1)

| Requirement ID | Precondition | Action | Expected | Evidence |
|-|-|-|-|-|
| IDN-05 | Active account, limit N | N wrong passwords | The account is locked; the next correct password gets 401 `invalid_credentials` | `AccountLockoutIntegrationTests`, `LoginLockoutIntegrationTests` (Testcontainers Postgres) |
| IDN-05 | N-1 failures | Correct password | 200; `failed_login_count = 0` | `AccountLockoutIntegrationTests.Verify_CorrectPasswordBelowLimit_ShouldResetFailureCounter`, `LoginLockoutIntegrationTests.Login_SuccessBetweenFailures_ShouldResetCounter_AndReturn200` |
| IDN-05 | Unknown email / wrong password / locked account | Login | The same 401 response, with no hint about the account | `LoginLockoutIntegrationTests` |
| IDN-05 | Unknown e-mail, locked account, or stored hash that is not BCrypt; BCrypt cost 10 | 7 alternating login pairs against a wrong password on an existing account | Every response 401; median time within 0.5–2× of the wrong password | `LoginTimingIntegrationTests` |

### Residual risks

- **Deliberate lockout of a victim.** Anyone who knows a victim's email can lock the account on purpose (denial of service). The lockout is limited in time, and an administrator can end it earlier ([IDN-05 administrator unlock](IDN-05-admin-unlock.md)).
- **The per-IP limit does not stop a distributed attack.** `AuthController.Login` has `[EnableRateLimiting(RateLimitPolicies.Login)]`: a per-IP sliding window, `RateLimiting:Login` 30 requests per 60 s by default ([IDN-05 rate limiting](IDN-05.md)). An attacker with many IP addresses gets around it, so a slow attack spread across many accounts is limited only by each account's lockout.
- **A real login reopens the attempts.** A successful login resets the counter, as the ticket requires, so an attacker gets a new run of attempts each time the real owner logs in during an attack.
- **A burst can refuse the real owner.** Attempts that use up the limit lock the account even while they are still running, so a correct login that arrives after them is refused until the lockout ends. This is the same denial of service as a deliberate lockout, reached sooner.
- **Hashing is not limited.** Refused attempts still run BCrypt for equal timing, so a request flood costs CPU even though it cannot guess passwords. The per-IP limit is the control for that.
- **A correct password on a blocked account resets its counter.** The login is still refused by `LoginService`, so this gives no access.
- **Stored hashes keep their work factor.** If `DefaultWorkFactor` changes, or a row holds a well-formed hash at another cost (for example `$2a$04$`), that account takes a different time than the dummy until it is rehashed. A stored cost of 31 would make each check very slow. Follow-up: rehash on a successful login, and send hashes outside the expected cost range to the dummy path.
- **A successful login is slower** (session and audit), but only someone with the password reaches that path.

## Evidence of work

- **Changed files:**
  - `Platform.Identity`: `UserAccount`, `UserAccountConfiguration`, migration `AddAccountLockout`, `CredentialVerifier`, `EfCredentialStore`, `IdentityLockoutOptions`.
  - `Platform.Api`: `LoginService`.
- **Run instructions:**
  - `dotnet test backend/SecurityLab.slnx`. Docker is required for the Testcontainers tests.
  - Development applies migration `AddAccountLockout` at startup. Other environments must apply it before deploying this version, because login reads the new columns.
- **Tests and results:** 2026-11-06: `Platform.Identity.Tests` 214 passed, 29 of them in category `IDN-05`. The CI script `scripts/audit/test-postgres.ps1` passes for the whole solution: 1262 passed, 0 failed, 9 skipped. The new in-flight tests failed before the fix. With the reservation removed on purpose, 10 `IDN-05` tests failed; with the final "still not locked" condition removed, `Correct_password_in_flight_when_the_account_locks_is_refused` (now `Verify_CorrectPasswordInFlightWhenAccountLocks_ShouldReturnLockedOut`) failed. A manual run in Development against a throwaway local Postgres on 2026-11-05, before this fix, confirmed the lockout and identical 401 bodies.
- **2026-12-03, equal login timing** (branch `feature/IDN-05-login-timing`):
  - **Changed files:**
    - `Platform.Identity`: `BCryptPasswordHasher`. It checks the BCrypt shape before parsing, sends a missing or malformed hash to the dummy path, and makes the dummy hash in the constructor.
    - `Platform.Identity.Tests`: new `Services/Credentials/BCryptPasswordHasherTests`, `Services/Credentials/CredentialVerifierTests` and `Integration/Login/LoginTimingIntegrationTests`. `Helpers/UserTestData` gains `SetPasswordHashAsync`.
    - `docs`: this file.
  - **Tests and results:**
    - `dotnet build backend/SecurityLab.slnx`: 0 errors.
    - `dotnet test backend/Platform.Identity.Tests`: 1157 passed, 0 failed, 0 skipped. Docker is required.
    - Category `IDN-05`: 135 passed.
    - `dotnet test backend/Platform.RateLimiting.Tests`: 59 passed.
    - Over HTTP at cost 10, the median of each probe was 0.97–1.20× the median of a wrong password, in 5 runs (the first test of a run is the highest).
  - **Sensitivity checks** (each test failed with the old code and passed after the fix):
    - With the old `Verify`, a malformed hash took about 0.0001× the time of a wrong password in `BCryptPasswordHasherTests`, and 0.094× over HTTP in `LoginTimingIntegrationTests`. Hashes such as `$`, `$2a$` and `$2a$ab$...` threw `IndexOutOfRangeException` or `FormatException` out of `Verify`.
    - With the `Lazy` dummy hash, the constructor took about 0.0001× the time of one check.
    - `CredentialVerifier` skipping the hash for an unknown account failed the `UnknownEmail` case. Skipping it for a locked or uncharged attempt failed `LockedAccount` and `AttemptNotCharged`.
- **Next steps:**
  - Admin unlock: done in [IDN-05 administrator unlock](IDN-05-admin-unlock.md).
