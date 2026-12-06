using Platform.Audit.Contracts;

namespace Platform.Audit.Tests;

// One valid draft per catalog event type, with a matching trusted context.
// Synthetic identifiers only; no real accounts or courses.
internal static class AuditDraftExamples
{
    public static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TargetAccountId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid CourseId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid DelegationId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    public const string CorrelationId = "corr-0001";

    public static AuditContext UserContext { get; } = new(AuditActor.ForUser(UserId), CorrelationId);
    public static AuditContext ServiceContext { get; } = new(AuditActor.ForService(ServiceId), CorrelationId);
    public static AuditContext AnonymousContext { get; } = new(AuditActor.Anonymous, CorrelationId);

    public static AuditResourceRef TargetAccount { get; } =
        new(AuditResourceTypes.Account, TargetAccountId.ToString());

    public static AuditResourceRef Course { get; } =
        new(AuditResourceTypes.Course, CourseId.ToString());

    public static AuditResourceRef Group { get; } =
        new(AuditResourceTypes.Group, "77777777-7777-7777-7777-777777777777");

    public static IEnumerable<AuditEventDraft> Team21CourseChanges()
    {
        yield return new(AuditEventTypes.CourseCreated, AuditOutcome.Success, CourseId, Course);
        yield return new(AuditEventTypes.CourseArchived, AuditOutcome.Success, CourseId, Course);
        yield return new(AuditEventTypes.CourseGroupCreated, AuditOutcome.Success, CourseId, Group);
        yield return new(AuditEventTypes.CourseGroupMemberAdded, AuditOutcome.Success, CourseId, TargetAccount,
            Details(("groupId", Group.Id)));
        yield return new(AuditEventTypes.CourseGroupMemberRemoved, AuditOutcome.Success, CourseId, TargetAccount,
            Details(("groupId", Group.Id)));
    }

    public static IEnumerable<(AuditEventDraft Draft, AuditContext Context)> ValidPerEventType()
    {
        yield return (
            new AuditEventDraft(AuditEventTypes.AuthLogin, AuditOutcome.Success, Resource: TargetAccount),
            UserContext);

        yield return (
            new AuditEventDraft(AuditEventTypes.AuthLogout, AuditOutcome.Success),
            UserContext);

        yield return (
            new AuditEventDraft(AuditEventTypes.AuthLoginThrottled, AuditOutcome.Denied),
            AnonymousContext);
        yield return (new AuditEventDraft(AuditEventTypes.AuthMfaThrottled, AuditOutcome.Denied), AnonymousContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthMfaBackupCodesGenerated,
                AuditOutcome.Success,
                Resource: TargetAccount),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthMfaBackupCodeRedeemed,
                AuditOutcome.Success,
                Resource: TargetAccount),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthMfaBackupCodeRejected,
                AuditOutcome.Denied),
            AnonymousContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthMfaBackupCodesRevoked,
                AuditOutcome.Success,
                Resource: TargetAccount),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthMfaEnrollmentStarted,
                AuditOutcome.Success,
                Resource: TargetAccount),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthMfaEnabled,
                AuditOutcome.Success,
                Resource: TargetAccount),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthMfaVerified,
                AuditOutcome.Success,
                Resource: TargetAccount),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthSessionRevoked,
                AuditOutcome.Success,
                Resource: TargetAccount,
                Details: Details(
                    ("revocationCause", "user_request"),
                    ("revokedHandle", "66666666-6666-6666-6666-666666666666"))),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuthSessionRevoked,
                AuditOutcome.Success,
                Resource: TargetAccount,
                Details: Details(("revocationCause", "mfa_policy"))),
            ServiceContext);

        yield return (StatusChange(), UserContext);

        yield return (Unlock(), UserContext);
        yield return (Locked(), ServiceContext);
        yield return (AccountCreated(), UserContext);

        yield return (Rotation(), UserContext);

        foreach (var eventType in new[] { AuditEventTypes.RevisionSubmitted, AuditEventTypes.RevisionApproved,
                     AuditEventTypes.RevisionReturned })
            yield return (new AuditEventDraft(eventType, AuditOutcome.Success, CourseId,
                new AuditResourceRef(AuditResourceTypes.Revision, TargetAccountId.ToString()),
                Details(("authorId", UserId.ToString()), ("operationId", DelegationId.ToString()),
                    ("contentHash", new string('a', 64)), ("laboratoryId", TargetAccountId.ToString()),
                    ("revisionNumber", "1"))), UserContext);

        foreach (var draft in Team21CourseChanges())
            yield return (draft, UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.CourseMemberRoleChanged,
                AuditOutcome.Success,
                CourseId,
                TargetAccount,
                Details(("oldRole", "student"), ("newRole", "assistant"))),
            UserContext);

        yield return (Delegation(AuditEventTypes.CourseDelegationGranted), UserContext);
        yield return (Delegation(AuditEventTypes.CourseDelegationRevoked), UserContext);
        yield return (Delegation(AuditEventTypes.CourseDelegationExpired), ServiceContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AccessDenied,
                AuditOutcome.Denied,
                Details: Details(
                    ("action", "audit.events.read"),
                    ("denialReason", "no_policy"),
                    ("policyVersion", "v0"))),
            UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.LabVisibilityAccessed,
                AuditOutcome.Success,
                Details: Details(("action", "lab.key.read"), ("laboratoryId", TargetAccountId.ToString()))),
            ServiceContext);

        yield return (ResultsSensitiveAccessed(), UserContext);

        yield return (
            new AuditEventDraft(
                AuditEventTypes.AuditEventsViewed,
                AuditOutcome.Success,
                CourseId,
                Course,
                Details(
                    ("filterType", "auth.login"),
                    ("filterOutcome", "denied"),
                    ("filterFrom", "2026-11-01T00:00:00Z"),
                    ("filterTo", "2026-11-08T00:00:00Z"),
                    ("resultCount", "3"))),
            UserContext);
        yield return (DeadlineExtended(), UserContext);
        yield return (AttemptStarted(), UserContext);
        foreach (string eventType in new[] { AuditEventTypes.LaboratoryCreated, AuditEventTypes.LaboratoryRenamed })
            yield return (new AuditEventDraft(eventType, AuditOutcome.Success, CourseId,
                Details: Details(("laboratoryId", TargetAccountId.ToString()))), UserContext);
        yield return (TranslationAdded(), UserContext);
    }

    public static AuditEventDraft TranslationAdded() =>
        new(
            AuditEventTypes.LaboratoryTranslationAdded,
            AuditOutcome.Success,
            CourseId,
            new AuditResourceRef(AuditResourceTypes.Revision, DelegationId.ToString("D")),
            Details(("laboratoryId", TargetAccountId.ToString("D")), ("language", "en")));

    public static AuditEventDraft ResultsSensitiveAccessed() =>
        new(
            AuditEventTypes.ResultsSensitiveAccessed,
            AuditOutcome.Success,
            CourseId,
            new AuditResourceRef(AuditResourceTypes.Attempt, TargetAccountId.ToString("D")),
            Details(
                ("grantId", DelegationId.ToString("D")),
                ("policyId", "elevated-grant.results.sensitive.read"),
                ("policyVersion", "v1")));

    public static AuditEventDraft StatusChange(
        AuditOutcome outcome = AuditOutcome.Success,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(
            AuditEventTypes.AccountStatusChanged,
            outcome,
            Resource: TargetAccount,
            Details: details ?? Details(("oldStatus", "active"), ("newStatus", "blocked")));

     // IDN-01: administrator creates an account.
    public static AuditEventDraft AccountCreated(
        AuditOutcome outcome = AuditOutcome.Success,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(
            AuditEventTypes.AccountCreated,
            outcome,
            Resource: outcome == AuditOutcome.Success ? TargetAccount : null,
            Details: details);

    public static AuditEventDraft Unlock(
        AuditOutcome outcome = AuditOutcome.Success,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(
            AuditEventTypes.AccountUnlocked,
            outcome,
            Resource: TargetAccount,
            Details: details ?? Details(("lockoutEnd", "2026-11-23T10:15:00Z")));

    public static AuditEventDraft Locked() =>
        new(AuditEventTypes.AccountLocked, AuditOutcome.Success,
            Resource: TargetAccount,
            Details: Details(("lockoutKind", "password"),
                ("lockoutStartedAt", "2026-12-04T10:00:00Z"), ("lockoutEnd", "2026-12-04T10:15:00Z")),
            EventId: Guid.Parse("77777777-7777-7777-7777-777777777777"));

    public static AuditEventDraft Rotation(
        AuditOutcome outcome = AuditOutcome.Success,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(
            AuditEventTypes.SessionRotated,
            outcome,
            Resource: TargetAccount,
            Details: details ?? Details(("trigger", "login")));

    // ASN-06 (Team 15): a later deadline for one student; the resource is the student's account.
    public static readonly Guid AssignmentId = Guid.Parse("88888888-8888-8888-8888-888888888888");
    public static readonly Guid AttemptId = Guid.Parse("99999999-9999-9999-9999-999999999999");

    public static AuditResourceRef Attempt { get; } = new(AuditResourceTypes.Attempt, AttemptId.ToString());

    public static AuditEventDraft DeadlineExtended(
        AuditOutcome outcome = AuditOutcome.Success,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(
            AuditEventTypes.AssignmentDeadlineExtended,
            outcome,
            CourseId,
            TargetAccount,
            details ?? Details(
                ("assignmentId", AssignmentId.ToString()),
                ("previousDueAt", "2030-01-01T00:00:00Z"),
                ("newDueAt", "2030-02-01T00:00:00Z")));

    // ASN-04 (Team 15): a started attempt; the resource is the new attempt.
    public static AuditEventDraft AttemptStarted(
        AuditOutcome outcome = AuditOutcome.Success,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(
            AuditEventTypes.AssignmentAttemptStarted,
            outcome,
            CourseId,
            outcome == AuditOutcome.Success ? Attempt : null,
            details ?? Details(("assignmentId", AssignmentId.ToString())));

    public static IReadOnlyDictionary<string, string> Details(params (string Key, string Value)[] entries) =>
        entries.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

    private static AuditEventDraft Delegation(string eventType) =>
        new(
            eventType,
            AuditOutcome.Success,
            CourseId,
            TargetAccount,
            Details(("action", "audit.events.read"), ("delegationId", DelegationId.ToString())));
}
