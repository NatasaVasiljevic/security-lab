using Platform.Identity.Models.Mfa;

namespace Platform.Identity.Interfaces.Mfa;

public interface IAuthenticatedBackupCodeGenerationService
{
    /// <summary>
    /// Generates or regenerates backup codes for the owner
    /// of a valid active session after password verification.
    /// Raw codes are returned only after successful persistence.
    /// </summary>
    Task<BackupCodeGenerationResult> GenerateAsync(
        string? rawToken,
        string? currentPassword,
        string correlationId,
        CancellationToken cancellationToken = default);
}