using System.Data.Common;
using Platform.Identity.Entities;

namespace Platform.Identity.Interfaces.Accounts;

/// <summary>
/// IDN-01: writes new accounts to <c>identity.accounts</c>, the table login (IDN-02) and the OIDC linker (IDN-08)
/// read. The account and its Audit record are stored in one transaction (same pattern as IDN-03).
/// </summary>
public interface IAccountRegistrationStore
{
    /// <summary>Opens one transaction. Nothing is stored unless <see cref="IAccountRegistrationUnitOfWork.CommitAsync"/> is called.</summary>
    Task<IAccountRegistrationUnitOfWork> BeginAsync(CancellationToken ct = default);
}

/// <summary>Disposing without a commit rolls everything back.</summary>
public interface IAccountRegistrationUnitOfWork : IAsyncDisposable
{
    /// <summary>The open database transaction, so that the Audit record can be written in it.</summary>
    DbTransaction Transaction { get; }

    /// <summary>True when any account (whatever its status) already has this normalized e-mail.</summary>
    Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken ct = default);

    /// <summary>
    /// Inserts the account in the open transaction. The unique index <c>ux_accounts_email</c> is the last line of
    /// defence against two concurrent registrations: the second one gets a <c>DbUpdateException</c> (unique violation).
    /// </summary>
    Task AddAsync(UserAccount account, CancellationToken ct = default);

    Task CommitAsync(CancellationToken ct = default);
}