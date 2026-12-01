using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;
using Platform.Audit.Infrastructure.Persistence;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

[TestFixture]
public sealed class AuditPersistenceMappingTests
{
    [TestCase("DetailsJson", "null")]
    [TestCase("DetailsJson", "[]")]
    [TestCase("DetailsJson", "{broken")]
    [TestCase("DetailsJson", "{\"synthetic-secret\":123}")]
    [TestCase("DetailsJson", "{\"newStatus\":123}")]
    [TestCase("DetailsJson", "{\"newStatus\":null}")]
    [TestCase("ResourceType", null)]
    [TestCase("ResourceId", null)]
    [TestCase("EventType", null)]
    [TestCase("CorrelationId", " ")]
    [TestCase("SchemaVersion", 0)]
    public void ToDomain_DamagedRow_ReturnsFailureWithoutData(string property, object? value)
    {
        var row = AuditEventRow.FromDomain(AuditEventExamples.ValidEvent(Guid.NewGuid(),
            DateTimeOffset.UtcNow, StatusChange(), UserContext));
        typeof(AuditEventRow).GetProperty(property)!.SetValue(row, value);

        var result = row.ToDomain();

        Assert.That(result, Is.InstanceOf<AuditEventResult.Failure>());
        Assert.That(result.ToString(), Does.Not.Contain("synthetic-secret"));
    }

    [TestCase("DetailsJson", "{\"legacyField\":\"legacy-value\"}")]
    [TestCase("EventType", "legacy.event")]
    [TestCase("SchemaVersion", 2)]
    public void ToDomain_StructurallyValidRowOutsideCurrentCatalog_PreservesStoredValue(string property, object value)
    {
        var row = AuditEventRow.FromDomain(AuditEventExamples.ValidEvent(Guid.NewGuid(),
            DateTimeOffset.UtcNow, StatusChange(), UserContext));
        typeof(AuditEventRow).GetProperty(property)!.SetValue(row, value);

        var restored = row.ToDomain().StoredEvent();
        var mapped = AuditEventRow.FromDomain(restored);

        Assert.That(typeof(AuditEventRow).GetProperty(property)!.GetValue(mapped), Is.EqualTo(value));
    }

    [Test]
    public void MappingRoundTrip_PreservesEventContentTimeAndSchemaVersion()
    {
        var original = AuditEventExamples.ValidEvent(Guid.NewGuid(),
            new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero),
            StatusChange(), UserContext);

        var restored = AuditEventRow.FromDomain(original).ToDomain().StoredEvent();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(restored.HasSameContentAs(original), Is.True);
            Assert.That(restored.OccurredAt, Is.EqualTo(original.OccurredAt));
            Assert.That(restored.OccurredAt.Offset, Is.EqualTo(TimeSpan.Zero));
        }
    }

    [Test]
    public void MappingRoundTrip_PreservesAnonymousActorAndAbsentOptionalFields()
    {
        var original = AuditEventExamples.ValidEvent(Guid.NewGuid(), DateTimeOffset.UtcNow,
            new AuditEventDraft(AuditEventTypes.AuthLoginThrottled, AuditOutcome.Denied),
            AnonymousContext);

        var restored = AuditEventRow.FromDomain(original).ToDomain().StoredEvent();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(restored.HasSameContentAs(original), Is.True);
            Assert.That(restored.ActorId, Is.Null);
            Assert.That(restored.ResourceId, Is.Null);
            Assert.That(restored.Details, Is.Empty);
        }
    }

    [Test]
    public void PostgresModel_GeneratesJsonbSchemaAndNonUniqueCorrelationIndex()
    {
        // Model/DDL generation only: no database connection and no claim of persistence.
        var options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only")
            .Options;
        using var context = new AuditDbContext(options);
        var sql = context.Database.GenerateCreateScript();
        var entity = context.Model.FindEntityType(typeof(AuditEventRow))!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sql, Does.Contain("CREATE TABLE audit.audit_events"));
            Assert.That(entity.FindProperty(nameof(AuditEventRow.DetailsJson))!.GetColumnType(), Is.EqualTo("jsonb"));
            Assert.That(entity.GetIndexes().Single(index =>
                index.Properties.Count == 1 && index.Properties[0].Name == nameof(AuditEventRow.CorrelationId)).IsUnique, Is.False);
            Assert.That(entity.GetForeignKeys(), Is.Empty);
        }
    }
}
