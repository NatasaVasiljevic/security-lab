using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

// ASN-04 / ASN-06 (Team 15): catalog schemas assignment.deadline.extended and assignment.attempt.started.
// A valid record is accepted; an unknown detail, a wrong format, a missing course or resource and a Denied
// outcome (refusals are access.denied) are rejected.
[TestFixture]
public sealed class AssignmentAuditContractTests
{
    private static readonly AuditDraftValidator Validator = new();

    private static readonly string Assignment = AssignmentId.ToString();

    // ------------------------------------------------------------ assignment.deadline.extended

    [Test]
    public void DeadlineExtended_Success_IsAccepted()
    {
        Assert.That(Validator.Validate(DeadlineExtended(), UserContext), Is.EqualTo(AuditRejectionCode.None));
    }

    [TestCase("invalid_student")]
    [TestCase("archived")]
    [TestCase("not_enrolled")]
    [TestCase("invalid_deadline")]
    [TestCase("save_failed")]
    [TestCase("storage_unavailable")]
    public void DeadlineExtended_FailureWithClosedReason_IsAccepted(string reason)
    {
        var draft = new AuditEventDraft(
            AuditEventTypes.AssignmentDeadlineExtended,
            AuditOutcome.Failure,
            CourseId,
            Details: Details(("assignmentId", Assignment), ("reasonCode", reason)));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.None));
    }

    [Test]
    public void DeadlineExtended_FailureWithDeadlinesAndStudent_IsAccepted()
    {
        var draft = DeadlineExtended(AuditOutcome.Failure, Details(
            ("assignmentId", Assignment),
            ("previousDueAt", "2030-01-01T00:00:00Z"),
            ("newDueAt", "2029-01-01T00:00:00.1234567Z"),
            ("reasonCode", "invalid_deadline")));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.None));
    }

    // Refusals are recorded once, as access.denied (asn06.forbidden).
    [Test]
    public void DeadlineExtended_Denied_IsRejected()
    {
        var draft = DeadlineExtended(AuditOutcome.Denied, Details(
            ("assignmentId", Assignment), ("reasonCode", "invalid_student")));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.OutcomeNotAllowed));
        Assert.That(Validator.Validate(draft, AnonymousContext), Is.EqualTo(AuditRejectionCode.OutcomeNotAllowed));
    }

    [Test]
    public void DeadlineExtended_AnonymousOrServiceActor_IsRejected()
    {
        Assert.That(Validator.Validate(DeadlineExtended(), AnonymousContext), Is.EqualTo(AuditRejectionCode.InvalidContext));
        Assert.That(Validator.Validate(DeadlineExtended(), ServiceContext), Is.EqualTo(AuditRejectionCode.InvalidContext));
    }

    [TestCase(null)]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public void DeadlineExtended_WithoutCourse_IsRejected(string? course)
    {
        var draft = DeadlineExtended() with { CourseId = course is null ? null : Guid.Parse(course) };

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.CourseRequired));
    }

    [Test]
    public void DeadlineExtended_SuccessWithoutStudent_IsRejected()
    {
        var draft = DeadlineExtended() with { Resource = null };

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidResource));
    }

    // The student is an account UUID, never an index number or other personal data.
    [TestCase("Account", "2021-0136")]
    [TestCase("Account", "student-oib")]
    [TestCase("Course", "22222222-2222-2222-2222-222222222222")]
    [TestCase("Attempt", "22222222-2222-2222-2222-222222222222")]
    public void DeadlineExtended_ResourceNotAnAccountUuid_IsRejected(string type, string id)
    {
        var draft = DeadlineExtended() with { Resource = new AuditResourceRef(type, id) };

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidResource));
    }

    [TestCase("assignmentId")]
    [TestCase("previousDueAt")]
    [TestCase("newDueAt")]
    public void DeadlineExtended_SuccessWithoutRequiredDetail_IsRejected(string missing)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["assignmentId"] = Assignment,
            ["previousDueAt"] = "2030-01-01T00:00:00Z",
            ["newDueAt"] = "2030-02-01T00:00:00Z",
        };
        details.Remove(missing);

        Assert.That(Validator.Validate(DeadlineExtended(details: details), UserContext),
            Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [Test]
    public void DeadlineExtended_FailureWithoutReason_IsRejected()
    {
        var draft = DeadlineExtended(AuditOutcome.Failure, Details(("assignmentId", Assignment)));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [TestCase("studentIndex", "2021-0136")]
    [TestCase("actorId", "11111111-1111-1111-1111-111111111111")]
    [TestCase("courseName", "oib")]
    [TestCase("comment", "late because of illness")]
    public void DeadlineExtended_UnknownDetail_IsRejected(string key, string value)
    {
        var draft = DeadlineExtended(details: Details(
            ("assignmentId", Assignment),
            ("previousDueAt", "2030-01-01T00:00:00Z"),
            ("newDueAt", "2030-02-01T00:00:00Z"),
            (key, value)));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.UnknownDetailKey));
    }

    // Wrong formats: assignmentId not a UUID, a deadline without Z or with an offset, a reason outside the list.
    [TestCase("assignmentId", "course-oib")]
    [TestCase("assignmentId", "00000000-0000-0000-0000-000000000000")]
    [TestCase("previousDueAt", "2030-01-01T00:00:00")]
    [TestCase("previousDueAt", "2030-01-01T00:00:00+01:00")]
    [TestCase("newDueAt", "01/02/2030")]
    [TestCase("newDueAt", "2030-02-01T00:00:00Z\n")]
    public void DeadlineExtended_WrongFormat_IsRejected(string key, string value)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["assignmentId"] = Assignment,
            ["previousDueAt"] = "2030-01-01T00:00:00Z",
            ["newDueAt"] = "2030-02-01T00:00:00Z",
            [key] = value,
        };

        Assert.That(Validator.Validate(DeadlineExtended(details: details), UserContext),
            Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [TestCase("forbidden")]          // a refusal is access.denied, not a failure
    [TestCase("attempt_limit")]
    [TestCase("other")]
    public void DeadlineExtended_ReasonOutsideClosedList_IsRejected(string reason)
    {
        var draft = DeadlineExtended(AuditOutcome.Failure, Details(("assignmentId", Assignment), ("reasonCode", reason)));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [Test]
    public void DeadlineExtended_ReasonOnSuccess_IsRejected()
    {
        var draft = DeadlineExtended(details: Details(
            ("assignmentId", Assignment),
            ("previousDueAt", "2030-01-01T00:00:00Z"),
            ("newDueAt", "2030-02-01T00:00:00Z"),
            ("reasonCode", "save_failed")));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.UnknownDetailKey));
    }

    // ------------------------------------------------------------ assignment.attempt.started

    [Test]
    public void AttemptStarted_Success_IsAccepted()
    {
        Assert.That(Validator.Validate(AttemptStarted(), UserContext), Is.EqualTo(AuditRejectionCode.None));
    }

    [TestCase("not_available")]
    [TestCase("storage_unavailable")]
    public void AttemptStarted_FailureWithClosedReason_IsAccepted(string reason)
    {
        var draft = AttemptStarted(AuditOutcome.Failure, Details(("assignmentId", Assignment), ("reasonCode", reason)));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.None));
    }

    // The attempt limit is a refusal: access.denied with policyId asn04.attempt_limit, not this type.
    [Test]
    public void AttemptStarted_Denied_IsRejected()
    {
        var draft = AttemptStarted(AuditOutcome.Denied, Details(("assignmentId", Assignment), ("reasonCode", "attempt_limit")));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.OutcomeNotAllowed));
    }

    [TestCase("attempt_limit")]
    [TestCase("forbidden")]
    [TestCase("expired")]
    public void AttemptStarted_ReasonOutsideClosedList_IsRejected(string reason)
    {
        var draft = AttemptStarted(AuditOutcome.Failure, Details(("assignmentId", Assignment), ("reasonCode", reason)));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [Test]
    public void AttemptStarted_WithoutCourse_IsRejected()
    {
        Assert.That(Validator.Validate(AttemptStarted() with { CourseId = null }, UserContext),
            Is.EqualTo(AuditRejectionCode.CourseRequired));
    }

    [Test]
    public void AttemptStarted_SuccessWithoutAttempt_IsRejected()
    {
        Assert.That(Validator.Validate(AttemptStarted() with { Resource = null }, UserContext),
            Is.EqualTo(AuditRejectionCode.InvalidResource));
    }

    [TestCase("Attempt", "attempt-1")]
    [TestCase("Attempt", "00000000-0000-0000-0000-000000000000")]
    [TestCase("Account", "99999999-9999-9999-9999-999999999999")]
    public void AttemptStarted_ResourceNotAnAttemptUuid_IsRejected(string type, string id)
    {
        var draft = AttemptStarted() with { Resource = new AuditResourceRef(type, id) };

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidResource));
    }

    [Test]
    public void AttemptStarted_WithoutAssignment_IsRejected()
    {
        var draft = AttemptStarted(details: Details());

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [TestCase("answers", "a")]
    [TestCase("attemptNumber", "2")]
    [TestCase("studentId", "22222222-2222-2222-2222-222222222222")]
    public void AttemptStarted_UnknownDetail_IsRejected(string key, string value)
    {
        var draft = AttemptStarted(details: Details(("assignmentId", Assignment), (key, value)));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.UnknownDetailKey));
    }

    // Attempt is accepted only by schemas that name it, like Group; the default allowlist is unchanged.
    [Test]
    public void AttemptResource_IsNotAcceptedByDefaultAllowlist()
    {
        var draft = new AuditEventDraft(
            AuditEventTypes.AccessDenied,
            AuditOutcome.Denied,
            Resource: Attempt,
            Details: Details(("action", "assignment.attempt.start"), ("denialReason", "policy_denied")));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.InvalidResource));
    }

    // The refusals of both use cases stay valid access.denied records.
    [TestCase("assignment.attempt.start", "asn04.forbidden")]
    [TestCase("assignment.attempt.start", "asn04.attempt_limit")]
    [TestCase("assignment.deadline.extend", "asn06.forbidden")]
    public void Refusal_IsAValidAccessDenied(string action, string policyId)
    {
        var draft = new AuditEventDraft(
            AuditEventTypes.AccessDenied,
            AuditOutcome.Denied,
            CourseId,
            Details: Details(
                ("action", action),
                ("denialReason", "policy_denied"),
                ("policyId", policyId),
                ("policyVersion", "v1")));

        Assert.That(Validator.Validate(draft, UserContext), Is.EqualTo(AuditRejectionCode.None));
    }
}
