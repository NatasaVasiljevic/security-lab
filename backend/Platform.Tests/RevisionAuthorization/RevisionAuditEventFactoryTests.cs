using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Identity.Models.Audit;
using Platform.Audit.Contracts;

namespace Platform.Tests.RevisionAuthorization;

[TestFixture]
public sealed class RevisionAuditEventFactoryTests
{
    [TestCase("submit", AuditEventTypes.RevisionSubmitted)]
    [TestCase("approve", AuditEventTypes.RevisionApproved)]
    [TestCase("return", AuditEventTypes.RevisionReturned)]
    public void CreateCompletedEvent_KnownOperation_ReturnsSuccessWithStableAuditFields(string action, string eventType)
    {
        // Arrange
        var operationId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var courseId = Guid.NewGuid();
        var authorId = Guid.NewGuid();
        var laboratoryId = Guid.NewGuid();
        var hash = new string('a', 64);

        // Act
        var result = RevisionAuditEventFactory.CreateCompletedEvent(action, operationId, revisionId,
            courseId, authorId, hash, laboratoryId, 7);

        // Assert
        Assert.That(result, Is.TypeOf<AuditMappingResult<AuditEventDraft>.Success>());
        var draft = ((AuditMappingResult<AuditEventDraft>.Success)result).Value;
        Assert.Multiple(() =>
        {
            Assert.That(draft.EventType, Is.EqualTo(eventType));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(draft.EventId, Is.EqualTo(operationId));
            Assert.That(draft.CourseId, Is.EqualTo(courseId));
            Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Revision, revisionId.ToString("D"))));
            Assert.That(draft.Details, Is.EquivalentTo(new Dictionary<string, string>
            {
                ["authorId"] = authorId.ToString("D"), ["operationId"] = operationId.ToString("D"),
                ["contentHash"] = hash, ["laboratoryId"] = laboratoryId.ToString("D"), ["revisionNumber"] = "7"
            }));
        });
    }

    [TestCase("delete")]
    [TestCase("APPROVE")]
    [TestCase("")]
    [TestCase(null)]
    public void CreateCompletedEvent_UnknownOperation_ReturnsFailure(string? action)
    {
        // Arrange
        var id = Guid.NewGuid();

        // Act
        var result = RevisionAuditEventFactory.CreateCompletedEvent(action, id, id, id, id, new string('a', 64), null, null);

        // Assert
        Assert.That(result, Is.EqualTo(new AuditMappingResult<AuditEventDraft>.Failure(AuditRejectionCode.UnknownEventType)));
    }

    private static AccessRequest CreateRequest(string action)
    {
        return new AccessRequest(
            new SubjectRef(Guid.NewGuid().ToString(), AccountState.Active),
            action,
            new ResourceRef("revision", Guid.NewGuid().ToString()),
            "test-correlation");
    }

    [TestCase(RevisionActions.Submit)]
    [TestCase(RevisionActions.Approve)]
    [TestCase(RevisionActions.Return)]
    [TestCase(RevisionActions.UnlockAccount)]
    public void DeniedRevisionAction_CreatesAuditEvent(string action)
    {
        var request = CreateRequest(action);
        var decision = AccessDecision.Deny(
            AccessDenialReason.PolicyError,
            request.CorrelationId,
            "v1");

        var result = RevisionAuditEventFactory.CreateDeniedEvent(request, decision);

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
        Assert.That(result.Outcome, Is.EqualTo(AuditOutcome.Denied));
        Assert.That(result.Details!["action"], Is.EqualTo(action));
        Assert.That(result.Details["denialReason"], Is.EqualTo("policy_error"));
    }

    [Test]
    public void AllowedAction_DoesNotCreateDeniedEvent()
    {
        var request = CreateRequest(RevisionActions.Approve);
        var decision = AccessDecision.Allow("rev05.revision-approval", request.CorrelationId, "v1");

        var result = RevisionAuditEventFactory.CreateDeniedEvent(request, decision);

        Assert.That(result, Is.Null);
    }

    [Test]
    public void AnonymousEntryDenial_CreatesAuditEventWithoutResource()
    {
        var request = new AccessRequest(null, "revision.entry", null, "test-correlation");
        var draft = RevisionAuditEventFactory.CreateDeniedEvent(request,
            AccessDecision.Deny(AccessDenialReason.Unauthenticated, request.CorrelationId));

        Assert.That(draft, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(draft!.EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(draft.Details!["action"], Is.EqualTo("revision.entry"));
            Assert.That(draft.Details["denialReason"], Is.EqualTo("unauthenticated"));
            Assert.That(draft.Resource, Is.Null);
            Assert.That(draft.CourseId, Is.Null);
        });
    }

    [TestCase(AccessDenialReason.PolicyDenied, "policy_denied")]
    [TestCase(AccessDenialReason.PolicyError, "policy_error")]
    public void PolicyDenialAndEvaluationError_KeepDistinctReasonCodes(AccessDenialReason reason, string expected)
    {
        var request = CreateRequest(RevisionActions.Read);
        var draft = RevisionAuditEventFactory.CreateDeniedEvent(request,
            AccessDecision.Deny(reason, request.CorrelationId));

        Assert.That(draft, Is.Not.Null);
        Assert.That(draft!.Details!["denialReason"], Is.EqualTo(expected));
    }

    [Test]
    public void UnknownAction_DoesNotCreateRevisionAuditEvent()
    {
        var request = CreateRequest("revision.delete");
        var decision = AccessDecision.Deny(
            AccessDenialReason.UnknownAction, request.CorrelationId);

        var result = RevisionAuditEventFactory.CreateDeniedEvent(request, decision);

        Assert.That(result, Is.Null);
    }
}
