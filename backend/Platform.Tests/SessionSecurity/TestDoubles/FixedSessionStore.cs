using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Hand-written <see cref="ISessionStore"/> that knows at most one token and revokes it once;
/// any other token is unknown. <see cref="CreateAsync"/>, <see cref="CreateForActiveAccountAsync"/>,
/// <see cref="FindByTokenAsync"/> and <see cref="TouchAsync"/> are not needed by the callers this
/// double supports.
/// </summary>
internal sealed class FixedSessionStore(string? knownToken, Session? session) : ISessionStore
{
    public int RevokeAttempts { get; private set; }

    public Task<(string RawToken, Session Session)> CreateAsync(
        Guid userId, AuthLevel level, TimeSpan lifetime, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<(string RawToken, Session Session)?> CreateForActiveAccountAsync(
        Guid userId, AuthLevel level, TimeSpan lifetime, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<Session?> FindByTokenAsync(string rawToken, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task TouchAsync(Session session, DateTimeOffset now, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<Session?> RevokeByTokenAsync(string rawToken, CancellationToken ct)
    {
        RevokeAttempts++;
        return Task.FromResult(rawToken == knownToken ? session : null);
    }
}
