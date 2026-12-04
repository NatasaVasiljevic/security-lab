using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Models.Sessions;
using SessionIdentity = Platform.Identity.Interfaces.Sessions.IIdentityContext;

namespace Laboratories.Tests;

public sealed class SessionIdentityAndAccessTests
{
    private static readonly Guid UserId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly SessionAccessDecision decision = new();

    // ---------- SessionLabIdentityContext ----------

    [Test]
    public void Identity_WithoutSession_IsNotAuthenticated()
    {
        var identity = new SessionLabIdentityContext(new FakeSession(null));

        Assert.Multiple(() =>
        {
            Assert.That(identity.IsAuthenticated, Is.False);
            Assert.That(identity.UserId, Is.Null);
            Assert.That(identity.Role, Is.Null);
        });
    }

    [Test]
    public void Identity_WithActiveSession_UsesUserIdFromSession()
    {
        var identity = new SessionLabIdentityContext(
            new FakeSession(new CallerIdentity(true, UserId, AuthLevel.Active, Guid.NewGuid())));

        Assert.Multiple(() =>
        {
            Assert.That(identity.IsAuthenticated, Is.True);
            Assert.That(identity.UserId, Is.EqualTo(UserId.ToString("D")));
            Assert.That(identity.Role, Is.Null, "globalna uloga ne postoji");
        });
    }

    [Test]
    public void Identity_WithMfaPendingSession_IsNotAuthenticated()
    {
        var identity = new SessionLabIdentityContext(
            new FakeSession(new CallerIdentity(false, UserId, AuthLevel.MfaPending, Guid.NewGuid())));

        Assert.That(identity.IsAuthenticated, Is.False);
    }

    [Test]
    public void Identity_WithEmptyUserId_IsNotAuthenticated()
    {
        var identity = new SessionLabIdentityContext(
            new FakeSession(new CallerIdentity(true, Guid.Empty, AuthLevel.Active, Guid.NewGuid())));

        Assert.That(identity.IsAuthenticated, Is.False);
    }

    // ---------- SessionAccessDecision ----------

    [Test]
    public void Decide_WhenUserIsUnknown_Denies()
    {
        AccessResult result = decision.Decide(new SessionLabIdentityContext(new FakeSession(null)), LabActions.List);

        Assert.Multiple(() =>
        {
            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Reason, Is.EqualTo(DenyReason.Unauthenticated));
        });
    }

    [Test]
    public void Decide_WhenActionIsUnknown_Denies()
    {
        AccessResult result = decision.Decide(ActiveUser(), "laboratory.delete-everything");

        Assert.Multiple(() =>
        {
            Assert.That(result.Allowed, Is.False);
            Assert.That(result.Reason, Is.EqualTo(DenyReason.UnknownAction));
        });
    }

    [TestCase(LabActions.List)]
    [TestCase(LabActions.Create)]
    [TestCase(LabActions.Read)]
    [TestCase(LabActions.Rename)]
    [TestCase(LabActions.Search)]
    public void Decide_WhenUserIsSignedInAndActionIsKnown_Allows(string action)
    {
        AccessResult result = decision.Decide(ActiveUser(), action);

        Assert.That(result.Allowed, Is.True);
    }

    private static SessionLabIdentityContext ActiveUser() =>
        new(new FakeSession(new CallerIdentity(true, UserId, AuthLevel.Active, Guid.NewGuid())));

    private sealed class FakeSession(CallerIdentity? current) : SessionIdentity
    {
        public CallerIdentity? Current { get; } = current;
    }
}