namespace Platform.Audit.Contracts;

/// <summary>
/// Event types of catalog schema version 1. Adding a type also needs its schema
/// and a test; see docs/components/audit/CONTRACTS.md.
/// </summary>
public static class AuditEventTypes
{
    public const string ContractVersion = "0.1";

    public const string AuthLogin = "auth.login";
    public const string AuthLogout = "auth.logout";
    public const string AuthLoginThrottled = "auth.login.throttled";
    public const string AuthMfaThrottled = "auth.mfa.throttled";
    public const string AuthMfaEnrollmentStarted = "auth.mfa.enrollment.started";
    public const string AuthMfaEnabled = "auth.mfa.enabled";
    public const string AuthMfaVerified = "auth.mfa.verified";
    public const string AuthMfaBackupCodesGenerated = "auth.mfa.backup_codes.generated";
    public const string AuthMfaBackupCodeRedeemed = "auth.mfa.backup_code.redeemed";
    public const string AuthMfaBackupCodeRejected = "auth.mfa.backup_code.rejected";
    public const string AuthMfaBackupCodesRevoked = "auth.mfa.backup_codes.revoked";
    public const string AuthSessionRevoked = "auth.session.revoked";
    public const string AccountStatusChanged = "account.status.changed";
    public const string AccountUnlocked = "account.unlocked";
    public const string AccountLocked = "account.locked";
    public const string AccountCreated = "account.created";
    public const string SessionRotated = "session.rotated";
    public const string CourseCreated = "course.created";
    public const string CourseArchived = "course.archived";
    public const string CourseGroupCreated = "course.group.created";
    public const string CourseGroupMemberAdded = "course.group.member.added";
    public const string CourseGroupMemberRemoved = "course.group.member.removed";
    public const string CourseMemberRoleChanged = "course.member.role.changed";
    public const string CourseDelegationGranted = "course.delegation.granted";
    public const string CourseDelegationRevoked = "course.delegation.revoked";
    public const string CourseDelegationExpired = "course.delegation.expired";
    public const string AccessDenied = "access.denied";
    public const string RevisionSubmitted = "revision.submitted";
    public const string RevisionApproved = "revision.approved";
    public const string RevisionReturned = "revision.returned";
    public const string AuditEventsViewed = "audit.events.viewed";
    public const string LabVisibilityAccessed = "lab.visibility.accessed";
    public const string ResultsSensitiveAccessed = "results.sensitive.accessed";
    public const string LaboratoryCreated = "laboratory.created";
    public const string LaboratoryRenamed = "laboratory.renamed";
    // LAB-07 (Team 14): a teacher adds a translation to a draft revision. Refusals stay access.denied.
    public const string LaboratoryTranslationAdded = "laboratory.translation.added";
    // ASN-06 / ASN-04 (Team 15): individual deadline extension and attempt start. Refusals stay access.denied.
    public const string AssignmentDeadlineExtended = "assignment.deadline.extended";
    public const string AssignmentAttemptStarted = "assignment.attempt.started";
}
