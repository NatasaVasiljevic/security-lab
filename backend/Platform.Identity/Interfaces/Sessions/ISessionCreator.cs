using Platform.Identity.Enums;
using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Interfaces.Sessions;

/// <summary>
/// What login needs from the session store (US-03). ISessionManager has no "create", so this is the
/// proposed contract. Every call must produce a NEW token (session fixation protection).
/// Returns a <see cref="SessionCreationResult"/> and does not throw for an expected failure:
/// <c>Unavailable</c> when the store cannot create a session or the level is not defined (login then answers 503),
/// <c>AccountNotActive</c> when the account is not active when the session would be stored (blocked or archived
/// after login checked it; login then answers like any other refused login).
/// </summary>
public interface ISessionCreator
{
    Task<SessionCreationResult> CreateAsync(Guid userId, AuthLevel level, CancellationToken ct = default);
}
