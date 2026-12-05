using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

[TestFixture]
public sealed class AccountLockedAuditContractTests
{
    private readonly AuditDraftValidator validator = new();

    [Test]
    public void Catalog_AccountLocked_DeclaresOnlyTheAgreedShape()
    {
        // Arrange
        var schema = AuditEventCatalog.Schemas[AuditEventTypes.AccountLocked];

        // Act & Assert
        Assert.Multiple(() =>
        {
            Assert.That(schema.ActorsByOutcome.Keys, Is.EquivalentTo(new[] { AuditOutcome.Success }));
            Assert.That(schema.ActorsByOutcome[AuditOutcome.Success], Is.EquivalentTo(new[] { AuditActorKind.Service }));
            Assert.That(schema.Course, Is.EqualTo(AuditPresence.Forbidden));
            Assert.That(schema.Resource, Is.EqualTo(AuditPresence.Required));
            Assert.That(schema.ResourceType, Is.EqualTo(AuditResourceTypes.Account));
            Assert.That(schema.ResourceIdFormat, Is.EqualTo(AuditDetailFormat.Uuid));
            Assert.That(schema.RequiresEventId, Is.True);
            Assert.That(schema.Details.Keys, Is.EquivalentTo(new[] { "lockoutKind", "lockoutStartedAt", "lockoutEnd" }));
            Assert.That(schema.RequiredDetails, Is.EquivalentTo(schema.Details.Keys));
            Assert.That(schema.Details["lockoutKind"].AllowedValuesByOutcome![AuditOutcome.Success],
                Is.EquivalentTo(new[] { "password" }));
        });
    }

    [Test]
    public void Validate_CompleteTransition_Accepts()
    {
        // Arrange
        var draft = Locked();

        // Act
        var result = validator.Validate(draft, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.None));
    }

    [TestCase(AuditOutcome.Denied)]
    [TestCase(AuditOutcome.Failure)]
    [TestCase((AuditOutcome)999)]
    public void Validate_NonSuccessOutcome_Rejects(AuditOutcome outcome)
    {
        // Arrange
        var draft = Locked() with { Outcome = outcome };

        // Act
        var result = validator.Validate(draft, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.OutcomeNotAllowed));
    }

    [TestCase(AuditActorKind.User, false)]
    [TestCase(AuditActorKind.Anonymous, false)]
    [TestCase(AuditActorKind.Service, true)]
    [TestCase((AuditActorKind)999, false)]
    public void Validate_UnconfirmedServiceActor_Rejects(AuditActorKind kind, bool emptyId)
    {
        // Arrange
        var actor = new AuditActor(kind, emptyId ? Guid.Empty : kind == AuditActorKind.Anonymous ? null : ServiceId);

        // Act
        var result = validator.Validate(Locked(), new AuditContext(actor, CorrelationId));

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidContext));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Validate_MissingPersistedEventId_Rejects(bool empty)
    {
        // Arrange
        var draft = Locked() with { EventId = empty ? Guid.Empty : null };

        // Act
        var result = validator.Validate(draft, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.EventIdConflict));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Validate_CourseProvided_Rejects(bool empty)
    {
        // Arrange
        var draft = Locked() with { CourseId = empty ? Guid.Empty : CourseId };

        // Act
        var result = validator.Validate(draft, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.CourseNotAllowed));
    }

    [TestCase(null, null)]
    [TestCase(AuditResourceTypes.Course, "22222222-2222-2222-2222-222222222222")]
    [TestCase(AuditResourceTypes.Account, "not-an-account-id")]
    [TestCase(AuditResourceTypes.Account, "00000000-0000-0000-0000-000000000000")]
    public void Validate_InvalidAccountTarget_Rejects(string? type, string? id)
    {
        // Arrange
        var draft = Locked() with { Resource = type is null ? null : new AuditResourceRef(type, id!) };

        // Act
        var result = validator.Validate(draft, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidResource));
    }

    [TestCase("lockoutKind")]
    [TestCase("lockoutStartedAt")]
    [TestCase("lockoutEnd")]
    public void Validate_RequiredDetailMissing_Rejects(string key)
    {
        // Arrange
        var details = CopyDetails();
        details.Remove(key);

        // Act
        var result = validator.Validate(Locked() with { Details = details }, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Validate_AllDetailsMissing_Rejects(bool empty)
    {
        // Arrange
        var draft = Locked() with { Details = empty ? new Dictionary<string, string>() : null };

        // Act
        var result = validator.Validate(draft, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [TestCase("mfa")]
    [TestCase("both")]
    [TestCase("Password")]
    [TestCase("password\n")]
    [TestCase("")]
    public void Validate_UnsupportedLockoutKind_Rejects(string value)
    {
        // Arrange
        var details = CopyDetails();
        details["lockoutKind"] = value;

        // Act
        var result = validator.Validate(Locked() with { Details = details }, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    private static IEnumerable<TestCaseData> InvalidTimes() =>
        from key in new[] { "lockoutStartedAt", "lockoutEnd" }
        from value in new[] { "", "2026-12-04T10:00:00", "2026-12-04T10:00:00+01:00",
            "2026-13-04T10:00:00Z", "2026-12-04T10:00:00.12345678Z", "2026-12-04T10:00:00Z\n" }
        select new TestCaseData(key, value);

    [TestCaseSource(nameof(InvalidTimes))]
    public void Validate_InvalidUtcTime_Rejects(string key, string value)
    {
        // Arrange
        var details = CopyDetails();
        details[key] = value;

        // Act
        var result = validator.Validate(Locked() with { Details = details }, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [TestCase("lockoutStartedAt")]
    [TestCase("lockoutEnd")]
    public void Validate_FractionalUtcTime_Accepts(string key)
    {
        // Arrange
        var details = CopyDetails();
        details[key] = "2026-12-04T10:01:00.1234567Z";

        // Act
        var result = validator.Validate(Locked() with { Details = details }, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.None));
    }

    [TestCase("reasonCode", AuditRejectionCode.UnknownDetailKey)]
    [TestCase("email", AuditRejectionCode.UnknownDetailKey)]
    [TestCase("sourceAddress", AuditRejectionCode.UnknownDetailKey)]
    [TestCase("password", AuditRejectionCode.ForbiddenDetailKey)]
    [TestCase("token", AuditRejectionCode.ForbiddenDetailKey)]
    public void Validate_ExtraOrSensitiveDetail_Rejects(string key, AuditRejectionCode expected)
    {
        // Arrange
        var details = CopyDetails();
        details[key] = "untrusted-value";

        // Act
        var result = validator.Validate(Locked() with { Details = details }, ServiceContext);

        // Assert
        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void Validate_ExistingLoginWithoutEventId_RemainsValid()
    {
        // Arrange
        var draft = new AuditEventDraft(AuditEventTypes.AuthLogin, AuditOutcome.Success, Resource: TargetAccount);

        // Act
        var result = validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.None));
        Assert.That(AuditEventCatalog.Schemas[AuditEventTypes.AuthLogin].RequiresEventId, Is.False);
    }

    private static Dictionary<string, string> CopyDetails() => new(Locked().Details!, StringComparer.Ordinal);
}
