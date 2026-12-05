using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.Persistence;
using Platform.Identity.Models.Audit;
using Platform.Identity.Services.Audit;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Audit;

[TestFixture]
[Category("IDN-05")]
[Category("AUD-01")]
[NonParallelizable]
public sealed class AccountLockoutAuditIntegrationTests : IntegrationTestBase
{
    private WebApplicationFactory<Program> auditHost = null!;

    [OneTimeSetUp]
    public async Task PrepareRuntime()
    {
        var runtime = await AuditTestData.CreateRestrictedRuntimeAsync();
        auditHost = HostWithRestrictedAudit(runtime);
    }

    [OneTimeTearDown]
    public void DisposeRuntime() => auditHost?.Dispose();

    [Test]
    public async Task Deliver_PreparedTransition_RecordsServiceContextAndSeparateServerTime()
    {
        // Arrange: prepared synthetic facts only; this test does not create an Identity lockout/outbox.
        var message = Message();
        var before = DateTimeOffset.UtcNow;

        // Act
        var result = await DeliverAsync(message);

        // Assert
        var after = DateTimeOffset.UtcNow;
        var row = (await AuditTestData.GetByCorrelationAsync(auditHost, message.Context.CorrelationId)).Single();
        using var details = JsonDocument.Parse(row.DetailsJson);
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(AuditWriteResult.Recorded(message.Draft.EventId!.Value)));
            Assert.That(row.EventType, Is.EqualTo(AuditEventTypes.AccountLocked));
            Assert.That(row.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(row.ActorKind, Is.EqualTo(AuditActorKind.Service));
            Assert.That(row.ActorId, Is.EqualTo(IdentityAuditPrincipal.ServiceActorId));
            Assert.That(row.ResourceId, Is.EqualTo(message.Draft.Resource!.Id));
            Assert.That(row.CourseId, Is.Null);
            Assert.That(row.OccurredAt, Is.InRange(before, after));
            Assert.That(row.OccurredAt.Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(details.RootElement.EnumerateObject().Select(p => p.Name),
                Is.EquivalentTo(new[] { "lockoutKind", "lockoutStartedAt", "lockoutEnd" }));
            Assert.That(details.RootElement.GetProperty("lockoutStartedAt").GetString(),
                Is.EqualTo(message.Draft.Details!["lockoutStartedAt"]));
            Assert.That(DateTimeOffset.Parse(message.Draft.Details!["lockoutEnd"]), Is.LessThan(row.OccurredAt));
        });
    }

    [Test]
    public async Task Deliver_SameMessageAgain_ReturnsRecordedWithoutChangingOriginalRow()
    {
        // Arrange
        var message = Message();
        Assert.That((await DeliverAsync(message)).IsRecorded, Is.True);
        var original = (await AuditTestData.GetByCorrelationAsync(auditHost, message.Context.CorrelationId)).Single();

        // Act
        var retry = await DeliverAsync(message);

        // Assert
        var rows = await AuditTestData.GetByCorrelationAsync(auditHost, message.Context.CorrelationId);
        Assert.That(retry, Is.EqualTo(AuditWriteResult.Recorded(original.Id)));
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].OccurredAt, Is.EqualTo(original.OccurredAt));
        Assert.That(rows[0].DetailsJson, Is.EqualTo(original.DetailsJson));
    }

    [TestCase("actor")]
    [TestCase("correlation")]
    [TestCase("account")]
    [TestCase("lockoutStartedAt")]
    [TestCase("lockoutEnd")]
    public async Task Deliver_ReusedIdWithChangedContent_RejectsWithoutOverwriting(string field)
    {
        // Arrange
        var original = Message();
        Assert.That((await DeliverAsync(original)).IsRecorded, Is.True);
        var before = (await AuditTestData.GetByCorrelationAsync(auditHost, original.Context.CorrelationId)).Single();
        var changed = field switch
        {
            "actor" => original with { Context = original.Context with { Actor = AuditActor.ForService(Guid.NewGuid()) } },
            "correlation" => original with { Context = original.Context with { CorrelationId = Guid.NewGuid().ToString("N") } },
            "account" => original with { Draft = original.Draft with
                { Resource = new AuditResourceRef(AuditResourceTypes.Account, Guid.NewGuid().ToString("D")) } },
            _ => original with { Draft = original.Draft with { Details = ChangedTime(original, field) } }
        };

        // Act
        var result = await DeliverAsync(changed);

        // Assert
        var rows = await AuditTestData.GetByCorrelationAsync(auditHost, original.Context.CorrelationId);
        Assert.That(result, Is.EqualTo(AuditWriteResult.Rejected(AuditRejectionCode.EventIdConflict)));
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].DetailsJson, Is.EqualTo(before.DetailsJson));
        Assert.That(rows[0].ActorId, Is.EqualTo(before.ActorId));
        Assert.That(rows[0].ResourceId, Is.EqualTo(before.ResourceId));
        Assert.That(rows[0].OccurredAt, Is.EqualTo(before.OccurredAt));
    }

    [Test]
    public async Task Deliver_ConcurrentCopies_RecordsOneEvent()
    {
        // Arrange
        var message = Message();

        // Act
        var results = await Task.WhenAll(DeliverAsync(message), DeliverAsync(message));

        // Assert
        Assert.That(results.All(result => result.IsRecorded && result.EventId == message.Draft.EventId), Is.True);
        Assert.That(await AuditTestData.GetByCorrelationAsync(auditHost, message.Context.CorrelationId), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Deliver_InsertUnavailable_AllowsRetryWithTheSamePreparedMessage()
    {
        // Arrange
        var message = Message();
        AuditWriteResult first;

        // Act
        await AuditTestData.SetInsertAllowedAsync(false);
        try
        {
            first = await DeliverAsync(message);
        }
        finally
        {
            await AuditTestData.SetInsertAllowedAsync(true);
        }
        var retry = await DeliverAsync(message);

        // Assert: replayability, not proof of an Identity outbox or automatic retry scheduling.
        Assert.That(first, Is.EqualTo(AuditWriteResult.Unavailable()));
        Assert.That(retry, Is.EqualTo(AuditWriteResult.Recorded(message.Draft.EventId!.Value)));
        Assert.That(await AuditTestData.GetByCorrelationAsync(auditHost, message.Context.CorrelationId), Has.Count.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Deliver_InvalidContextOrMissingEventId_RejectsWithoutInsert(bool missingEventId)
    {
        // Arrange
        var message = Message();
        var invalid = missingEventId
            ? message with { Draft = message.Draft with { EventId = null } }
            : message with { Context = message.Context with { Actor = AuditActor.Anonymous } };

        // Act
        var result = await DeliverAsync(invalid);

        // Assert
        Assert.That(result, Is.EqualTo(AuditWriteResult.Rejected(missingEventId
            ? AuditRejectionCode.EventIdConflict : AuditRejectionCode.InvalidContext)));
        Assert.That(await AuditTestData.GetByCorrelationAsync(auditHost, message.Context.CorrelationId), Is.Empty);
    }

    private async Task<AuditWriteResult> DeliverAsync(AccountLockoutAuditMessage message)
    {
        await using var scope = auditHost.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        Assert.That(services.GetRequiredService<IHttpContextAccessor>().HttpContext, Is.Null);
        var connection = services.GetRequiredService<AuditDbContext>().Database.GetConnectionString();
        Assert.That(new NpgsqlConnectionStringBuilder(connection).Username, Is.EqualTo("identity_audit_test_runtime"));
        return await services.GetRequiredService<ITrustedAuditWriter>().WriteAsync(message.Draft, message.Context);
    }

    private static AccountLockoutAuditMessage Message()
    {
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        var result = AccountLockoutAuditMapper.Create(Guid.NewGuid(), Guid.NewGuid(),
            "lockout-" + Guid.NewGuid().ToString("N"), start, start.AddMinutes(15));
        Assert.That(result, Is.TypeOf<AuditMappingResult<AccountLockoutAuditMessage>.Success>());
        return ((AuditMappingResult<AccountLockoutAuditMessage>.Success)result).Value;
    }

    private static Dictionary<string, string> ChangedTime(AccountLockoutAuditMessage message, string field)
    {
        var details = new Dictionary<string, string>(message.Draft.Details!, StringComparer.Ordinal);
        details[field] = "2026-01-01T00:00:00Z";
        return details;
    }

    private static WebApplicationFactory<Program> HostWithRestrictedAudit(string runtime) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AuditDbContext>();
            services.RemoveAll<DbContextOptions<AuditDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AuditDbContext>>();
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddAuditPersistence(runtime);
        }));
}
