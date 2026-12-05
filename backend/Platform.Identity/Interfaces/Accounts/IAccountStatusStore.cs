using System.Data.Common;
using Platform.Identity.Entities;
using Platform.Identity.Enums;

namespace Platform.Identity.Interfaces.Accounts;

/// <summary>
/// IDN-03 / ADM-02: the single place where an account status is written. It is the same PostgreSQL
/// store (<c>identity.accounts</c>) that login reads, so a changed status is seen by the next login.
/// </summary>
public interface IAccountStatusStore
{
    /// <summary>Opens one transaction. Nothing is stored unless <see cref="IAccountStatusUnitOfWork.CommitAsync"/> is called.</summary>
    Task<IAccountStatusUnitOfWork> BeginAsync(CancellationToken ct = default);
}

/// <summary>Disposing without a commit rolls everything back.</summary>
public interface IAccountStatusUnitOfWork : IAsyncDisposable
{
    /// <summary>The open database transaction, so that the Audit record can be written in it.</summary>
    DbTransaction Transaction { get; }

    /// <summary>Reads the account and locks its row until the transaction ends, so two changes cannot interleave.</summary>
    Task<UserAccount?> FindForUpdateAsync(Guid accountId, CancellationToken ct = default);

    /// <summary>
    /// Stores the new status. Blocking or archiving also revokes every active session of the account,
    /// in the same transaction. Returns the number of revoked sessions.
    /// </summary>
    Task<int> ApplyAsync(UserAccount account, AccountStatus newStatus, CancellationToken ct = default);

    /// <summary>
    /// IDN-05: clears the lockout of an account read by <see cref="FindForUpdateAsync"/> (counter to 0, no lockout end).
    /// Returns the lockout end that was cleared, or null when the account is not locked at <paramref name="now"/>;
    /// in that case nothing changes. The status and the sessions are never touched.
    /// </summary>
    Task<DateTimeOffset?> ClearLockoutAsync(UserAccount account, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// IDN-05 (#270): clears the MFA lockout of the account in the same transaction (<c>identity.mfa_credentials</c>:
    /// counter to 0, no lockout end). Call it after <see cref="FindForUpdateAsync"/> has locked the account row.
    /// Returns the MFA lockout end that was cleared, or null when the account has no MFA row or no MFA lockout is
    /// active at <paramref name="now"/> (expired, or ends exactly at <paramref name="now"/>); in that case nothing
    /// changes. Whether MFA is enabled, the secret and the last time step are never touched. The MFA row must not
    /// already be tracked by this context: as with <see cref="FindForUpdateAsync"/>, the read would not refresh a
    /// tracked instance.
    /// </summary>
    Task<DateTimeOffset?> ClearMfaLockoutAsync(Guid accountId, DateTimeOffset now, CancellationToken ct = default);

    Task CommitAsync(CancellationToken ct = default);
}
