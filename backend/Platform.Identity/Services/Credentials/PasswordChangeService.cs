using Microsoft.Extensions.Logging;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Services.Credentials;

/// <summary>
/// Validates authenticated password change requests and
/// delegates the atomic operation to the password change store.
/// </summary>
public sealed class PasswordChangeService(
    IPasswordChangeStore passwordChangeStore,
    IPasswordPolicy passwordPolicy,
    ILogger<PasswordChangeService> logger)
    : IPasswordChangeService
{
    public Task<PasswordChangeResult> ChangePasswordAsync(
        Guid authenticatedUserId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(
            authenticatedUserId,
            currentPassword,
            newPassword,
            () => passwordChangeStore.TryChangeAsync(
                authenticatedUserId,
                currentPassword,
                newPassword,
                cancellationToken),
            cancellationToken);
    }

    public Task<PasswordChangeResult> ChangePasswordForSessionAsync(
        Guid authenticatedUserId,
        Guid sessionHandle,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (sessionHandle == Guid.Empty)
        {
            return Task.FromResult(
                new PasswordChangeResult(
                    PasswordChangeOutcome.NotAuthenticated));
        }

        return ExecuteAsync(
            authenticatedUserId,
            currentPassword,
            newPassword,
            () => passwordChangeStore.TryChangeForSessionAsync(
                authenticatedUserId,
                sessionHandle,
                currentPassword,
                newPassword,
                cancellationToken),
            cancellationToken);
    }

    private async Task<PasswordChangeResult> ExecuteAsync(
        Guid authenticatedUserId,
        string currentPassword,
        string newPassword,
        Func<Task<PasswordChangeOutcome>> operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (authenticatedUserId == Guid.Empty)
        {
            return new PasswordChangeResult(
                PasswordChangeOutcome.NotAuthenticated);
        }

        if (string.IsNullOrEmpty(currentPassword) ||
            currentPassword.Length >
                CredentialVerifier.MaxPasswordLength)
        {
            return new PasswordChangeResult(
                PasswordChangeOutcome.InvalidCurrentPassword);
        }

        try
        {
            IReadOnlyList<string> passwordErrors =
                passwordPolicy.Check(newPassword);

            cancellationToken.ThrowIfCancellationRequested();

            if (passwordErrors.Count > 0)
            {
                return new PasswordChangeResult(
                    PasswordChangeOutcome.InvalidNewPassword);
            }

            PasswordChangeOutcome outcome =
                await operation();

            return new PasswordChangeResult(
                NormalizeOutcome(outcome));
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
                "Password change could not be completed.");

            return new PasswordChangeResult(
                PasswordChangeOutcome.Failed);
        }
    }

    private static PasswordChangeOutcome NormalizeOutcome(
        PasswordChangeOutcome outcome)
    {
        return outcome switch
        {
            PasswordChangeOutcome.Success =>
                PasswordChangeOutcome.Success,

            PasswordChangeOutcome.NotAuthenticated =>
                PasswordChangeOutcome.NotAuthenticated,

            PasswordChangeOutcome.InvalidCurrentPassword =>
                PasswordChangeOutcome.InvalidCurrentPassword,

            PasswordChangeOutcome.InvalidNewPassword =>
                PasswordChangeOutcome.InvalidNewPassword,

            _ => PasswordChangeOutcome.Failed
        };
    }
}