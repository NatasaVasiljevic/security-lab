using Moq;
using Platform.Api.Services.Audit;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Tests.Services.Audit;

[TestFixture]
[Category("AUD-01")]
public sealed class ServerAuditContextProviderTests
{
    [Test]
    public void GetCurrentContext_WithAuthenticatedSession_ShouldUseValidatedActor_AndServerCorrelation()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var provider = CreateProvider(
            new CallerIdentity(true, userId, AuthLevel.Active, Guid.NewGuid()),
            "server-correlation");

        // Act
        var context = provider.GetCurrentContext();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(context, Is.Not.Null);
            Assert.That(context!.Actor, Is.EqualTo(AuditActor.ForUser(userId)));
            Assert.That(context.CorrelationId, Is.EqualTo("server-correlation"));
        });
    }

    [Test]
    public void GetCurrentContext_WithoutValidatedSession_ShouldUseAnonymousActor()
    {
        // Arrange
        var provider = CreateProvider(null, "server-correlation");

        // Act
        var context = provider.GetCurrentContext();

        // Assert
        Assert.That(context?.Actor, Is.EqualTo(AuditActor.Anonymous));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void GetCurrentContext_WithoutServerCorrelation_ShouldReturnNull(string? correlationId)
    {
        // Arrange
        var provider = CreateProvider(null, correlationId);

        // Act
        var context = provider.GetCurrentContext();

        // Assert
        Assert.That(context, Is.Null);
    }

    private static ServerAuditContextProvider CreateProvider(CallerIdentity? current, string? correlationId)
    {
        var identity = new Mock<IIdentityContext>(MockBehavior.Strict);
        identity.SetupGet(context => context.Current).Returns(current);
        var correlation = new Mock<ICorrelationContext>(MockBehavior.Strict);
        correlation.SetupGet(context => context.CorrelationId).Returns(correlationId);

        return new ServerAuditContextProvider(identity.Object, correlation.Object);
    }
}
