using Platform.Api.Modules.Access;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;

namespace Platform.Api.Modules.Administration.Api;

/// <summary>Fresh Identity scopes, including repeated checks within a single request.</summary>
public sealed class IdentityAdministrationAccounts(IServiceScopeFactory scopes,
    ILogger<IdentityAdministrationAccounts> logger) : IAccountReader
{
    public async ValueTask<PortResult<AccountSnapshot>> FindAccountAsync(Guid id, CancellationToken ct = default)
    {
        if (id == Guid.Empty) return PortResult<AccountSnapshot>.Missing();
        if (ct.IsCancellationRequested) return PortResult<AccountSnapshot>.Offline();
        return await CourseworkDependency.OrAsync<PortResult<AccountSnapshot>>(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var account = await scope.ServiceProvider.GetRequiredService<IAccountStatusReader>().FindAsync(id, ct);
            return account is not null && account.Id == id
                ? PortResult<AccountSnapshot>.Found(new(id, account.Status == AccountStatus.Active))
                : PortResult<AccountSnapshot>.Missing();
        }, () =>
        {
            if (!ct.IsCancellationRequested) logger.LogWarning("ADM-08 account provider unavailable.");
            return PortResult<AccountSnapshot>.Offline();
        });
    }
}

public sealed class AdministrationSessions(IServiceScopeFactory scopes)
{
    public async ValueTask<PortStatus> CheckActorAsync(string? token, Guid actor, CancellationToken ct)
    {
        var check = await CheckAsync(token, ct);
        if (check.Status == PortStatus.Unavailable) return PortStatus.Unavailable;
        return check.Status == PortStatus.Ok && actor != Guid.Empty && check.Value?.UserId == actor
            ? PortStatus.Ok : PortStatus.NotFound;
    }

    public async ValueTask<PortResult<ValidateSession>> CheckAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 512) return PortResult<ValidateSession>.Missing();
        if (ct.IsCancellationRequested) return PortResult<ValidateSession>.Offline();
        return await CourseworkDependency.OrAsync<PortResult<ValidateSession>>(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var session = await scope.ServiceProvider.GetRequiredService<ISessionManager>().ValidateAsync(token, ct);
            return session is { Level: AuthLevel.Active } && session.UserId != Guid.Empty
                ? PortResult<ValidateSession>.Found(session) : PortResult<ValidateSession>.Missing();
        }, PortResult<ValidateSession>.Offline);
    }
}
