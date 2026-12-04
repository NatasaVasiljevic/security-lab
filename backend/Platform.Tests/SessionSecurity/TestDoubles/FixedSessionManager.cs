using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Hand-written <see cref="ISessionManager"/> that knows one session token and answers it with a fixed session,
/// as the real validation would after reading <c>identity.sessions</c>. Any other token is unknown. It never
/// revokes or lists sessions.
/// </summary>
internal sealed class FixedSessionManager(string knownToken, ValidateSession session) : ISessionManager
{
    public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
        Task.FromResult(token == knownToken ? session : null);

    public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
        Task.FromResult(0);

    public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SessionInfo>>([]);
}
