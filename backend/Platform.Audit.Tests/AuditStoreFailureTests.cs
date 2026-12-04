using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Infrastructure.Persistence;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

[TestFixture]
public sealed class AuditStoreFailureTests
{
    private static AuditDbContext Unreachable() => new(new DbContextOptionsBuilder<AuditDbContext>()
        .UseNpgsql("Host=127.0.0.1;Port=1;Database=unreachable;Username=test;Password=synthetic;Timeout=1;Pooling=false").Options);

    [TestCase("Host=127.0.0.1;Foo=bar")]
    [TestCase("Database=unreachable;Username=test")]
    public async Task Store_InvalidConnectionString_ReturnsUnavailable(string connectionString)
    {
        await using var context = new AuditDbContext(new DbContextOptionsBuilder<AuditDbContext>()
            .UseNpgsql(connectionString).Options);
        var store = new PostgresAuditEventStore(context);
        var record = AuditEventExamples.ValidEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, StatusChange(), UserContext);

        Assert.That(await store.FindAsync(record.Id), Is.InstanceOf<AuditEventReadResult.Unavailable>());
        Assert.That(await store.AppendAsync(record), Is.EqualTo(AuditAppendStatus.Unavailable));
    }
    [Test]
    public async Task Store_UnreachableDatabase_ReturnsUnavailable()
    {
        await using var context = Unreachable();
        var store = new PostgresAuditEventStore(context);
        var record = AuditEventExamples.ValidEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, StatusChange(), UserContext);

        Assert.That(await store.FindAsync(record.Id), Is.InstanceOf<AuditEventReadResult.Unavailable>());
        Assert.That(await store.AppendAsync(record), Is.EqualTo(AuditAppendStatus.Unavailable));
    }

    [Test]
    public void Store_CancelledCaller_PropagatesCancellation()
    {
        using var context = Unreachable();
        var store = new PostgresAuditEventStore(context);
        var record = AuditEventExamples.ValidEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, StatusChange(), UserContext);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await store.FindAsync(record.Id, cancellation.Token));
        Assert.CatchAsync<OperationCanceledException>(async () => await store.AppendAsync(record, cancellation.Token));
    }

    [Test]
    public async Task Append_NullRecord_ReturnsInvalidBeforeDatabaseAccess()
    {
        await using var context = Unreachable();
        Assert.That(await new PostgresAuditEventStore(context).AppendAsync(null!), Is.EqualTo(AuditAppendStatus.Invalid));
    }
}
