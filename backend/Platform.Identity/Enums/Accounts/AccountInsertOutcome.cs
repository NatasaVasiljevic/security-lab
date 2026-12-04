namespace Platform.Identity.Enums.Accounts;

/// <summary>IDN-01: result of inserting a new account in the open registration transaction.</summary>
public enum AccountInsertOutcome
{
    Added,

    /// <summary>
    /// The unique index on the normalized e-mail refused the insert (a concurrent registration won). The transaction
    /// can no longer be used and is rolled back when the unit of work is disposed.
    /// </summary>
    EmailTaken
}