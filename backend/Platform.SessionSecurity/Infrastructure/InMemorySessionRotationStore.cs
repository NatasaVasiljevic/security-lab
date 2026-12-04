using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.SessionSecurity.Infrastructure;

/// <summary>
/// IDN-11: in-memory session store for tests and the KT1 demo. Every operation runs under one
/// lock, so a rotation is atomic: of several rotations with the same old token hash exactly one
/// succeeds, and the revocation and expiry of the old session are checked inside the same lock.
/// A replacement is stored as pending activation and becomes usable only through
/// <see cref="ActivateAsync"/>. A database adapter replaces this class without changes to the
/// application layer. #323: every failure is a result.
/// </summary>
public sealed class InMemorySessionRotationStore : ISessionRotationStore
{
    private readonly object gate = new();
    private readonly Dictionary<string, RotatableSession> sessionsByTokenHash =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Adds an existing session (seed data). Sessions are created by the login flow of Team 1,
    /// so the port itself has no create operation. A missing session gives
    /// <see cref="SessionRotationCodes.InvalidRequest"/>, a token hash that is already stored
    /// <see cref="SessionRotationCodes.RotationConflict"/>.
    /// </summary>
    public Result Add(RotatableSession? session)
    {
        if (session is null || string.IsNullOrEmpty(session.TokenHash))
        {
            return Result.Fail(SessionRotationCodes.InvalidRequest);
        }

        lock (gate)
        {
            return sessionsByTokenHash.TryAdd(session.TokenHash, session)
                ? Result.Ok()
                : Result.Fail(SessionRotationCodes.RotationConflict);
        }
    }

    public ValueTask<Result<RotatableSession>> FindAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Result<RotatableSession>.Fail(SessionRotationCodes.Cancelled));
        }

        if (string.IsNullOrEmpty(tokenHash))
        {
            return ValueTask.FromResult(Result<RotatableSession>.Fail(SessionRotationCodes.InvalidRequest));
        }

        lock (gate)
        {
            return ValueTask.FromResult(sessionsByTokenHash.TryGetValue(tokenHash, out var session)
                ? Result<RotatableSession>.Ok(session)
                : Result<RotatableSession>.Fail(SessionRotationCodes.SessionNotFound));
        }
    }

    public ValueTask<SessionRotationStoreStatus> RotateAsync(
        string oldTokenHash,
        RotatableSession replacement,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(SessionRotationStoreStatus.Cancelled);
        }

        if (replacement is null)
        {
            return ValueTask.FromResult(SessionRotationStoreStatus.InvalidReplacement);
        }

        if (string.IsNullOrEmpty(oldTokenHash))
        {
            return ValueTask.FromResult(SessionRotationStoreStatus.NotFound);
        }

        lock (gate)
        {
            return ValueTask.FromResult(RotateUnderLock(oldTokenHash, replacement, now));
        }
    }

    public ValueTask<Result> ActivateAsync(
        string tokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Result.Fail(SessionRotationCodes.Cancelled));
        }

        if (string.IsNullOrEmpty(tokenHash))
        {
            return ValueTask.FromResult(Result.Fail(SessionRotationCodes.InvalidRequest));
        }

        lock (gate)
        {
            if (!sessionsByTokenHash.TryGetValue(tokenHash, out var session)
                || !session.IsPendingActivation
                || session.IsRevoked
                || session.IsExpiredAt(now))
            {
                return ValueTask.FromResult(Result.Fail(SessionRotationCodes.RotationConflict));
            }

            sessionsByTokenHash[tokenHash] = session with { IsPendingActivation = false };
            return ValueTask.FromResult(Result.Ok());
        }
    }

    public ValueTask<Result<int>> RevokeChainAsync(
        Guid chainId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Result<int>.Fail(SessionRotationCodes.Cancelled));
        }

        return ValueTask.FromResult(Result<int>.Ok(
            RevokeNotRevoked(session => session.ChainId == chainId, now)));
    }

    public ValueTask<Result<int>> RevokeAllForSubjectAsync(
        string subjectId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Result<int>.Fail(SessionRotationCodes.Cancelled));
        }

        if (string.IsNullOrEmpty(subjectId))
        {
            return ValueTask.FromResult(Result<int>.Fail(SessionRotationCodes.InvalidRequest));
        }

        return ValueTask.FromResult(Result<int>.Ok(RevokeNotRevoked(
            session => string.Equals(session.SubjectId, subjectId, StringComparison.Ordinal),
            now)));
    }

    // Must be called under the lock.
    private SessionRotationStoreStatus RotateUnderLock(
        string oldTokenHash,
        RotatableSession replacement,
        DateTimeOffset now)
    {
        if (!sessionsByTokenHash.TryGetValue(oldTokenHash, out var current)
            || current.IsPendingActivation)
        {
            return SessionRotationStoreStatus.NotFound;
        }

        if (current.IsRevoked)
        {
            return SessionRotationStoreStatus.AlreadyRevoked;
        }

        if (current.IsExpiredAt(now))
        {
            return SessionRotationStoreStatus.Expired;
        }

        if (!IsValidReplacement(current, replacement))
        {
            return SessionRotationStoreStatus.InvalidReplacement;
        }

        sessionsByTokenHash[oldTokenHash] = current with { RevokedAt = now };
        sessionsByTokenHash.Add(replacement.TokenHash, replacement);
        return SessionRotationStoreStatus.Rotated;
    }

    // Must be called under the lock. Same chain and absolute expiry, pending and not revoked, and a
    // token hash that is not stored yet.
    private bool IsValidReplacement(RotatableSession current, RotatableSession replacement) =>
        replacement.ChainId == current.ChainId
        && replacement.AbsoluteExpiresAt == current.AbsoluteExpiresAt
        && replacement.IsPendingActivation
        && !replacement.IsRevoked
        && !string.IsNullOrEmpty(replacement.TokenHash)
        && !sessionsByTokenHash.ContainsKey(replacement.TokenHash);

    // Pending replacements are revoked too, so they can never be activated afterwards.
    private int RevokeNotRevoked(Func<RotatableSession, bool> belongsToTarget, DateTimeOffset now)
    {
        lock (gate)
        {
            var toRevoke = sessionsByTokenHash.Values
                .Where(session => !session.IsRevoked && belongsToTarget(session))
                .ToList();

            foreach (var session in toRevoke)
            {
                sessionsByTokenHash[session.TokenHash] = session with { RevokedAt = now };
            }

            return toRevoke.Count;
        }
    }
}
