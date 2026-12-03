namespace Platform.Identity.Interfaces.Accounts;

/// <summary>REV-05: the e-mail shown for an account in other modules (decision history, revision author).</summary>
public interface IAccountEmailReader
{
    /// <summary>E-mail per found account. Unknown IDs are simply missing from the result.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindEmailsAsync(IReadOnlyCollection<Guid> accountIds,
        CancellationToken cancellationToken = default);
}
