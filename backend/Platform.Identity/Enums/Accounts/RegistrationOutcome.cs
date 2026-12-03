namespace Platform.Identity.Enums.Accounts;

public enum RegistrationOutcome
{
    Created,
    IdentifierTaken,
    InvalidInput,

        /// <summary>
    /// The database or the Audit record failed, so success is not confirmed (503). A failure before the commit stores
    /// nothing; a failure during the commit leaves the outcome unknown, so the caller checks before trying again.
    /// </summary>
    Unavailable
}