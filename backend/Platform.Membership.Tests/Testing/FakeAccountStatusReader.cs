using Platform.Access.Domain.Enums;
using Platform.Membership.Contracts;
namespace Platform.Membership.Tests.Testing;

internal sealed class FakeAccountStatusReader : IAccountStatusReader
{
    private readonly Dictionary<Guid, AccountState> accounts = [];

    /// <summary>Simulira da izvor naloga (Identity baza) ne radi: svaki upit vraća Unavailable.</summary>
    public bool SimulateUnavailable { get; set; }

    public FakeAccountStatusReader With(Guid accountId, AccountState state)
    {
        accounts[accountId] = state;
        return this;
    }
    public ValueTask<ReadResult<AccountState>> GetStatusAsync(
    Guid accountId,
    CancellationToken cancellationToken = default) =>
    ValueTask.FromResult(
        SimulateUnavailable ? ReadResult<AccountState>.Unavailable
        : accounts.TryGetValue(accountId, out var state) ? ReadResult<AccountState>.Found(state)
        : ReadResult<AccountState>.NotFound);
}