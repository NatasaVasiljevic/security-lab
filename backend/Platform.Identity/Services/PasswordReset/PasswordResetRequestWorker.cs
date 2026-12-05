using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Identity.Interfaces.PasswordReset;

namespace Platform.Identity.Services.PasswordReset;

public sealed class PasswordResetRequestWorker(
    IPasswordResetRequestQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<PasswordResetRequestWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        await foreach (string normalizedEmail in
            queue.ReadAllAsync(stoppingToken))
        {
            stoppingToken.ThrowIfCancellationRequested();

            try
            {
                await using AsyncServiceScope scope =
                    scopeFactory.CreateAsyncScope();

                IPasswordResetAccountReader accountReader =
                    scope.ServiceProvider
                        .GetRequiredService<
                            IPasswordResetAccountReader>();

                Guid accountId =
                    await accountReader.FindActiveAccountIdAsync(
                        normalizedEmail,
                        stoppingToken);

                stoppingToken.ThrowIfCancellationRequested();

                if (accountId == Guid.Empty)
                {
                    continue;
                }

                IPasswordResetTokenIssuer tokenIssuer =
                    scope.ServiceProvider
                        .GetRequiredService<
                            IPasswordResetTokenIssuer>();

                await tokenIssuer.IssueAsync(
                    accountId,
                    stoppingToken);
            }
            catch (Exception)
            {
                stoppingToken.ThrowIfCancellationRequested();

                logger.LogWarning(
                    "Password reset background processing failed.");
            }
        }
    }
}
