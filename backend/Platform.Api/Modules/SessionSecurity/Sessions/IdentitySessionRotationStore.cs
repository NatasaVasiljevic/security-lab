using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;
using SessionOptions = Platform.Identity.Options.Sessions.SessionOptions;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Sessions;

/// <summary>
/// IDN-11: <see cref="ISessionRotationStore"/> over <c>identity.sessions</c> (Team 1), without a schema
/// change. A rotated session is an ordinary Team 1 session, so SessionCheckMiddleware rejects the old
/// token and accepts the new one (SEC-03).
/// </summary>
/// <remarks>
/// <para>
/// D4: identity.sessions has no chain, so <see cref="RotatableSession.ChainId"/> is the
/// <see cref="Session.SessionHandle"/>. A rotation replaces the token hash in the same row, so the handle,
/// <see cref="Session.CreatedAt"/> and <see cref="Session.ExpiresAt"/> stay the same: a handle the user
/// listed before a rotation still revokes the session after it (IDN-07), and the chain is stable. The old
/// hash no longer exists, so the old token is rejected everywhere. A chain is therefore exactly one row:
/// <see cref="RevokeChainAsync"/> revokes only the session with that handle, and the other sessions of the
/// subject stay valid (IDN-07). Only <see cref="RevokeAllForSubjectAsync"/> revokes all of them (IDN-03).
/// </para>
/// <para>
/// D5: "pending activation" is logical. <see cref="RotateAsync"/> stores the new hash in the active
/// Team 1 session, but its token leaves the server only after the rotation was audited; when the audit
/// fails, the activation fails or the request is cancelled,
/// <see cref="Platform.SessionSecurity.Application.SessionRotationService"/> revokes the chain, so this
/// session ends and the new token is never valid (AUD-10).
/// <see cref="ActivateAsync"/> therefore changes nothing and only checks that the session is still active.
/// </para>
/// <para>
/// D6, D13: the expiry is never changed. A rotation locks the account (FOR SHARE) before the session
/// (FOR UPDATE), in the same order as the Team 1 status change, so a concurrent block cannot deadlock with
/// it and no session outlives a block (IDN-03). A rotation never writes RevokedAt, the concurrency token
/// of a Team 1 revocation, so a concurrent IDN-07 revocation waits for the row lock and then succeeds.
/// </para>
/// <para>
/// #323: own failures are results (<see cref="SessionRotationCodes.Cancelled"/>,
/// <see cref="SessionRotationStoreStatus.InvalidReplacement"/>, ...). EF Core / Npgsql errors are not
/// intercepted: they reach the host (500), and an uncommitted transaction is rolled back on dispose.
/// </para>
/// <para>
/// #485: while <see cref="SessionRotationTransaction"/> holds a caller's transaction, <see cref="RotateAsync"/>
/// opens and commits none of its own: the locks and the token replacement run in the caller's transaction, which
/// must be the context's current one (otherwise the replacement is refused), and are committed or rolled back by
/// the caller. Only an <c>Active</c> session is rotated in that mode, so a sensitive change can never turn a
/// <c>MfaPending</c> session into an active one. <see cref="RevokeChainAsync"/>, the cleanup after a failed
/// rotation, runs no command in that mode: the caller rolls back on the refused rotation, which undoes the
/// rotation, and its transaction may already be aborted by a failed audit write.
/// </para>
/// <para>
/// A reused old token is reported as not found instead of revoked. The client gets the same generic
/// answer for both; only the audit reason code differs.
/// </para>
/// </remarks>
internal sealed class IdentitySessionRotationStore(
    PlatformIdentityDbContext db,
    IOptions<SessionOptions> sessionOptions,
    SessionRotationTransaction rotationTransaction) : ISessionRotationStore
{
    private readonly SessionOptions _sessionOptions = sessionOptions.Value;

    public async ValueTask<Result<RotatableSession>> FindAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result<RotatableSession>.Fail(SessionRotationCodes.Cancelled);
        }

        if (!SessionTokenHashConverter.TryToBytes(tokenHash, out var hash))
        {
            return Result<RotatableSession>.Fail(SessionRotationCodes.SessionNotFound);
        }

        var session = await db.Sessions
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == hash, cancellationToken);

        // An unknown level in the database is treated as an unknown session (fail-closed).
        return session is not null && TryToRotatable(session, out var rotatable)
            ? Result<RotatableSession>.Ok(rotatable)
            : Result<RotatableSession>.Fail(SessionRotationCodes.SessionNotFound);
    }

    public async ValueTask<SessionRotationStoreStatus> RotateAsync(
        string oldTokenHash,
        RotatableSession replacement,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return SessionRotationStoreStatus.Cancelled;
        }

        if (replacement is null)
        {
            return SessionRotationStoreStatus.InvalidReplacement;
        }

        if (!SessionTokenHashConverter.TryToBytes(oldTokenHash, out var oldHash))
        {
            return SessionRotationStoreStatus.NotFound;
        }

        // #485: in a caller's transaction only that transaction, never another one open on the context.
        var callerTransaction = rotationTransaction.Current;
        if (callerTransaction is not null
            && db.Database.CurrentTransaction?.GetDbTransaction() != callerTransaction)
        {
            return SessionRotationStoreStatus.InvalidReplacement;
        }

        await using var ownTransaction = callerTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        // D13: the session key is read without a lock, so the account can be locked before the session.
        var key = await FindKeyAsync(oldHash, cancellationToken);
        if (key is null)
        {
            return SessionRotationStoreStatus.NotFound;
        }

        if (!await LockActiveAccountAsync(key.UserId, cancellationToken))
        {
            return SessionRotationStoreStatus.AlreadyRevoked;
        }

        var current = await LockSessionAsync(key.Id, cancellationToken);
        var status = CheckLockedSession(current, key.UserId, oldHash, now);
        if (status is not null)
        {
            return status.Value;
        }

        // Not null: CheckLockedSession returns a status for a missing session.
        if (callerTransaction is not null && current!.AuthLevel != AuthLevel.Active)
        {
            return SessionRotationStoreStatus.NotFound;
        }

        // Not null: CheckLockedSession returns a status for a missing session. Nothing is written for an
        // invalid replacement; the transaction is not committed and is rolled back on dispose.
        if (!TryValidateReplacement(current!, replacement, out var replacementHash, out var level))
        {
            return SessionRotationStoreStatus.InvalidReplacement;
        }

        if (!await ReplaceTokenAsync(current!, oldHash, replacementHash, level, now, cancellationToken))
        {
            return SessionRotationStoreStatus.AlreadyRevoked;
        }

        if (ownTransaction is not null)
        {
            await ownTransaction.CommitAsync(cancellationToken);
        }

        return SessionRotationStoreStatus.Rotated;
    }

    public async ValueTask<Result> ActivateAsync(
        string tokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result.Fail(SessionRotationCodes.Cancelled);
        }

        if (!SessionTokenHashConverter.TryToBytes(tokenHash, out var hash))
        {
            return Result.Fail(SessionRotationCodes.RotationConflict);
        }

        var session = await db.Sessions
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == hash, cancellationToken);

        // D5: the Team 1 activity rule decides, so a later change of it applies here as well.
        var active = session is not null && session.IsActiveAt(
            now,
            _sessionOptions.ActivityTimeout,
            _sessionOptions.MfaPendingTimeout);
        return active ? Result.Ok() : Result.Fail(SessionRotationCodes.RotationConflict);
    }

    public async ValueTask<Result<int>> RevokeChainAsync(
        Guid chainId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result<int>.Fail(SessionRotationCodes.Cancelled);
        }

        // #485: in a caller's transaction the cleanup is the caller's rollback (see the remarks).
        if (rotationTransaction.Current is not null)
        {
            return Result<int>.Ok(0);
        }

        // D4: the chain is the one session with this handle; other sessions of the subject are not touched.
        var revoked = await db.Sessions
            .Where(session => session.SessionHandle == chainId && session.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(session => session.RevokedAt, (DateTimeOffset?)now), cancellationToken);
        return Result<int>.Ok(revoked);
    }

    public async ValueTask<Result<int>> RevokeAllForSubjectAsync(
        string subjectId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result<int>.Fail(SessionRotationCodes.Cancelled);
        }

        // D1: the subject is the user ID in the "D" format; anything else matches no session.
        return Result<int>.Ok(Guid.TryParseExact(subjectId, "D", out var userId)
            ? await RevokeAllAsync(userId, now, cancellationToken)
            : 0);
    }

    private Task<SessionKey?> FindKeyAsync(byte[] tokenHash, CancellationToken cancellationToken) =>
        db.Sessions
            .AsNoTracking()
            .Where(session => session.TokenHash == tokenHash)
            .Select(session => new SessionKey(session.Id, session.UserId))
            .SingleOrDefaultAsync(cancellationToken);

    // FOR SHARE pairs with the FOR UPDATE of the Team 1 status change, the same lock as
    // SessionStore.CreateForActiveAccountAsync (IDN-03).
    private async Task<bool> LockActiveAccountAsync(Guid userId, CancellationToken cancellationToken)
    {
        var account = await db.Accounts
            .FromSqlInterpolated($"""
                SELECT * FROM identity.accounts WHERE id = {userId} FOR SHARE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

        return account is not null && account.Status == AccountStatus.Active;
    }

    // Not tracked: the request's context may already track this session (SessionManager.ValidateAsync)
    // with values from before the lock, and the checks below need the locked row.
    private Task<Session?> LockSessionAsync(Guid sessionId, CancellationToken cancellationToken) =>
        db.Sessions
            .FromSqlInterpolated($"""
                SELECT * FROM identity.sessions WHERE id = {sessionId} FOR UPDATE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

    // A concurrent rotation that committed first is seen here as a changed token hash.
    private SessionRotationStoreStatus? CheckLockedSession(
        Session? current,
        Guid userId,
        byte[] oldHash,
        DateTimeOffset now)
    {
        if (current is null || current.UserId != userId)
        {
            return SessionRotationStoreStatus.NotFound;
        }

        if (!current.TokenHash.AsSpan().SequenceEqual(oldHash) || current.RevokedAt is not null)
        {
            return SessionRotationStoreStatus.AlreadyRevoked;
        }

        // US-14: a session past its activity timeout is treated like one past its absolute lifetime.
        var inactive = current.HasExceededInactivityTimeoutAt(
            now,
            _sessionOptions.ActivityTimeout,
            _sessionOptions.MfaPendingTimeout);

        return current.ExpiresAt <= now || inactive ? SessionRotationStoreStatus.Expired : null;
    }

    // D4: the same row gets the new hash, so Id, SessionHandle, CreatedAt and ExpiresAt (D6) stay. The new
    // token starts its activity now, as a Team 1 login does; CheckLockedSession has already refused a session
    // past its activity timeout (US-14), so this never revives one. RevokedAt is not written (see the remarks).
    private async Task<bool> ReplaceTokenAsync(
        Session current,
        byte[] oldHash,
        byte[] replacementHash,
        AuthLevel level,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // The row is locked by this transaction; the filter repeats the checks above as a second guard.
        var updated = await db.Sessions
            .Where(session => session.Id == current.Id && session.TokenHash == oldHash && session.RevokedAt == null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(session => session.TokenHash, replacementHash)
                .SetProperty(session => session.AuthLevel, level)
                .SetProperty(session => session.LastActivityAt, now), cancellationToken);

        return updated == 1;
    }

    // Programming errors of the caller, checked before anything is written (#323: false, never an error):
    // the same chain and absolute expiry, pending and not revoked, a SHA-256 hash and an authenticated level.
    private static bool TryValidateReplacement(
        Session current,
        RotatableSession replacement,
        out byte[] hash,
        out AuthLevel level)
    {
        level = default;
        hash = [];
        return replacement.ChainId == current.SessionHandle
            && replacement.AbsoluteExpiresAt == current.ExpiresAt
            && replacement.IsPendingActivation
            && !replacement.IsRevoked
            && SessionTokenHashConverter.TryToBytes(replacement.TokenHash, out hash)
            && SessionPrivilegeLevelMapper.TryToIdentity(replacement.PrivilegeLevel, out level);
    }

    private Task<int> RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Sessions
            .Where(session => session.UserId == userId && session.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(session => session.RevokedAt, (DateTimeOffset?)now), cancellationToken);

    private static bool TryToRotatable(Session session, [NotNullWhen(true)] out RotatableSession? rotatable)
    {
        rotatable = null;
        if (!SessionPrivilegeLevelMapper.TryToCore(session.AuthLevel, out var level))
        {
            return false;
        }

        rotatable = new RotatableSession(
            session.SessionHandle,
            session.UserId.ToString("D"),
            SessionTokenHashConverter.ToHex(session.TokenHash),
            level,
            session.CreatedAt,
            session.ExpiresAt,
            session.RevokedAt,
            IsPendingActivation: false);
        return true;
    }

    // Not a secret: the row ID and the owner, read before any lock (D13).
    private sealed record SessionKey(Guid Id, Guid UserId);
}
