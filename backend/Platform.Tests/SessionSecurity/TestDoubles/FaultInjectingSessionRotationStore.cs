using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Passes every call to a real store and injects one failure at a time, so tests can drive the
/// failure paths of a rotation: a session that expires between the check and the rotation, a
/// chain revoked before activation, and failed results of the activation or the chain revocation
/// (#323: failures are results, nothing is raised). With no fault set it behaves exactly like the
/// inner store.
/// </summary>
public sealed class FaultInjectingSessionRotationStore(ISessionRotationStore inner) : ISessionRotationStore
{
    public bool ReportExpiredOnRotate { get; set; }

    public bool RevokeChainBeforeActivate { get; set; }

    /// <summary>When set, <see cref="ActivateAsync"/> returns this failure code without activating.</summary>
    public string? ActivationFailure { get; set; }

    public bool FailRevokeChain { get; set; }

    public int RevokeChainCalls { get; private set; }

    public ValueTask<Result<RotatableSession>> FindAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
        => inner.FindAsync(tokenHash, cancellationToken);

    public ValueTask<SessionRotationStoreStatus> RotateAsync(
        string oldTokenHash,
        RotatableSession replacement,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
        => ReportExpiredOnRotate
            ? ValueTask.FromResult(SessionRotationStoreStatus.Expired)
            : inner.RotateAsync(oldTokenHash, replacement, now, cancellationToken);

    public async ValueTask<Result> ActivateAsync(
        string tokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (ActivationFailure is not null)
        {
            return Result.Fail(ActivationFailure);
        }

        if (RevokeChainBeforeActivate && await inner.FindAsync(tokenHash, cancellationToken) is { IsSuccess: true } pending)
        {
            await inner.RevokeChainAsync(pending.Value.ChainId, now, cancellationToken);
        }

        return await inner.ActivateAsync(tokenHash, now, cancellationToken);
    }

    public ValueTask<Result<int>> RevokeChainAsync(
        Guid chainId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RevokeChainCalls++;
        return FailRevokeChain
            ? ValueTask.FromResult(Result<int>.Fail(ResultCodes.Unspecified))
            : inner.RevokeChainAsync(chainId, now, cancellationToken);
    }

    public ValueTask<Result<int>> RevokeAllForSubjectAsync(
        string subjectId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
        => inner.RevokeAllForSubjectAsync(subjectId, now, cancellationToken);
}
