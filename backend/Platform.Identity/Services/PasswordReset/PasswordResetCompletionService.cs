using Microsoft.Extensions.Logging;
using Platform.Identity.Helpers.PasswordReset;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Services.PasswordReset;

public sealed class PasswordResetCompletionService(
    IResetTokenGenerator tokenGenerator,
    IPasswordPolicy passwordPolicy,
    IPasswordResetCompletionStore completionStore,
    ILogger<PasswordResetCompletionService> logger)
    : IPasswordResetCompletionService
{
    public async Task<PasswordResetCompletionResult> CompleteAsync(
        string token,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(token))
        {
            return PasswordResetCompletionResult.Rejected();
        }

        try
        {
            if (!tokenGenerator.TryComputeHash(
                    token,
                    out string tokenHash) ||
                !PasswordResetCompletionHashValidator.IsValid(
                    tokenHash))
            {
                return PasswordResetCompletionResult.Rejected();
            }

            IReadOnlyList<string> passwordErrors =
                passwordPolicy.Check(newPassword);

            if (passwordErrors.Count > 0)
            {
                return PasswordResetCompletionResult.InvalidPassword(
                    passwordErrors);
            }

            cancellationToken.ThrowIfCancellationRequested();

            bool completed =
                await completionStore.TryCompleteAsync(
                    tokenHash,
                    newPassword,
                    cancellationToken);

            return completed
                ? PasswordResetCompletionResult.Success()
                : PasswordResetCompletionResult.Rejected();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning(
                "Password reset completion could not be completed.");

            return PasswordResetCompletionResult.Unavailable();
        }
    }
}
