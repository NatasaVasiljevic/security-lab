using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.Sessions;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Hand-written <see cref="ISessionStore"/> that knows at most one token and revokes it once;
/// any other token is unknown. Records every token it was asked to revoke. The other members are
/// not used by the callers this double supports and return "nothing" (#323).
/// </summary>
internal sealed class FixedSessionStore(string? knownToken, Session? session) : ISessionStore
{
    private bool _revoked;

    public List<string> RevokedTokens { get; } = [];

    public Task<(string RawToken, Session Session)> CreateAsync(
        Guid userId, AuthLevel level, TimeSpan lifetime, CancellationToken ct) =>
        Task.FromResult<(string RawToken, Session Session)>(default);

    public Task<(string RawToken, Session Session)?> CreateForActiveAccountAsync(
        Guid userId, AuthLevel level, TimeSpan lifetime, CancellationToken ct) =>
        Task.FromResult<(string RawToken, Session Session)?>(null);

    public Task<StoredSessionCreation> CreateForVerifiedCredentialsAsync(
        VerifiedCredentialStamp stamp, AuthLevel level, TimeSpan lifetime, CancellationToken ct) =>
        Task.FromResult(StoredSessionCreation.AccountNotActive);

    public Task<Session?> FindByTokenAsync(string rawToken, CancellationToken ct) =>
        Task.FromResult<Session?>(null);

    public Task TouchAsync(Session session, DateTimeOffset now, CancellationToken ct) => Task.CompletedTask;

    public Task<Session?> RevokeByTokenAsync(string rawToken, CancellationToken ct)
    {
        RevokedTokens.Add(rawToken);
        if (_revoked || rawToken != knownToken)
        {
            return Task.FromResult<Session?>(null);
        }

        _revoked = true;
        return Task.FromResult(session);
    }
}
