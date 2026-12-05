using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models.Mfa;

namespace Platform.Identity.Services.Mfa;

public sealed class BackupCodeRedemptionService(
    IBackupCodeGenerator backupCodeGenerator,
    IBackupCodeConsumption backupCodeConsumption,
    TimeProvider timeProvider,
    ILogger<BackupCodeRedemptionService> logger)
    : IBackupCodeRedemptionService
{
    public async Task<BackupCodeRedemptionResult> RedeemAsync(
        Guid userId,
        string backupCode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (userId == Guid.Empty ||
            backupCode is not { Length: 35 })
        {
            return BackupCodeRedemptionResult.Rejected();
        }

        try
        {
            if (!backupCodeGenerator.TryComputeHash(
                    backupCode,
                    out string codeHash) ||
                !BackupCodeHashValidator.IsValid(codeHash))
            {
                return BackupCodeRedemptionResult.Rejected();
            }

            DateTimeOffset now =
                timeProvider.GetUtcNow();

            if (now == default ||
                now == DateTimeOffset.MaxValue)
            {
                return BackupCodeRedemptionResult.Unavailable();
            }

            cancellationToken.ThrowIfCancellationRequested();

            bool consumed =
                await backupCodeConsumption.TryConsumeAsync(
                    userId,
                    codeHash,
                    now,
                    cancellationToken);

            return consumed
                ? BackupCodeRedemptionResult.Success()
                : BackupCodeRedemptionResult.Rejected();
        }
        catch (Exception exception) when (
            exception is DbException or
                DbUpdateException or
                CryptographicException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning(
                "MFA backup code redemption failed because a required operation was unsuccessful.");

            return BackupCodeRedemptionResult.Unavailable();
        }
    }
}