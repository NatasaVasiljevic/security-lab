using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Services.Sessions;

[TestFixture]
[Category("IDN-02")]
[Category("IDN-07")]
public sealed class SessionManagerEmptyIdTests
{
    private PlatformIdentityDbContext _db = null!;
    private SessionManager _manager = null!;

    [SetUp]
    public void SetUp()
    {
        // No provider: any query would fail, proving the empty-id guards return before accessing the store.
        _db = new PlatformIdentityDbContext(
            new DbContextOptionsBuilder<PlatformIdentityDbContext>().Options);
        var policy = new Mock<IMfaPolicy>();
        policy.Setup(value => value.IsRequiredFor(It.IsAny<AccountRole>())).Returns(false);
        var audit = new IdentityAuditProducer(
            Mock.Of<ITrustedAuditWriter>(),
            Mock.Of<ITransactionalAuditWriter>(),
            NullLogger<IdentityAuditProducer>.Instance);
        _manager = new SessionManager(
            _db,
            SessionOptionsTestDefaults.Create(),
            policy.Object,
            audit,
            Mock.Of<ICorrelationContext>());
    }

    [TearDown]
    public async Task TearDown() => await _db.DisposeAsync();

    [Test]
    [Category("IDN-03")]
    public async Task RevokeAllForUser_EmptyUserId_ReturnsZero()
    {
        // Arrange
        var userId = Guid.Empty;

        // Act
        var revokedCount = await _manager.RevokeAllForUser(userId, "test");

        // Assert
        Assert.That(revokedCount, Is.Zero);
    }

    [Test]
    public async Task RevokeSession_EmptyOwnerUserId_ReturnsFalse()
    {
        // Arrange
        var sessionHandle = Guid.NewGuid();

        // Act
        var revoked = await _manager.RevokeSession(Guid.Empty, sessionHandle);

        // Assert
        Assert.That(revoked, Is.False);
    }

    [Test]
    public async Task RevokeSession_EmptySessionHandle_ReturnsFalse()
    {
        // Arrange
        var ownerUserId = Guid.NewGuid();

        // Act
        var revoked = await _manager.RevokeSession(ownerUserId, Guid.Empty);

        // Assert
        Assert.That(revoked, Is.False);
    }

    [Test]
    public async Task ListForUser_EmptyUserId_ReturnsEmptyList()
    {
        // Arrange
        var userId = Guid.Empty;

        // Act
        var sessions = await _manager.ListForUser(userId);

        // Assert
        Assert.That(sessions, Is.Empty);
    }
}
