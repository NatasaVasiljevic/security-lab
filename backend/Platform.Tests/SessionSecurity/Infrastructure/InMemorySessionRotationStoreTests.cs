using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;
using Platform.SessionSecurity.Infrastructure;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.Infrastructure;

[TestFixture]
public sealed class InMemorySessionRotationStoreTests
{
    private const string OldHash = "OLD-HASH";
    private const string NewHash = "NEW-HASH";
    private const string UserA = "user-a";
    private const int ConcurrentCalls = 50;

    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid ChainA = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid ChainB = new("66666666-7777-8888-9999-000000000000");

    [Test]
    public async Task RotateAsync_WhenManyCallsUseSameOldHash_ExactlyOneRotates()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);

        var statuses = await Task.WhenAll(Enumerable.Range(0, ConcurrentCalls).Select(index =>
            Task.Run(async () => await store.RotateAsync(OldHash, Replacement(ChainA, $"NEW-{index}"), Now))));

        Assert.Multiple(() =>
        {
            Assert.That(statuses.Count(status => status == SessionRotationStoreStatus.Rotated), Is.EqualTo(1));
            Assert.That(
                statuses.Count(status => status == SessionRotationStoreStatus.AlreadyRevoked),
                Is.EqualTo(ConcurrentCalls - 1));
        });
    }

    [Test]
    public async Task RotateAsync_WhenRotated_RevokesOldAndStoresReplacementAsPending()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);

        var status = await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);

        var old = await FindAsync(store, OldHash);
        var replacement = await FindAsync(store, NewHash);
        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.Rotated));
            Assert.That(old?.RevokedAt, Is.EqualTo(Now));
            Assert.That(replacement?.IsPendingActivation, Is.True);
            Assert.That(replacement?.IsActiveAt(Now), Is.False);
        });
    }

    [Test]
    public async Task RotateAsync_WhenOldHashIsUnknown_ReturnsNotFoundAndStoresNothing()
    {
        var store = new InMemorySessionRotationStore();

        var status = await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.NotFound));
            Assert.That(await FindAsync(store, NewHash), Is.Null);
        });
    }

    [Test]
    public async Task RotateAsync_WhenOldSessionIsPendingActivation_ReturnsNotFoundAndChangesNothing()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Replacement(ChainA, OldHash)).IsSuccess, Is.True);

        var status = await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.NotFound));
            Assert.That(await FindAsync(store, NewHash), Is.Null);
            Assert.That((await FindAsync(store, OldHash))?.IsRevoked, Is.False);
        });
    }

    [Test]
    public async Task RotateAsync_WhenOldSessionIsRevoked_ReturnsAlreadyRevokedAndStoresNothing()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash) with { RevokedAt = Now.AddMinutes(-1) }).IsSuccess, Is.True);

        var status = await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.AlreadyRevoked));
            Assert.That(await FindAsync(store, NewHash), Is.Null);
        });
    }

    [Test]
    public async Task RotateAsync_WhenOldSessionReachedAbsoluteExpiry_ReturnsExpiredAndChangesNothing()
    {
        var store = new InMemorySessionRotationStore();
        var old = Session(ChainA, OldHash);
        Assert.That(store.Add(old).IsSuccess, Is.True);

        var status = await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), old.AbsoluteExpiresAt);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.Expired));
            Assert.That(await FindAsync(store, NewHash), Is.Null);
            Assert.That((await FindAsync(store, OldHash))?.IsRevoked, Is.False);
        });
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task RotateAsync_WhenReplacementChangesChainOrAbsoluteExpiry_ReturnsInvalidReplacementAndChangesNothing(
        bool changeChain, bool extendExpiry)
    {
        var store = new InMemorySessionRotationStore();
        var old = Session(ChainA, OldHash);
        Assert.That(store.Add(old).IsSuccess, Is.True);
        var replacement = Replacement(changeChain ? ChainB : ChainA, NewHash) with
        {
            AbsoluteExpiresAt = extendExpiry ? old.AbsoluteExpiresAt.AddHours(1) : old.AbsoluteExpiresAt,
        };

        var status = await store.RotateAsync(OldHash, replacement, Now);

        Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.InvalidReplacement));

        await AssertUnchangedAsync(store);
    }

    [Test]
    public async Task RotateAsync_WhenReplacementIsNotPendingActivation_ReturnsInvalidReplacementAndChangesNothing()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);

        var status = await store.RotateAsync(OldHash, Session(ChainA, NewHash), Now);

        Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.InvalidReplacement));

        await AssertUnchangedAsync(store);
    }

    [Test]
    public async Task ActivateAsync_WhenReplacementIsPending_MakesItActive()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);
        await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);

        var activated = await store.ActivateAsync(NewHash, Now);

        var replacement = await FindAsync(store, NewHash);
        Assert.Multiple(() =>
        {
            Assert.That(activated.IsSuccess, Is.True);
            Assert.That(replacement?.IsActiveAt(Now), Is.True);
        });
    }

    [TestCase("not pending")]
    [TestCase("revoked")]
    [TestCase("expired")]
    [TestCase("unknown")]
    public async Task ActivateAsync_WhenSessionCannotBeActivated_ReturnsRotationConflictAndChangesNothing(string state)
    {
        var store = new InMemorySessionRotationStore();
        var session = state switch
        {
            "not pending" => Session(ChainA, NewHash),
            "revoked" => Replacement(ChainA, NewHash) with { RevokedAt = Now.AddMinutes(-1) },
            _ => Replacement(ChainA, NewHash),
        };
        if (state != "unknown")
        {
            Assert.That(store.Add(session).IsSuccess, Is.True);
        }

        var activateAt = state == "expired" ? session.AbsoluteExpiresAt : Now;

        var activated = await store.ActivateAsync(NewHash, activateAt);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(activated.IsSuccess, Is.False);
            Assert.That(activated.Error, Is.EqualTo(SessionRotationCodes.RotationConflict));
            Assert.That(await FindAsync(store, NewHash), Is.EqualTo(state == "unknown" ? null : session));
        });
    }

    [Test]
    public async Task ActivateAsync_WhenChainWasRevokedAfterRotation_ReturnsRotationConflict()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);
        await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);
        await store.RevokeChainAsync(ChainA, Now);

        var activated = await store.ActivateAsync(NewHash, Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(activated.IsSuccess, Is.False);
            Assert.That(activated.Error, Is.EqualTo(SessionRotationCodes.RotationConflict));
            Assert.That((await FindAsync(store, NewHash))?.IsActiveAt(Now), Is.False);
        });
    }

    [Test]
    public async Task RevokeChainAsync_WhenCalledAgain_RevokesNothingAndKeepsFirstRevocationTime()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);
        await store.RevokeChainAsync(ChainA, Now);

        var revokedAgain = await store.RevokeChainAsync(ChainA, Now.AddMinutes(5));

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(revokedAgain.Value, Is.Zero);
            Assert.That((await FindAsync(store, OldHash))?.RevokedAt, Is.EqualTo(Now));
        });
    }

    [Test]
    public async Task RevokeChainAsync_RevokesOnlySessionsOfThatChain()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, "A-1")).IsSuccess, Is.True);
        Assert.That(store.Add(Session(ChainA, "A-2")).IsSuccess, Is.True);
        Assert.That(store.Add(Session(ChainB, "B-1")).IsSuccess, Is.True);

        var revoked = await store.RevokeChainAsync(ChainA, Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(revoked.Value, Is.EqualTo(2));
            Assert.That((await FindAsync(store, "A-1"))?.IsRevoked, Is.True);
            Assert.That((await FindAsync(store, "A-2"))?.IsRevoked, Is.True);
            Assert.That((await FindAsync(store, "B-1"))?.IsRevoked, Is.False);
        });
    }

    [Test]
    public async Task RevokeChainAsync_RevokesPendingReplacementSoItCanNeverBeActivated()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);
        await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);

        var revoked = await store.RevokeChainAsync(ChainA, Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(revoked.Value, Is.EqualTo(1));
            Assert.That((await FindAsync(store, NewHash))?.IsRevoked, Is.True);
            Assert.That((await store.ActivateAsync(NewHash, Now)).IsSuccess, Is.False);
        });
    }

    [Test]
    public async Task RevokeAllForSubjectAsync_RevokesSessionsCreatedByRotation()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);
        Assert.That(store.Add(Session(ChainB, "OTHER-USER") with { SubjectId = "user-b" }).IsSuccess, Is.True);
        await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);
        await store.ActivateAsync(NewHash, Now);

        var revoked = await store.RevokeAllForSubjectAsync(UserA, Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(revoked.Value, Is.EqualTo(1));
            Assert.That((await FindAsync(store, NewHash))?.IsRevoked, Is.True);
            Assert.That((await FindAsync(store, "OTHER-USER"))?.IsRevoked, Is.False);
        });
    }

    [Test]
    public async Task RotateAsync_WhenReplacementHashIsAlreadyStored_ReturnsInvalidReplacementAndChangesNothing()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);
        Assert.That(store.Add(Session(ChainB, NewHash)).IsSuccess, Is.True);

        var status = await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.InvalidReplacement));
            Assert.That((await FindAsync(store, OldHash))?.IsRevoked, Is.False);
            Assert.That((await FindAsync(store, NewHash))?.ChainId, Is.EqualTo(ChainB));
        });
    }

    [Test]
    public void Add_WhenTokenHashAlreadyExists_ReturnsRotationConflict()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);

        var added = store.Add(Session(ChainB, OldHash));

        Assert.That(added.Error, Is.EqualTo(SessionRotationCodes.RotationConflict));
    }

    [Test]
    public void Add_WhenSessionIsNull_ReturnsInvalidRequest()
    {
        var store = new InMemorySessionRotationStore();

        Assert.That(store.Add(null).Error, Is.EqualTo(SessionRotationCodes.InvalidRequest));
    }

    [Test]
    public async Task RotateAsync_WhenReplacementIsNull_ReturnsInvalidReplacementAndChangesNothing()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);

        var status = await store.RotateAsync(OldHash, null!, Now);

        Assert.That(status, Is.EqualTo(SessionRotationStoreStatus.InvalidReplacement));
        await AssertUnchangedAsync(store);
    }

    [Test]
    public async Task Operations_WhenCancellationIsRequested_ReturnCancelledAndChangeNothing()
    {
        var store = new InMemorySessionRotationStore();
        Assert.That(store.Add(Session(ChainA, OldHash)).IsSuccess, Is.True);
        var cancelled = new CancellationToken(canceled: true);

        var found = await store.FindAsync(OldHash, cancelled);
        var rotated = await store.RotateAsync(OldHash, Replacement(ChainA, NewHash), Now, cancelled);
        var activated = await store.ActivateAsync(OldHash, Now, cancelled);
        var revokedChain = await store.RevokeChainAsync(ChainA, Now, cancelled);
        var revokedAll = await store.RevokeAllForSubjectAsync(UserA, Now, cancelled);

        Assert.Multiple(() =>
        {
            Assert.That(found.Error, Is.EqualTo(SessionRotationCodes.Cancelled));
            Assert.That(rotated, Is.EqualTo(SessionRotationStoreStatus.Cancelled));
            Assert.That(activated.Error, Is.EqualTo(SessionRotationCodes.Cancelled));
            Assert.That(revokedChain.Error, Is.EqualTo(SessionRotationCodes.Cancelled));
            Assert.That(revokedAll.Error, Is.EqualTo(SessionRotationCodes.Cancelled));
        });
        await AssertUnchangedAsync(store);
    }

    [Test]
    public async Task FindAsync_WhenHashIsUnknown_ReturnsSessionNotFound()
    {
        var store = new InMemorySessionRotationStore();

        var found = await store.FindAsync(OldHash);

        Assert.That(found.Error, Is.EqualTo(SessionRotationCodes.SessionNotFound));
    }

    private static async Task<RotatableSession?> FindAsync(InMemorySessionRotationStore store, string tokenHash) =>
        await store.FindAsync(tokenHash) is { IsSuccess: true } found ? found.Value : null;

    private static async Task AssertUnchangedAsync(InMemorySessionRotationStore store)
    {
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await FindAsync(store, NewHash), Is.Null);
            Assert.That((await FindAsync(store, OldHash))?.IsRevoked, Is.False);
        });
    }

    private static RotatableSession Session(Guid chainId, string tokenHash) =>
        new(chainId, UserA, tokenHash, SessionPrivilegeLevel.Authenticated, Now, Now.AddHours(8));

    private static RotatableSession Replacement(Guid chainId, string tokenHash) =>
        Session(chainId, tokenHash) with { IsPendingActivation = true };
}
