using Platform.Access.Domain.Enums;
using Platform.Membership.Contracts;
namespace Platform.Membership.Infrastructure.Accounts;
/// <summary>
/// Podrazumevana implementacija dok Platform.Api ne registruje pravi adapter:
/// nijedan nalog "ne postoji", pa nijedan upis ne prolazi (fail-closed).
/// </summary>
public sealed class UnavailableAccountStatusReader : IAccountStatusReader
{
    // #323: otkazan zahtev vraća otkazan ValueTask, bez bacanja izuzetka (isto kao ACC-05).
    public ValueTask<ReadResult<AccountState>> GetStatusAsync(
Guid accountId,
CancellationToken cancellationToken = default) =>
    cancellationToken.IsCancellationRequested
        ? ValueTask.FromCanceled<ReadResult<AccountState>>(cancellationToken)
        : ValueTask.FromResult(ReadResult<AccountState>.NotFound);
}