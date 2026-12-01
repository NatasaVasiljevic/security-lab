using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Prerequisites.Tests;

internal static class PrerequisiteSessionTestSupport
{
    public static void Register(
        IServiceCollection services,
        Guid? subjectId)
    {
        services.RemoveAll<ISessionManager>();
        services.AddSingleton<ISessionManager>(
            new TestSessionManager(subjectId));

        services.RemoveAll<IAccountStatusReader>();
        services.AddSingleton<IAccountStatusReader>(
            new TestAccounts(subjectId));
    }

    public static void Authenticate(
        HttpClient client,
        Guid subjectId)
    {
        client.DefaultRequestHeaders.Add(
            "Cookie",
            $"{SessionCookie.Name}={subjectId}");
    }

    private sealed class TestAccounts(
        Guid? subjectId) : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(
            Guid accountId,
            CancellationToken cancellationToken = default)
        {
            AccountSnapshot? snapshot =
                subjectId == accountId
                    ? new AccountSnapshot(
                        accountId,
                        AccountStatus.Active)
                    : null;

            return Task.FromResult(snapshot);
        }
    }

    private sealed class TestSessionManager(
        Guid? subjectId) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            var isValid = subjectId.HasValue &&
                          token == subjectId.Value.ToString();

            return Task.FromResult<ValidateSession?>(
                isValid
                    ? new ValidateSession(
                        Guid.NewGuid(),
                        subjectId!.Value,
                        AuthLevel.Active)
                    : null);
        }

        public Task<int> RevokeAllForUser(
            Guid userId,
            string reason,
            CancellationToken cancellationToken = default)
            => Task.FromResult(0);

        public Task<bool> RevokeSession(
            Guid ownerUserId,
            Guid sessionHandle,
            CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(
            Guid userId,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<SessionInfo>>(
                Array.Empty<SessionInfo>());
    }
}