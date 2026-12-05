using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;

namespace Platform.Identity.Services.Mfa;

public sealed class BackupCodeGenerationService(
    IBackupCodeGenerator backupCodeGenerator,
    IBackupCodeStore backupCodeStore,
    TimeProvider timeProvider,
    ILogger<BackupCodeGenerationService> logger)
    : IBackupCodeGenerationService
{
    private const int BackupCodeCount = 10;
    private const int MaximumGenerationAttempts = 30;

    public async Task<BackupCodeGenerationResult> GenerateAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (userId == Guid.Empty)
        {
            return BackupCodeGenerationResult.Rejected();
        }

        try
        {
            DateTimeOffset now =
                timeProvider.GetUtcNow();

            if (now == default ||
                now == DateTimeOffset.MaxValue)
            {
                return BackupCodeGenerationResult.Unavailable();
            }

            List<string> rawCodes =
                new(BackupCodeCount);

            List<BackupCodeRecord> records =
                new(BackupCodeCount);

            HashSet<string> uniqueHashes =
                new(StringComparer.Ordinal);

            int attempts = 0;

            while (records.Count < BackupCodeCount &&
                   attempts < MaximumGenerationAttempts)
            {
                cancellationToken.ThrowIfCancellationRequested();

                attempts++;

                string rawCode =
                    backupCodeGenerator.GenerateCode();

                if (rawCode is not { Length: 35 } ||
                    !backupCodeGenerator.TryComputeHash(
                        rawCode,
                        out string codeHash) ||
                    !BackupCodeHashValidator.IsValid(
                        codeHash))
                {
                    return BackupCodeGenerationResult.Unavailable();
                }

                if (!uniqueHashes.Add(codeHash))
                {
                    continue;
                }

                if (!BackupCodeRecord.TryCreate(
                        userId,
                        codeHash,
                        now,
                        out BackupCodeRecord record))
                {
                    return BackupCodeGenerationResult.Unavailable();
                }

                records.Add(record);
                rawCodes.Add(rawCode);
            }

            if (records.Count != BackupCodeCount)
            {
                return BackupCodeGenerationResult.Unavailable();
            }

            cancellationToken.ThrowIfCancellationRequested();

            bool stored =
                await backupCodeStore.TryReplaceUnusedAsync(
                    userId,
                    records,
                    now,
                    cancellationToken);

            if (!stored)
            {
                return BackupCodeGenerationResult.Unavailable();
            }

            return BackupCodeGenerationResult.Success(
                rawCodes);
        }
        catch (Exception exception) when (
            exception is DbException or
                DbUpdateException or
                CryptographicException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning(
                "MFA backup code generation failed because a required operation was unsuccessful.");

            return BackupCodeGenerationResult.Unavailable();
        }
    }
}