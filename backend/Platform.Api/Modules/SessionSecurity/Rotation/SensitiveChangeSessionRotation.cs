using System.Data.Common;
using Platform.Api.Modules.SessionSecurity.Sessions;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11 / IDN-18 (#485): rotates the session of a sensitive change confirmed by re-authentication (turning MFA
/// on, IDN-06) inside the caller's transaction, through the same <see cref="IRotateSessionUseCase"/> as every other
/// rotation (trigger <see cref="RotationTrigger.ReauthenticatedForSensitiveChange"/>). While the call runs,
/// <see cref="SessionRotationTransaction"/> holds the caller's transaction, so the store replaces the token hash
/// and the audit adapter writes <c>session.rotated</c> in it: both are committed or rolled back with the caller's
/// change. A refused rotation returns null and the caller must not commit; its rejection record is rolled back as
/// well, so the caller records the failure of its own change (Team 1: <c>auth.mfa.enabled</c> Failure).
/// Unlike <see cref="SessionPrivilegeChangeRotation"/> it writes no cookie: the caller does that after its commit.
/// #323: own failures are null, a database error is not intercepted.
/// </summary>
internal sealed class SensitiveChangeSessionRotation(
    IRotateSessionUseCase rotateSessionUseCase,
    SessionRotationTransaction rotationTransaction) : ISensitiveChangeSessionRotation
{
    public async Task<RotatedSession?> RotateInTransactionAsync(
        string rawToken,
        Guid userId,
        string correlationId,
        DbTransaction transaction,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || userId == Guid.Empty || transaction is null)
        {
            return null;
        }

        // Null when a rotation in a caller's transaction is already running in this scope (no nesting).
        using var scope = rotationTransaction.Enter(transaction);
        if (scope is null)
        {
            return null;
        }

        var request = new RotateSessionRequest(
            rawToken,
            userId.ToString("D"),
            RotationTrigger.ReauthenticatedForSensitiveChange,
            SessionPrivilegeLevel.Authenticated,
            correlationId);

        var result = await rotateSessionUseCase.RotateAsync(request, ct);
        return result is { Succeeded: true, NewToken: { } newToken, AbsoluteExpiresAt: { } expiresAt }
            ? new RotatedSession(newToken, expiresAt)
            : null;
    }
}
