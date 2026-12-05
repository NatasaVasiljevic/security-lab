using Platform.Identity.Entities;
using Platform.Identity.Enums.Sessions;

namespace Platform.Identity.Models.Sessions;

/// <summary>
/// What <c>ISessionStore.CreateForVerifiedCredentialsAsync</c> did (IDN-03, #524). <see cref="Created"/> is set only
/// when <see cref="Outcome"/> is <see cref="SessionCreationOutcome.Created"/>. It holds the raw session token, so
/// <see cref="ToString"/> prints the outcome only.
/// </summary>
public sealed record StoredSessionCreation(
    SessionCreationOutcome Outcome,
    (string RawToken, Session Session)? Created = null)
{
    public static StoredSessionCreation Issued((string RawToken, Session Session) created) =>
        new(SessionCreationOutcome.Created, created);

    public static StoredSessionCreation AccountNotActive { get; } = new(SessionCreationOutcome.AccountNotActive);

    public static StoredSessionCreation CredentialsOutdated { get; } = new(SessionCreationOutcome.CredentialsOutdated);

    public override string ToString() => $"{nameof(StoredSessionCreation)} {{ Outcome = {Outcome} }}";
}
