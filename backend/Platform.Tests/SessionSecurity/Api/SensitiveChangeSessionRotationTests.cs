using System.Data.Common;
using Platform.Api.Modules.SessionSecurity.Rotation;
using Platform.Api.Modules.SessionSecurity.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;
using Platform.Tests.SessionSecurity.TestDoubles;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

/// <summary>
/// IDN-11 / IDN-18 (#485): the rotation in a caller's transaction. The caller's transaction is held only while
/// the use case runs, the request is the sensitive change of the given user, and every refusal is null. The
/// store and the audit adapter in that transaction are covered over PostgreSQL in Platform.Identity.Tests
/// (SensitiveChangeSessionRotationIntegrationTests).
/// </summary>
[TestFixture]
public sealed class SensitiveChangeSessionRotationTests
{
    private const string CurrentToken = "current-session-token";
    private const string NewToken = "new-session-token";
    private const string CorrelationId = "corr-485";

    private static readonly Guid UserId = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly DateTimeOffset AbsoluteExpiry = new(2026, 11, 10, 17, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task RotateInTransaction_WhenRotated_ReturnsNewTokenAndUnchangedExpiry()
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rotated(NewToken, AbsoluteExpiry));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);

        var rotated = await rotation.RotateInTransactionAsync(
            CurrentToken, UserId, CorrelationId, new StubDbTransaction(), CancellationToken.None);

        Assert.That(rotated, Is.EqualTo(new RotatedSession(NewToken, AbsoluteExpiry)));
    }

    [Test]
    public async Task RotateInTransaction_SendsTheSensitiveChangeOfTheGivenUser()
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rotated(NewToken, AbsoluteExpiry));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);

        await rotation.RotateInTransactionAsync(
            CurrentToken, UserId, CorrelationId, new StubDbTransaction(), CancellationToken.None);

        var request = useCase.Calls.Single().Request;
        Assert.Multiple(() =>
        {
            Assert.That(request.CurrentToken, Is.EqualTo(CurrentToken));
            Assert.That(request.SubjectId, Is.EqualTo(UserId.ToString("D")));
            Assert.That(request.Trigger, Is.EqualTo(RotationTrigger.ReauthenticatedForSensitiveChange));
            Assert.That(request.NewPrivilegeLevel, Is.EqualTo(SessionPrivilegeLevel.Authenticated));
            Assert.That(request.CorrelationId, Is.EqualTo(CorrelationId));
        });
    }

    [Test]
    public async Task RotateInTransaction_HoldsTheCallersTransactionOnlyWhileTheUseCaseRuns()
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rotated(NewToken, AbsoluteExpiry));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);
        var transaction = new StubDbTransaction();

        await rotation.RotateInTransactionAsync(CurrentToken, UserId, CorrelationId, transaction, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(useCase.Calls.Single().HeldTransaction, Is.SameAs(transaction));
            Assert.That(useCase.Holder.Current, Is.Null);
        });
    }

    [Test]
    public async Task RotateInTransaction_WhenRefused_ReturnsNull_AndReleasesTheTransaction()
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rejected(SessionRotationCodes.AuditFailed));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);

        var rotated = await rotation.RotateInTransactionAsync(
            CurrentToken, UserId, CorrelationId, new StubDbTransaction(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(useCase.Holder.Current, Is.Null);
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task RotateInTransaction_WithoutToken_ReturnsNull_WithoutRotating(string? token)
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rotated(NewToken, AbsoluteExpiry));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);

        var rotated = await rotation.RotateInTransactionAsync(
            token!, UserId, CorrelationId, new StubDbTransaction(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task RotateInTransaction_WithEmptyUserId_ReturnsNull_WithoutRotating()
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rotated(NewToken, AbsoluteExpiry));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);

        var rotated = await rotation.RotateInTransactionAsync(
            CurrentToken, Guid.Empty, CorrelationId, new StubDbTransaction(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task RotateInTransaction_WithoutTransaction_ReturnsNull_WithoutRotating()
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rotated(NewToken, AbsoluteExpiry));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);

        var rotated = await rotation.RotateInTransactionAsync(
            CurrentToken, UserId, CorrelationId, null!, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task RotateInTransaction_WhenAnotherIsRunningInTheScope_ReturnsNull_AndKeepsTheFirstTransaction()
    {
        var useCase = new ObservingRotateSessionUseCase(SessionRotationResult.Rotated(NewToken, AbsoluteExpiry));
        var rotation = new SensitiveChangeSessionRotation(useCase, useCase.Holder);
        var first = new StubDbTransaction();

        RotatedSession? nested;
        using (useCase.Holder.Enter(first))
        {
            nested = await rotation.RotateInTransactionAsync(
                CurrentToken, UserId, CorrelationId, new StubDbTransaction(), CancellationToken.None);
            Assert.That(useCase.Holder.Current, Is.SameAs(first));
        }

        Assert.Multiple(() =>
        {
            Assert.That(nested, Is.Null);
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public void RotatedSession_ToString_DoesNotContainTheToken()
    {
        var rotated = new RotatedSession(NewToken, AbsoluteExpiry);

        Assert.That(rotated.ToString(), Does.Not.Contain(NewToken));
    }

    // SessionRotationTransaction itself.

    [Test]
    public void Enter_SetsTheTransaction_UntilTheScopeIsDisposed()
    {
        var holder = new SessionRotationTransaction();
        var transaction = new StubDbTransaction();

        var scope = holder.Enter(transaction);
        var held = holder.Current;
        scope!.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(held, Is.SameAs(transaction));
            Assert.That(holder.Current, Is.Null);
        });
    }

    [Test]
    public void MarkFailedWrite_InATransaction_IsKeptUntilTheScopeIsDisposed()
    {
        var holder = new SessionRotationTransaction();

        var scope = holder.Enter(new StubDbTransaction());
        holder.MarkFailedWrite();
        var markedInScope = holder.HasFailedWrite;
        scope!.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(markedInScope, Is.True);
            Assert.That(holder.HasFailedWrite, Is.False);
        });
    }

    [Test]
    public void MarkFailedWrite_WithoutATransaction_MarksNothing()
    {
        var holder = new SessionRotationTransaction();

        holder.MarkFailedWrite();

        Assert.That(holder.HasFailedWrite, Is.False);
    }

    [Test]
    public void Enter_WhenATransactionIsHeld_ReturnsNull_AndKeepsIt()
    {
        var holder = new SessionRotationTransaction();
        var first = new StubDbTransaction();
        using var scope = holder.Enter(first);

        var nested = holder.Enter(new StubDbTransaction());

        Assert.Multiple(() =>
        {
            Assert.That(nested, Is.Null);
            Assert.That(holder.Current, Is.SameAs(first));
        });
    }

    /// <summary>Records each request together with the transaction the holder had while the use case ran.</summary>
    private sealed class ObservingRotateSessionUseCase(SessionRotationResult result) : IRotateSessionUseCase
    {
        public SessionRotationTransaction Holder { get; } = new();

        public List<(RotateSessionRequest Request, DbTransaction? HeldTransaction)> Calls { get; } = [];

        public ValueTask<SessionRotationResult> RotateAsync(
            RotateSessionRequest? request, CancellationToken cancellationToken = default)
        {
            Calls.Add((request!, Holder.Current));
            return ValueTask.FromResult(result);
        }
    }
}
