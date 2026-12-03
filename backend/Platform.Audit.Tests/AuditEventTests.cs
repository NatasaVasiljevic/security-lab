using NUnit.Framework;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

// S-03 (AUD-01, ADM-07): invariants of a stored audit record.
[TestFixture]
public sealed class AuditEventTests
{
    private static readonly Guid EventId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Create_WhenInputIsValid_CopiesEveryField()
    {
        var draft = StatusChange();

        var record = AuditEventExamples.ValidEvent(EventId, Now, draft, UserContext);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(record.Id, Is.EqualTo(EventId));
            Assert.That(record.OccurredAt, Is.EqualTo(Now));
            Assert.That(record.ActorKind, Is.EqualTo(AuditActorKind.User));
            Assert.That(record.ActorId, Is.EqualTo(UserId));
            Assert.That(record.EventType, Is.EqualTo(AuditEventTypes.AccountStatusChanged));
            Assert.That(record.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(record.CourseId, Is.Null);
            Assert.That(record.ResourceType, Is.EqualTo(AuditResourceTypes.Account));
            Assert.That(record.ResourceId, Is.EqualTo(TargetAccountId.ToString()));
            Assert.That(record.CorrelationId, Is.EqualTo(CorrelationId));
            Assert.That(record.Details, Is.EquivalentTo(draft.Details!));
            Assert.That(record.SchemaVersion, Is.EqualTo(AuditEventCatalog.SchemaVersion));
        }
    }

    [Test]
    public void Create_WhenActorIsAnonymous_StoresNoActorId()
    {
        var draft = new AuditEventDraft(AuditEventTypes.AuthLoginThrottled, AuditOutcome.Denied);

        var record = AuditEventExamples.ValidEvent(EventId, Now, draft, AnonymousContext);

        Assert.That(record.ActorId, Is.Null);
    }

    [Test]
    public void Create_WhenDraftHasNoDetails_HasEmptyDetails()
    {
        var draft = new AuditEventDraft(AuditEventTypes.AuthLogout, AuditOutcome.Success);

        var record = AuditEventExamples.ValidEvent(EventId, Now, draft, UserContext);

        Assert.That(record.Details, Is.Empty);
    }

    [Test]
    public void Create_WhenDraftIsNull_ReturnsInvalidContext()
    {
        AssertFailure(AuditEvent.Create(EventId, Now, null, UserContext), AuditRejectionCode.InvalidContext);
    }

    [Test]
    public void Create_WhenContextIsNull_ReturnsInvalidContext()
    {
        AssertFailure(AuditEvent.Create(EventId, Now, StatusChange(), null), AuditRejectionCode.InvalidContext);
    }

    [Test]
    public void Create_WhenActorIsNull_ReturnsInvalidContext()
    {
        var context = new AuditContext(null!, CorrelationId);

        AssertFailure(AuditEvent.Create(EventId, Now, StatusChange(), context), AuditRejectionCode.InvalidContext);
    }

    [Test]
    public void Create_WhenIdIsEmpty_ReturnsEventIdConflict()
    {
        AssertFailure(
            AuditEvent.Create(Guid.Empty, Now, StatusChange(), UserContext),
            AuditRejectionCode.EventIdConflict);
    }

    [Test]
    public void Create_WhenTimeIsNotUtc_ReturnsInvalidContext()
    {
        var local = new DateTimeOffset(2026, 11, 3, 13, 0, 0, TimeSpan.FromHours(1));

        AssertFailure(
            AuditEvent.Create(EventId, local, StatusChange(), UserContext),
            AuditRejectionCode.InvalidContext);
    }

    [TestCase("")]
    [TestCase("   ")]
    public void Create_WhenEventTypeIsBlank_ReturnsUnknownEventType(string eventType)
    {
        var draft = StatusChange() with { EventType = eventType };

        AssertFailure(AuditEvent.Create(EventId, Now, draft, UserContext), AuditRejectionCode.UnknownEventType);
    }

    [Test]
    public void Create_WhenOutcomeIsUndefined_ReturnsOutcomeNotAllowed()
    {
        var draft = StatusChange((AuditOutcome)99);

        AssertFailure(AuditEvent.Create(EventId, Now, draft, UserContext), AuditRejectionCode.OutcomeNotAllowed);
    }

    [Test]
    public void Create_WhenCourseIsEmptyGuid_ReturnsCourseRequired()
    {
        var draft = StatusChange() with { CourseId = Guid.Empty };

        AssertFailure(AuditEvent.Create(EventId, Now, draft, UserContext), AuditRejectionCode.CourseRequired);
    }

    [TestCase(AuditActorKind.User, null)]
    [TestCase(AuditActorKind.Service, null)]
    [TestCase(AuditActorKind.User, "00000000-0000-0000-0000-000000000000")]
    [TestCase(AuditActorKind.Anonymous, "11111111-1111-1111-1111-111111111111")]
    [TestCase((AuditActorKind)99, "11111111-1111-1111-1111-111111111111")]
    public void Create_WhenActorKindAndIdDoNotMatch_ReturnsInvalidContext(AuditActorKind kind, string? id)
    {
        var actor = new AuditActor(kind, id is null ? null : Guid.Parse(id));
        var context = new AuditContext(actor, CorrelationId);

        AssertFailure(AuditEvent.Create(EventId, Now, StatusChange(), context), AuditRejectionCode.InvalidContext);
    }

    [TestCase("")]
    [TestCase(" ")]
    public void Create_WhenCorrelationIdIsBlank_ReturnsInvalidContext(string correlationId)
    {
        var context = new AuditContext(AuditActor.ForUser(UserId), correlationId);

        AssertFailure(AuditEvent.Create(EventId, Now, StatusChange(), context), AuditRejectionCode.InvalidContext);
    }

    [Test]
    public void Create_WhenSchemaVersionIsZero_ReturnsInvalidContext()
    {
        AssertFailure(
            AuditEvent.Create(EventId, Now, StatusChange(), UserContext, schemaVersion: 0),
            AuditRejectionCode.InvalidContext);
    }

    [Test]
    public void Create_WhenInputIsRefused_DoesNotEchoRejectedValue()
    {
        var context = new AuditContext(AuditActor.ForUser(UserId), " ");
        var draft = StatusChange() with { EventType = "  secret-looking-type " };

        var result = AuditEvent.Create(EventId, Now, draft, context);

        AssertFailure(result, AuditRejectionCode.InvalidContext);
        Assert.That(result.ToString(), Does.Not.Contain("secret-looking-type"));
    }

    [Test]
    public void Details_WhenSourceDictionaryChangesLater_StayUnchanged()
    {
        var source = new Dictionary<string, string> { ["oldStatus"] = "active", ["newStatus"] = "blocked" };
        var record = AuditEventExamples.ValidEvent(EventId, Now, StatusChange(details: source), UserContext);

        source["newStatus"] = "archived";
        source["extra"] = "added";

        Assert.That(record.Details, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["oldStatus"] = "active",
            ["newStatus"] = "blocked"
        }));
    }

    [Test]
    public void Details_CannotBeModifiedThroughTheRecord()
    {
        var record = AuditEventExamples.ValidEvent(EventId, Now, StatusChange(), UserContext);

        Assert.Throws<NotSupportedException>(
            () => ((IDictionary<string, string>)record.Details)["newStatus"] = "archived");
    }

    [Test]
    public void HasSameContentAs_WhenOnlyTimeDiffers_ReturnsTrue()
    {
        var first = AuditEventExamples.ValidEvent(EventId, Now, StatusChange(), UserContext);
        var retry = AuditEventExamples.ValidEvent(EventId, Now.AddSeconds(5), StatusChange(), UserContext);

        Assert.That(first.HasSameContentAs(retry), Is.True);
    }

    [Test]
    public void HasSameContentAs_WhenOutcomeDiffers_ReturnsFalse()
    {
        var first = AuditEventExamples.ValidEvent(EventId, Now, StatusChange(), UserContext);
        var other = AuditEventExamples.ValidEvent(
            EventId,
            Now,
            StatusChange(AuditOutcome.Failure, Details(("reasonCode", "not_found"))),
            UserContext);

        Assert.That(first.HasSameContentAs(other), Is.False);
    }

    [Test]
    public void HasSameContentAs_WhenOneDetailValueDiffers_ReturnsFalse()
    {
        var first = AuditEventExamples.ValidEvent(EventId, Now, StatusChange(), UserContext);
        var other = AuditEventExamples.ValidEvent(
            EventId,
            Now,
            StatusChange(details: Details(("oldStatus", "active"), ("newStatus", "archived"))),
            UserContext);

        Assert.That(first.HasSameContentAs(other), Is.False);
    }

    [Test]
    public void HasSameContentAs_WhenActorDiffers_ReturnsFalse()
    {
        var first = AuditEventExamples.ValidEvent(EventId, Now, StatusChange(), UserContext);
        var other = AuditEventExamples.ValidEvent(
            EventId,
            Now,
            StatusChange(),
            new AuditContext(AuditActor.ForUser(TargetAccountId), CorrelationId));

        Assert.That(first.HasSameContentAs(other), Is.False);
    }

    [Test]
    public void HasSameContentAs_WhenOtherIsNull_ReturnsFalse()
    {
        var record = AuditEventExamples.ValidEvent(EventId, Now, StatusChange(), UserContext);

        Assert.That(record.HasSameContentAs(null), Is.False);
    }

    private static void AssertFailure(AuditEventResult result, AuditRejectionCode expectedCode) =>
        Assert.That(result, Is.EqualTo(new AuditEventResult.Failure(expectedCode)));
}
