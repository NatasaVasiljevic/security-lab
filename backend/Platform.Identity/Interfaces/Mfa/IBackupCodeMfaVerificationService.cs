using Platform.Identity.Enums.Mfa;
using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Interfaces.Mfa;

public interface IBackupCodeMfaVerificationService
{
    Task<(MfaOutcome Outcome, IssuedSession? Session)> VerifyAsync(
        string? rawToken,
        string? code,
        string correlationId,
        CancellationToken ct);
}