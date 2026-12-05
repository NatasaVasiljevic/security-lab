using Platform.Identity.Models.Mfa;

namespace Platform.Identity.Interfaces.Mfa;

public interface IBackupCodeGenerationService
{
    /// <summary>
    /// Generates a new collection of backup codes and
    /// atomically replaces the account's unused codes.
    ///
    /// The caller must already have been authorized by
    /// the trusted MFA workflow.
    ///
    /// Raw codes are returned only after successful
    /// persistence and must never be logged.
    /// </summary>
    Task<BackupCodeGenerationResult> GenerateAsync(
        Guid userId,
        CancellationToken cancellationToken = default);
}