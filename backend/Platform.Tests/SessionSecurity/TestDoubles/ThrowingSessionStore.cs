using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>Simulates an <see cref="ISessionStore"/> whose revocation fails with a database error.</summary>
internal sealed class ThrowingSessionStore(Exception exception) : ISessionStore
{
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

    public Task<Session?> RevokeByTokenAsync(string rawToken, CancellationToken ct) => throw exception;
}
