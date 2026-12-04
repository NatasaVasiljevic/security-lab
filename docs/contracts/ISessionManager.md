# Contract: `ISessionManager`


| | |
|-|-|
| **Owner** | Identity team (IDN-02; consumers include IDN-03 and IDN-07) |
| **Version** | 1.0 (implemented) |
| **Note** | Additional application contract; not listed in specification 3.1. |
| **Requirements** | IDN-02, IDN-03, IDN-07, UC-05, SEC-03 |

## Purpose

Validates a presented session token for the request pipeline, revokes sessions, and lists a user's active sessions without exposing session tokens. The API's `SessionCheckMiddleware` calls `ValidateAsync` for protected endpoints.

## Types

| Type | Members | Meaning |
|-|-|-|
| `SessionInfo` | `Handle`, `CreatedAt`, `LastActivityAt`, `ExpiresAt` | Public session listing data. It has no token or token-hash member. |
| `ValidateSession` | `Handle`, `UserId`, `Level` | Validated session data passed to the request identity context. |

`Level` is `AuthLevel` from `Platform.Identity.Enums` (`MfaPending` or `Active`). A valid `MfaPending` session is returned by validation; authentication policy is applied separately by consumers.

## Methods

| Method | Implemented behavior |
|-|-|
| `Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default)` | Returns `null` for a blank, unknown, revoked, expired, or inactive token. An inactive session (past `Session:ActivityTimeoutMinutes`, or the shorter `Session:MfaPendingTimeoutMinutes` for `MfaPending`) that has not yet reached its `ExpiresAt` is lazily revoked and persisted (US-14). A session that has already expired is refused without being revoked; with the default settings this is always the case for `MfaPending`, whose `ExpiresAt` is set from the same timeout when it is created. Otherwise hashes the token with SHA-256 to find the stored session, updates `LastActivityAt`, persists it, and returns its handle, user id, and level. The raw token is not stored. |
| `Task<ValidateSession?> PeekAsync(string token, CancellationToken ct = default)` | US-15. The same answer as `ValidateAsync`, including lazy revocation of an inactive session, but it does not update `LastActivityAt`. The CSRF check calls it before it refuses a request, so a refused request does not extend the session (US-14). It is a default interface method that calls `ValidateAsync`, for implementations that record no activity (test doubles); `SessionManager` overrides it. |
| `Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default)` | Revokes every session for the user whose `RevokedAt` is null and returns the number changed; returns `0` if none match or `userId` is empty. The current `SessionManager` does not use or audit `reason`; callers are responsible for any associated audit event. |
| `Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default)` | Finds a session by both handle and owner and revokes it. Returns `false` for an unknown handle, a handle belonging to another user, or an empty owner id or session handle, and `true` when the owned session exists (including if it was already revoked). |
| `Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default)` | Returns the user's `Active` sessions that are not revoked, have not expired, and are within the activity timeout used by `ValidateAsync` (US-14). Listing leaves inactive sessions out but does not revoke them. `MfaPending` sessions give no access and are not returned (IDN-06). Returns an empty list if `userId` is empty. |

The `reason` parameter is retained for the IDN-03 integration but is currently unused by the session manager. Normal missing-session and empty-identifier outcomes are represented by `null`, `false`, `0`, or an empty list. Database failures are not converted to successful outcomes.

## Security and authorization

The contract is for trusted server-side callers and does not authorize them. Callers must establish permission first. For `RevokeSession`, the owner id must come from the trusted caller identity, not from an untrusted request body. Matching both owner and handle gives the same `false` outcome for a foreign and unknown handle.

`SessionInfo` exposes only the public handle and timestamps. It never contains the token, token hash, or cookie value. Session tokens are random opaque values; the database stores their SHA-256 hashes.

## Implementation and registration

- `SessionManager` is the database-backed implementation of validation, revocation, and listing.
- `Program.cs` registers only `SessionManager` as `ISessionManager`. The older `StoreSessionManager` stub has been deleted.
- `ValidateAsync` also refuses a session whose account is not `Active` (IDN-03, SEC-03).
- `RevokeAllForUser` is awaited by `EfAccountStatusStore` inside the status-change transaction (IDN-03); it must not be called without `await`.
- Session creation is a separate `ISessionCreator` contract implemented by `StoreSessionCreator`.

## Consumers

| Team / module | Use |
|-|-|
| IDN-02 request pipeline | `ValidateAsync` on protected requests |
| IDN-02 CSRF check (US-15) | `PeekAsync` for a state-changing request whose CSRF token failed, to tell a valid session (refused with `403`) from an invalid one (left to the session check, `401`) |
| IDN-02 logout | Revokes the session identified by the presented cookie through `ISessionStore` |
| IDN-03 account status | `RevokeAllForUser` when an account becomes blocked or archived |
| IDN-07 session overview | `ListForUser` and `RevokeSession` |
| IDN-04 password reset | `RevokeAllForUser` is a recommended integration, not currently wired here |

## Verification

Identity tests cover validation/revocation/listing, middleware handling of missing and invalid sessions, and the behavior of `SessionInfo`. Relevant tests include `SessionManagerTests`, `SessionManagerValidationTests`, and `SessionCheckMiddlewareTests` in `backend/Platform.Identity.Tests` (`Integration/Persistence/Sessions/` and `Middleware/`).

## Change history

| Version | Date | Change |
|-|-|-|
| 0.1 | 2026-10 | Initial proposal using `ISessionManagement` |
| 1.0 | 2026-11 | Updated method/type names and behavior to match the implemented `ISessionManager` |
| 1.1 | 2026-11-25 | Added `PeekAsync` with a default implementation, so existing implementations keep compiling (US-15, PR #228) |
| 1.2 | 2026-11-30 | Empty identifiers return `0`, `false`, or an empty list instead of throwing (#325, PR #333) |
