using Platform.Api.Modules.Team21.Integration;
using Platform.Identity.Models.Accounts;
using IdentityAccountStatus = Platform.Identity.Enums.AccountStatus;
using IdentityAccountStatusReader = Platform.Identity.Interfaces.Accounts.IAccountStatusReader;
using Team21AccountStatus = Team21.Acc.Core.Groups.Visibility.AccountStatus;

namespace Platform.Tests.Team21;

public class SessionAccountStatusReaderTests
{
    [TestCase(IdentityAccountStatus.Active, Team21AccountStatus.Active)]
    [TestCase(IdentityAccountStatus.Blocked, Team21AccountStatus.Blocked)]
    [TestCase(IdentityAccountStatus.Archived, Team21AccountStatus.Inactive)]
    [TestCase((IdentityAccountStatus)123, Team21AccountStatus.Inactive)]
    public async Task GetStatusAsync_UsesRequestedAccountAndMapsStatus(
        IdentityAccountStatus sourceStatus, Team21AccountStatus expected)
    {
        var id = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var identity = new IdentityReader((accountId, ct) =>
        {
            Assert.That(accountId, Is.EqualTo(id));
            Assert.That(ct, Is.EqualTo(cancellation.Token));
            return Task.FromResult<AccountSnapshot?>(new AccountSnapshot(id, sourceStatus));
        });

        var status = await new SessionAccountStatusReader(identity).GetStatusAsync(id, cancellation.Token);

        Assert.That(status, Is.EqualTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GetStatusAsync_MissingOrDifferentAccount_IsInactive(bool differentAccount)
    {
        var identity = new IdentityReader((_, _) => Task.FromResult(
            differentAccount ? new AccountSnapshot(Guid.NewGuid(), IdentityAccountStatus.Active) : null));

        var status = await new SessionAccountStatusReader(identity).GetStatusAsync(Guid.NewGuid());

        Assert.That(status, Is.EqualTo(Team21AccountStatus.Inactive));
    }

    [Test]
    public async Task GetStatusAsync_EmptyId_IsInactiveWithoutLookup()
    {
        var identity = new IdentityReader((_, _) => Task.FromResult<AccountSnapshot?>(null));

        var status = await new SessionAccountStatusReader(identity).GetStatusAsync(Guid.Empty);

        Assert.That(status, Is.EqualTo(Team21AccountStatus.Inactive));
        Assert.That(identity.Calls, Is.Zero);
    }

    [Test]
    public void GetStatusAsync_IdentityLookupFails_PropagatesFailure()
    {
        var failure = new InvalidOperationException("Identity lookup failed.");
        var identity = new IdentityReader((_, _) => Task.FromException<AccountSnapshot?>(failure));

        var error = Assert.ThrowsAsync<InvalidOperationException>(
            () => new SessionAccountStatusReader(identity).GetStatusAsync(Guid.NewGuid()));

        Assert.That(error, Is.SameAs(failure));
    }

    [Test]
    public void GetStatusAsync_IdentityLookupCancelled_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var identity = new IdentityReader((_, ct) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<AccountSnapshot?>(ct);
        });

        var error = Assert.CatchAsync<OperationCanceledException>(
            () => new SessionAccountStatusReader(identity).GetStatusAsync(Guid.NewGuid(), cancellation.Token));

        Assert.That(error!.CancellationToken, Is.EqualTo(cancellation.Token));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void GetStatusAsync_AlreadyCancelled_ReturnsCancelledTaskWithoutLookup(bool emptyAccountId)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var identity = new IdentityReader((_, _) => Task.FromResult<AccountSnapshot?>(null));

        var accountId = emptyAccountId ? Guid.Empty : Guid.NewGuid();
        var task = new SessionAccountStatusReader(identity).GetStatusAsync(accountId, cancellation.Token);
        var error = Assert.CatchAsync<OperationCanceledException>(() => task);

        Assert.Multiple(() =>
        {
            Assert.That(task.IsCanceled, Is.True);
            Assert.That(error!.CancellationToken, Is.EqualTo(cancellation.Token));
            Assert.That(identity.Calls, Is.Zero);
        });
    }

    private sealed class IdentityReader(
        Func<Guid, CancellationToken, Task<AccountSnapshot?>> lookup) : IdentityAccountStatusReader
    {
        public int Calls { get; private set; }

        public Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return lookup(accountId, cancellationToken);
        }
    }
}
