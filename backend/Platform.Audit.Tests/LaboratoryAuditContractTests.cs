using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

[TestFixture]
public sealed class LaboratoryAuditContractTests
{
    [TestCase(AuditEventTypes.LaboratoryCreated)]
    [TestCase(AuditEventTypes.LaboratoryRenamed)]
    public async Task Success_IsStoredWithTrustedActorTimeAndCorrelation(string eventType)
    {
        var store = new Store();
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var writer = new AuditWriter(new AuditDraftValidator(), new ContextProvider(), store, new Clock(now));
        var result = await writer.WriteAsync(new AuditEventDraft(eventType, AuditOutcome.Success, CourseId,
            Details: Details(("laboratoryId", TargetAccountId.ToString()))));
        Assert.That(result.IsRecorded, Is.True);
        AuditEvent record = store.Events.Single();
        Assert.That(record.ActorId, Is.EqualTo(UserId));
        Assert.That(record.OccurredAt, Is.EqualTo(now));
        Assert.That(record.CorrelationId, Is.EqualTo(CorrelationId));
        Assert.That(record.EventType, Is.EqualTo(eventType));
        Assert.That(record.Details.Keys, Is.EquivalentTo(new[] { "laboratoryId" }));
    }

    [TestCase(AuditEventTypes.LaboratoryCreated)]
    [TestCase(AuditEventTypes.LaboratoryRenamed)]
    public void Schema_SeparatesSuccessDenialAndFailure(string eventType)
    {
        var validator = new AuditDraftValidator();
        Assert.That(validator.Validate(new(eventType, AuditOutcome.Denied,
            Details: Details(("reasonCode", "unauthenticated"))), AnonymousContext), Is.EqualTo(AuditRejectionCode.None));
        Assert.That(validator.Validate(new(eventType, AuditOutcome.Failure, CourseId,
            Details: Details(("reasonCode", "invalid_title"))), UserContext), Is.EqualTo(AuditRejectionCode.None));
        Assert.That(validator.Validate(new(eventType, AuditOutcome.Success, CourseId), UserContext),
            Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
        Assert.That(validator.Validate(new(eventType, AuditOutcome.Success, CourseId,
            Details: Details(("laboratoryId", TargetAccountId.ToString()))), AnonymousContext),
            Is.EqualTo(AuditRejectionCode.InvalidContext));
    }

    [TestCase(AuditEventTypes.LaboratoryCreated, "title")]
    [TestCase(AuditEventTypes.LaboratoryRenamed, "title")]
    [TestCase(AuditEventTypes.LaboratoryCreated, "description")]
    [TestCase(AuditEventTypes.LaboratoryRenamed, "description")]
    [TestCase(AuditEventTypes.LaboratoryCreated, "actorId")]
    [TestCase(AuditEventTypes.LaboratoryRenamed, "actorId")]
    public void ContentAndForgedActor_AreRejected(string eventType, string key)
    {
        var draft = new AuditEventDraft(eventType, AuditOutcome.Success, CourseId,
            Details: Details(("laboratoryId", TargetAccountId.ToString()), (key, "sensitive")));
        Assert.That(new AuditDraftValidator().Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.UnknownDetailKey));
    }

    // LAB-07: uspesno dodat prevod. Odbijanje je access.denied, pa ovaj tip ima samo Success.
    [Test]
    public async Task TranslationAdded_IsStoredWithIdentifiersAndLanguageOnly()
    {
        var store = new Store();
        var writer = new AuditWriter(new AuditDraftValidator(), new ContextProvider(), store,
            new Clock(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero)));

        var result = await writer.WriteAsync(TranslationAdded());

        Assert.That(result.IsRecorded, Is.True);
        AuditEvent record = store.Events.Single();
        Assert.That(record.ActorId, Is.EqualTo(UserId));
        Assert.That(record.EventType, Is.EqualTo(AuditEventTypes.LaboratoryTranslationAdded));
        Assert.That(record.Details.Keys, Is.EquivalentTo(new[] { "laboratoryId", "language" }));
    }

    [Test]
    public void TranslationAdded_RejectsDenialsAnonymousActorsAndOtherLanguages()
    {
        var validator = new AuditDraftValidator();
        var valid = TranslationAdded();
        Assert.Multiple(() =>
        {
            Assert.That(validator.Validate(valid, UserContext), Is.EqualTo(AuditRejectionCode.None));
            Assert.That(validator.Validate(valid, AnonymousContext), Is.Not.EqualTo(AuditRejectionCode.None));
            Assert.That(validator.Validate(valid with { Outcome = AuditOutcome.Denied }, UserContext),
                Is.Not.EqualTo(AuditRejectionCode.None));
            Assert.That(validator.Validate(valid with { CourseId = null }, UserContext),
                Is.Not.EqualTo(AuditRejectionCode.None));
            Assert.That(validator.Validate(valid with { Resource = null }, UserContext),
                Is.Not.EqualTo(AuditRejectionCode.None));
            Assert.That(validator.Validate(valid with
            {
                Details = Details(("laboratoryId", TargetAccountId.ToString("D")), ("language", "sr"))
            }, UserContext), Is.Not.EqualTo(AuditRejectionCode.None));
        });
    }

    [TestCase("title")]
    [TestCase("description")]
    [TestCase("instructions")]
    [TestCase("actorId")]
    public void TranslationAdded_RejectsTextAndForgedActor(string key)
    {
        var draft = TranslationAdded() with
        {
            Details = Details(("laboratoryId", TargetAccountId.ToString("D")), ("language", "en"), (key, "sensitive"))
        };
        Assert.That(new AuditDraftValidator().Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.UnknownDetailKey));
    }

    private sealed class ContextProvider : IAuditContextProvider
    {
        public AuditContext GetCurrentContext() => UserContext;
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    private sealed class Store : IAuditEventStore
    {
        public List<AuditEvent> Events { get; } = [];
        public Task<AuditAppendStatus> AppendAsync(AuditEvent record, CancellationToken cancellationToken = default)
        {
            Events.Add(record);
            return Task.FromResult(AuditAppendStatus.Appended);
        }
        public Task<AuditEventReadResult> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<AuditEventReadResult>(new AuditEventReadResult.NotFound());
    }
}
