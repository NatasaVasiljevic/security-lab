using Platform.Identity.Models.Mfa;

namespace Platform.Identity.Interfaces.Mfa;

public interface IBackupCodeRedemptionService
{
    /// <summary>
    /// Validates and consumes a backup code for an account
    /// already identified by the trusted MFA workflow.
    ///
    /// Successful redemption alone does not authorize
    /// access or elevate the authentication level.
    /// </summary>
    Task<BackupCodeRedemptionResult> RedeemAsync(
        Guid userId,
        string backupCode,
        CancellationToken cancellationToken = default);
}