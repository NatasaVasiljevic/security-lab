using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;

namespace Team21.Acc.Infrastructure.Groups.Defaults;

/// <summary>
/// Fail-closed module default until the host supplies an authoritative account reader.
/// </summary>
public sealed class DenyAllAccountStatusReader : IAccountStatusReader
{
    public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
        Task.FromResult(AccountStatus.Inactive);
}
