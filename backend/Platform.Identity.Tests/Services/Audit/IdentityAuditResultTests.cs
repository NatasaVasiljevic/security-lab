using Microsoft.Extensions.Logging;
using Moq;
using Platform.Identity.Services.Audit;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;

namespace Platform.Identity.Tests.Services.Audit;

[TestFixture]
[Category("IDN-05")]
public sealed class IdentityAuditResultTests
{
    [TestCase((AccountStatus)(-1), AccountStatus.Active)]
    [TestCase(AccountStatus.Active, (AccountStatus)(-1))]
    [TestCase((AccountStatus)int.MaxValue, AccountStatus.Blocked)]
    [TestCase((AccountStatus)(-1), (AccountStatus)(-1))]
    public async Task AccountStatusChanged_UnsupportedStatus_ReturnsRejectedAndDoesNotWrite(
        AccountStatus oldStatus, AccountStatus newStatus)
    {
        // Arrange
        var writer = new Mock<ITrustedAuditWriter>(MockBehavior.Strict);
        var transactional = new Mock<ITransactionalAuditWriter>(MockBehavior.Strict);
        var logger = new Mock<ILogger<IdentityAuditProducer>>();
        var producer = new IdentityAuditProducer(writer.Object, transactional.Object,
            logger.Object);

        // Act
        var result = await producer.AccountStatusChangedAsync(Guid.NewGuid(), Guid.NewGuid(),
            oldStatus, newStatus, "server-result-323");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AuditWriteStatus.Rejected));
            Assert.That(result.RejectionCode, Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
            Assert.That(result.EventId, Is.Null);
        });
        writer.VerifyNoOtherCalls();
        transactional.VerifyNoOtherCalls();
        logger.Verify(x => x.Log(LogLevel.Error, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state != null && state.ToString()!.Contains(AuditEventTypes.AccountStatusChanged)
                && state.ToString()!.Contains(nameof(AuditRejectionCode.InvalidDetailValue))
                && state.ToString()!.Contains("server-result-323")),
            It.Is<Exception?>(e => e == null), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once());
    }
}
