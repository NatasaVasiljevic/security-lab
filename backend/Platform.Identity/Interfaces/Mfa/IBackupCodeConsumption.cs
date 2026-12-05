namespace Platform.Identity.Interfaces.Mfa;

public interface IBackupCodeConsumption
{
    /// <summary>
    /// Atomically consumes one unused backup code
    /// belonging to the specified account.
    ///
    /// Returns true only when exactly one code
    /// has been successfully consumed.
    ///
    /// This operation does not authenticate the caller
    /// or create an authenticated session.
    /// </summary>
    Task<bool> TryConsumeAsync(
        Guid userId,
        string codeHash,
        DateTimeOffset consumedAt,
        CancellationToken cancellationToken = default);
}