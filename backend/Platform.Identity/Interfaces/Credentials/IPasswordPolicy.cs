namespace Platform.Identity.Interfaces.Credentials;

/// <summary>
/// IDN-01: the rules a new password must meet. Kept apart from account registration (SRP), so the same rules can be
/// used wherever a new password is set, and registration can be tested without them.
/// </summary>
public interface IPasswordPolicy
{
    /// <summary>The broken rules, as messages for the user. An empty list means the password is acceptable.</summary>
    IReadOnlyList<string> Check(string? password);
}