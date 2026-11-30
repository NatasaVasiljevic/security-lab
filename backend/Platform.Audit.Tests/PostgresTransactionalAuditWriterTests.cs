using NUnit.Framework;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;

namespace Platform.Audit.Tests;

[TestFixture]
public sealed class PostgresTransactionalAuditWriterTests
{
    [Test]
    public async Task WriteAsync_NullTransaction_ReturnsUnavailableWithoutEventId()
    {
        // Arrange: a missing caller-owned transaction must not become a standalone write.
        var writer = new PostgresTransactionalAuditWriter(TimeProvider.System);
        var draft = new AuditEventDraft(AuditEventTypes.AuthLoginThrottled, AuditOutcome.Denied);
        var context = new AuditContext(AuditActor.Anonymous, "server-null-transaction");

        // Act
        var result = await writer.WriteAsync(draft, context, null!);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AuditWriteStatus.Unavailable));
            Assert.That(result.EventId, Is.Null);
        });
    }
}
