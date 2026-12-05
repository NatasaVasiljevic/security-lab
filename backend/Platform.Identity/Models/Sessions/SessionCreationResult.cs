
using Platform.Identity.Enums.Sessions;

namespace Platform.Identity.Models.Sessions;

/// <summary>
/// Result of <c>ISessionCreator.CreateAsync</c> (IDN-03). <see cref="Session"/> is set only when
/// <see cref="Outcome"/> is <see cref="SessionCreationOutcome.Created"/>.
/// </summary>
public sealed record SessionCreationResult(SessionCreationOutcome Outcome, IssuedSession? Session = null)
{
    public static SessionCreationResult Issued(IssuedSession session) =>
        new(SessionCreationOutcome.Created, session);

    public static SessionCreationResult AccountNotActive { get; } =
        new(SessionCreationOutcome.AccountNotActive);

    public static SessionCreationResult CredentialsOutdated { get; } =
        new(SessionCreationOutcome.CredentialsOutdated);

    public static SessionCreationResult Unavailable { get; } =
        new(SessionCreationOutcome.Unavailable);
}
