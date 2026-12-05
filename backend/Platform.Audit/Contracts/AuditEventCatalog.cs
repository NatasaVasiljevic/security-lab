using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Platform.Audit.Contracts;

/// <summary>
/// Catalog schema version 1: every event type the Audit module accepts and what each one
/// allows. Anything not listed here is rejected. See docs/components/audit/CONTRACTS.md.
/// </summary>
public static class AuditEventCatalog
{
    public const int SchemaVersion = 1;
    public const int MaxDetailKeys = 20;
    public const int MaxDetailsBytes = 2048;
    public const int MaxDetailValueLength = 64;

    private static readonly IReadOnlySet<AuditActorKind> User = Kinds(AuditActorKind.User);
    private static readonly IReadOnlySet<AuditActorKind> Service = Kinds(AuditActorKind.Service);
    private static readonly IReadOnlySet<AuditActorKind> Anonymous = Kinds(AuditActorKind.Anonymous);
    private static readonly IReadOnlySet<AuditActorKind> UserOrAnonymous =
        Kinds(AuditActorKind.User, AuditActorKind.Anonymous);

    private static readonly AuditDetailField ReasonCode = new(
        AuditDetailFormat.Code,
        new[] { AuditOutcome.Denied, AuditOutcome.Failure }.ToFrozenSet());
    private static readonly AuditDetailField FailureReasonCode = new(
        AuditDetailFormat.Code,
        new[] { AuditOutcome.Failure }.ToFrozenSet());
    // IDN-06 (#252): a refused enrollment (step-up password check). Never the password itself.
    private static readonly AuditDetailField MfaEnrollmentFailureReasonCode = new(
        AuditDetailFormat.Code,
        new[] { AuditOutcome.Failure }.ToFrozenSet(),
        new[] { AuditOutcome.Failure }.ToFrozenSet(),
        ValuesByOutcome((AuditOutcome.Failure, Codes("invalid_password", "account_locked"))));
    private static readonly AuditDetailField MfaEnabledFailureReasonCode = new(
        AuditDetailFormat.Code,
        new[] { AuditOutcome.Failure }.ToFrozenSet(),
        new[] { AuditOutcome.Failure }.ToFrozenSet(),
        ValuesByOutcome((AuditOutcome.Failure, Codes(
            "invalid_code",
            "no_valid_enrollment",
            "already_enabled",
            "invalid_enrollment",
            "session_inactive",
            "session_rotation_failed"))));
    private static readonly AuditDetailField MfaVerifiedReasonCode = new(
        AuditDetailFormat.Code,
        new[] { AuditOutcome.Denied, AuditOutcome.Failure }.ToFrozenSet(),
        new[] { AuditOutcome.Denied, AuditOutcome.Failure }.ToFrozenSet(),
        ValuesByOutcome(
            (AuditOutcome.Failure, Codes("invalid_code", "replayed_code", "invalid_secret", "session_inactive")),
            (AuditOutcome.Denied, Codes("attempt_limit"))));
    private static readonly IReadOnlySet<string> RevocationCauses =
        Codes("user_request", "mfa_attempts_exceeded");
    private static readonly IReadOnlySet<string> SuccessfulRevocationCauses =
        Codes("user_request", "mfa_attempts_exceeded", "mfa_policy");

    // Privileged changes: denied for an anonymous caller too, failed only for an authenticated one.
    private static readonly IReadOnlyDictionary<AuditOutcome, IReadOnlySet<AuditActorKind>> PrivilegedChange =
        Outcomes(
            (AuditOutcome.Success, User),
            (AuditOutcome.Denied, UserOrAnonymous),
            (AuditOutcome.Failure, User));

    private static readonly IReadOnlySet<AuditOutcome> SuccessOnly =
        new[] { AuditOutcome.Success }.ToFrozenSet();

    private static readonly IReadOnlySet<AuditOutcome> FailureOnly =
        new[] { AuditOutcome.Failure }.ToFrozenSet();

    public static IReadOnlyDictionary<string, AuditEventSchema> Schemas { get; } = new[]
    {
        new AuditEventSchema(
            AuditEventTypes.AuthLogin,
            Outcomes((AuditOutcome.Success, User), (AuditOutcome.Failure, UserOrAnonymous)),
            AuditPresence.Forbidden,
            AuditPresence.Optional,
            AuditResourceTypes.Account,
            Fields(
                ("reasonCode", ReasonCode),
                // IDN-22: full client address, masked by the reader of the login history.
                ("sourceAddress", new AuditDetailField(AuditDetailFormat.IpAddress)))),

        new AuditEventSchema(
            AuditEventTypes.AuthLogout,
            Outcomes((AuditOutcome.Success, User)),
            AuditPresence.Forbidden,
            AuditPresence.Forbidden,
            null,
            Fields()),

        new AuditEventSchema(
            AuditEventTypes.AuthLoginThrottled,
            Outcomes((AuditOutcome.Denied, Anonymous)),
            AuditPresence.Forbidden,
            AuditPresence.Forbidden,
            null,
            Fields()),
        // HTTP rejection before MFA verification; no account identity is inferred from a request.
        new AuditEventSchema(
            AuditEventTypes.AuthMfaThrottled,
            Outcomes((AuditOutcome.Denied, Anonymous)),
            AuditPresence.Forbidden,
            AuditPresence.Forbidden,
            null,
            Fields()),
        new AuditEventSchema(
            AuditEventTypes.AuthMfaBackupCodesGenerated,
            Outcomes((AuditOutcome.Success, User)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields()),

        new AuditEventSchema(
            AuditEventTypes.AuthMfaBackupCodeRedeemed,
            Outcomes((AuditOutcome.Success, UserOrAnonymous)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields()),

        new AuditEventSchema(
            AuditEventTypes.AuthMfaBackupCodeRejected,
            Outcomes((AuditOutcome.Denied, UserOrAnonymous)),
            AuditPresence.Forbidden,
            AuditPresence.Optional,
            AuditResourceTypes.Account,
            Fields()),

        new AuditEventSchema(
            AuditEventTypes.AuthMfaBackupCodesRevoked,
            Outcomes((AuditOutcome.Success, User)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields()),

        new AuditEventSchema(
            AuditEventTypes.AuthMfaEnrollmentStarted,
            Outcomes((AuditOutcome.Success, User), (AuditOutcome.Failure, User)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(("reasonCode", MfaEnrollmentFailureReasonCode))),

        new AuditEventSchema(
            AuditEventTypes.AuthMfaEnabled,
            Outcomes((AuditOutcome.Success, User), (AuditOutcome.Failure, User)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(("reasonCode", MfaEnabledFailureReasonCode))),

        new AuditEventSchema(
            AuditEventTypes.AuthMfaVerified,
            Outcomes(
                (AuditOutcome.Success, User),
                (AuditOutcome.Failure, User),
                (AuditOutcome.Denied, User)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(("reasonCode", MfaVerifiedReasonCode))),

        new AuditEventSchema(
            AuditEventTypes.AuthSessionRevoked,
            Outcomes((AuditOutcome.Success, Kinds(AuditActorKind.User, AuditActorKind.Service)),
                (AuditOutcome.Failure, User)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(
                ("revocationCause", new AuditDetailField(
                    AuditDetailFormat.Code,
                    AllowedValuesByOutcome: ValuesByOutcome(
                        (AuditOutcome.Success, SuccessfulRevocationCauses),
                        (AuditOutcome.Failure, RevocationCauses)))),
                ("revokedHandle", new AuditDetailField(AuditDetailFormat.Uuid)),
                ("reasonCode", FailureReasonCode))),

        new AuditEventSchema(
            AuditEventTypes.AccountStatusChanged,
            PrivilegedChange,
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(
                ("oldStatus", new AuditDetailField(AuditDetailFormat.AccountStatus)),
                ("newStatus", new AuditDetailField(AuditDetailFormat.AccountStatus)),
                ("reasonCode", ReasonCode))),

        // IDN-01: administrator creates an account. Success names the new account; a refusal (invalid input,
        // e-mail taken) has no account, so the resource is optional. The e-mail is never recorded (AUD-03).
        new AuditEventSchema(
            AuditEventTypes.AccountCreated,
            PrivilegedChange,
            AuditPresence.Forbidden,
            AuditPresence.Optional,
            AuditResourceTypes.Account,
            Fields(
                ("reasonCode", new AuditDetailField(
                    AuditDetailFormat.Code,
                    new[] { AuditOutcome.Failure }.ToFrozenSet(),
                    new[] { AuditOutcome.Failure }.ToFrozenSet(),
                    ValuesByOutcome((AuditOutcome.Failure, Codes("invalid_email", "weak_password", "identifier_taken"))))))),

        // IDN-05: a committed password lockout transition delivered from durable Identity storage.
        new AuditEventSchema(
            AuditEventTypes.AccountLocked,
            Outcomes((AuditOutcome.Success, Service)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(
                ("lockoutKind", new AuditDetailField(AuditDetailFormat.Code,
                    AllowedValuesByOutcome: ValuesByOutcome((AuditOutcome.Success, Codes("password"))))),
                ("lockoutStartedAt", new AuditDetailField(AuditDetailFormat.UtcTimestamp)),
                ("lockoutEnd", new AuditDetailField(AuditDetailFormat.UtcTimestamp))),
            new[] { "lockoutKind", "lockoutStartedAt", "lockoutEnd" }.ToFrozenSet())
        {
            ResourceIdFormat = AuditDetailFormat.Uuid,
            RequiresEventId = true
        },

        // IDN-05: administrator unlock. lockoutEnd is the lockout end that was cleared.
        new AuditEventSchema(
            AuditEventTypes.AccountUnlocked,
            PrivilegedChange,
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(
                ("lockoutEnd", new AuditDetailField(
                    AuditDetailFormat.UtcTimestamp,
                    new[] { AuditOutcome.Success }.ToFrozenSet())),
                ("lockoutKind", new AuditDetailField(
                    AuditDetailFormat.Code,
                    new[] { AuditOutcome.Success }.ToFrozenSet(),
                    AllowedValuesByOutcome: ValuesByOutcome(
                        (AuditOutcome.Success, Codes("password", "mfa", "both"))))),
                ("reasonCode", ReasonCode))),

        // IDN-11: session identifier rotation. Never carries the token, its hash or the session handle.
        new AuditEventSchema(
            AuditEventTypes.SessionRotated,
            Outcomes((AuditOutcome.Success, User), (AuditOutcome.Denied, User), (AuditOutcome.Failure, User)),
            AuditPresence.Forbidden,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(
                ("trigger", new AuditDetailField(AuditDetailFormat.Code)),
                ("reasonCode", ReasonCode))),

        CourseChange(AuditEventTypes.CourseCreated, AuditResourceTypes.Course, createsResource: true),
        CourseChange(AuditEventTypes.CourseArchived, AuditResourceTypes.Course),
        CourseChange(AuditEventTypes.CourseGroupCreated, AuditResourceTypes.Group, createsResource: true),
        GroupMemberChange(AuditEventTypes.CourseGroupMemberAdded),
        GroupMemberChange(AuditEventTypes.CourseGroupMemberRemoved),

        new AuditEventSchema(
            AuditEventTypes.CourseMemberRoleChanged,
            PrivilegedChange,
            AuditPresence.Required,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(
                ("oldRole", new AuditDetailField(AuditDetailFormat.CourseRole)),
                ("newRole", new AuditDetailField(AuditDetailFormat.CourseRole)),
                ("reasonCode", ReasonCode))),

        Delegation(AuditEventTypes.CourseDelegationGranted),
        Delegation(AuditEventTypes.CourseDelegationRevoked),

        new AuditEventSchema(
            AuditEventTypes.CourseDelegationExpired,
            Outcomes((AuditOutcome.Success, Service)),
            AuditPresence.Required,
            AuditPresence.Required,
            AuditResourceTypes.Account,
            Fields(
                ("action", new AuditDetailField(AuditDetailFormat.ActionId)),
                ("delegationId", new AuditDetailField(AuditDetailFormat.Uuid)))),

        new AuditEventSchema(
            AuditEventTypes.AccessDenied,
            Outcomes((AuditOutcome.Denied, UserOrAnonymous)),
            AuditPresence.Optional,
            AuditPresence.Optional,
            null,
            Fields(
                ("action", new AuditDetailField(AuditDetailFormat.ActionId)),
                ("denialReason", new AuditDetailField(AuditDetailFormat.AccessDenialReason)),
                ("policyId", new AuditDetailField(AuditDetailFormat.PolicyId)),
                ("policyVersion", new AuditDetailField(AuditDetailFormat.PolicyVersion)))),

        new AuditEventSchema(
            AuditEventTypes.AuditEventsViewed,
            Outcomes((AuditOutcome.Success, User)),
            AuditPresence.Required,
            AuditPresence.Required,
            AuditResourceTypes.Course,
            Fields(
                ("filterType", new AuditDetailField(AuditDetailFormat.ActionId)),
                ("filterOutcome", new AuditDetailField(AuditDetailFormat.OutcomeName)),
                ("filterFrom", new AuditDetailField(AuditDetailFormat.UtcTimestamp)),
                ("filterTo", new AuditDetailField(AuditDetailFormat.UtcTimestamp)),
                ("resultCount", new AuditDetailField(AuditDetailFormat.Count)))),

        // AUT-04/AUT-07 (Team 6): student view, preview and evaluator key read/write of one lab.
        // The evaluator reads the key as a service. No content and no answers, only the action.
        new AuditEventSchema(
            AuditEventTypes.LabVisibilityAccessed,
            Outcomes(
                (AuditOutcome.Success, Kinds(AuditActorKind.User, AuditActorKind.Service)),
                (AuditOutcome.Denied, Kinds(AuditActorKind.User, AuditActorKind.Service, AuditActorKind.Anonymous)),
                (AuditOutcome.Failure, Kinds(AuditActorKind.User, AuditActorKind.Service))),
            AuditPresence.Optional,
            AuditPresence.Forbidden,
            null,
            Fields(
                ("action", new AuditDetailField(AuditDetailFormat.ActionId)),
                ("laboratoryId", new AuditDetailField(AuditDetailFormat.Uuid)),
                ("reasonCode", ReasonCode)),
            new[] { "action", "laboratoryId" }.ToFrozenSet(StringComparer.Ordinal)),

        // ASN-06 (Team 15): an instructor gives one student a later deadline. Success is written by
        // IDeadlineExtensionStore through ITransactionalAuditWriter, in the transaction of the new deadline (D3).
        // A refusal is access.denied (asn06.forbidden), so this type has no Denied outcome (one record per refusal).
        // The resource is the student's account (UUID), required on Success; a Failure may have no valid student.
        new AuditEventSchema(
            AuditEventTypes.AssignmentDeadlineExtended,
            Outcomes((AuditOutcome.Success, User), (AuditOutcome.Failure, User)),
            AuditPresence.Required,
            AuditPresence.Optional,
            AuditResourceTypes.Account,
            Fields(
                ("assignmentId", new AuditDetailField(AuditDetailFormat.Uuid)),
                ("previousDueAt", new AuditDetailField(
                    AuditDetailFormat.UtcTimestamp,
                    RequiredForOutcomes: SuccessOnly)),
                ("newDueAt", new AuditDetailField(
                    AuditDetailFormat.UtcTimestamp,
                    RequiredForOutcomes: SuccessOnly)),
                ("reasonCode", new AuditDetailField(
                    AuditDetailFormat.Code,
                    FailureOnly,
                    FailureOnly,
                    ValuesByOutcome((AuditOutcome.Failure, Codes(
                        "invalid_student",
                        "archived",
                        "not_enrolled",
                        "invalid_deadline",
                        "save_failed",
                        "storage_unavailable")))))),
            new[] { "assignmentId" }.ToFrozenSet(StringComparer.Ordinal))
        {
            RequiredResourceForOutcomes = SuccessOnly,
            ResourceIdFormat = AuditDetailFormat.Uuid
        },

        // ASN-04 (Team 15): a student starts an attempt. The resource is the new attempt (UUID), required on
        // Success. A refusal, including the attempt limit, is access.denied (asn04.forbidden, asn04.attempt_limit).
        new AuditEventSchema(
            AuditEventTypes.AssignmentAttemptStarted,
            Outcomes((AuditOutcome.Success, User), (AuditOutcome.Failure, User)),
            AuditPresence.Required,
            AuditPresence.Optional,
            AuditResourceTypes.Attempt,
            Fields(
                ("assignmentId", new AuditDetailField(AuditDetailFormat.Uuid)),
                ("reasonCode", new AuditDetailField(
                    AuditDetailFormat.Code,
                    FailureOnly,
                    FailureOnly,
                    ValuesByOutcome((AuditOutcome.Failure, Codes("not_available", "storage_unavailable")))))),
            new[] { "assignmentId" }.ToFrozenSet(StringComparer.Ordinal))
        {
            RequiredResourceForOutcomes = SuccessOnly,
            ResourceIdFormat = AuditDetailFormat.Uuid
        },

        new AuditEventSchema(
            AuditEventTypes.ResultsSensitiveAccessed,
            Outcomes((AuditOutcome.Success, User)),
            AuditPresence.Required,
            AuditPresence.Required,
            AuditResourceTypes.Attempt,
            Fields(
                ("grantId", new AuditDetailField(AuditDetailFormat.Uuid)),
                ("policyId", new AuditDetailField(AuditDetailFormat.PolicyId)),
                ("policyVersion", new AuditDetailField(AuditDetailFormat.PolicyVersion))),
            new[] { "grantId", "policyId", "policyVersion" }.ToFrozenSet(StringComparer.Ordinal))
        {
            ResourceIdFormat = AuditDetailFormat.Uuid
        },

        LaboratoryMutation(AuditEventTypes.LaboratoryCreated),
        LaboratoryMutation(AuditEventTypes.LaboratoryRenamed),

        // LAB-07 (Team 14): a translation saved for a draft revision. Written only after the translation is stored.
        // A refusal is access.denied (lab.localization.translate), so this type has no Denied outcome; validation
        // errors and conflicts change nothing and are not recorded. Never the translated text, only identifiers
        // and the language code.
        new AuditEventSchema(
            AuditEventTypes.LaboratoryTranslationAdded,
            Outcomes((AuditOutcome.Success, User)),
            AuditPresence.Required,
            AuditPresence.Required,
            AuditResourceTypes.Revision,
            Fields(
                ("laboratoryId", new AuditDetailField(AuditDetailFormat.Uuid)),
                ("language", new AuditDetailField(
                    AuditDetailFormat.Code,
                    AllowedValuesByOutcome: ValuesByOutcome((AuditOutcome.Success, Codes("en")))))),
            new[] { "laboratoryId", "language" }.ToFrozenSet(StringComparer.Ordinal))
        {
            ResourceIdFormat = AuditDetailFormat.Uuid
        },
        Revision(AuditEventTypes.RevisionSubmitted),
        Revision(AuditEventTypes.RevisionApproved),
        Revision(AuditEventTypes.RevisionReturned),
    }.ToFrozenDictionary(schema => schema.EventType, StringComparer.Ordinal);

    public static bool TryGet(string? eventType, [NotNullWhen(true)] out AuditEventSchema? schema)
    {
        schema = null;
        return eventType is not null && Schemas.TryGetValue(eventType, out schema);
    }

    private static AuditEventSchema CourseChange(string eventType, string resourceType, bool createsResource = false) =>
        new(eventType,
            PrivilegedChange,
            AuditPresence.Required,
            createsResource ? AuditPresence.Optional : AuditPresence.Required,
            resourceType,
            Fields(("reasonCode", ReasonCode)))
        {
            RequiredResourceForOutcomes = createsResource ? SuccessOnly : null,
            ResourceIdFormat = AuditDetailFormat.Uuid
        };

    private static AuditEventSchema GroupMemberChange(string eventType) =>
        CourseChange(eventType, AuditResourceTypes.Account) with
        {
            Details = Fields(
                ("groupId", new AuditDetailField(AuditDetailFormat.Uuid)),
                ("reasonCode", ReasonCode)),
            RequiredDetails = new[] { "groupId" }.ToFrozenSet(StringComparer.Ordinal)
        };

    private static AuditEventSchema LaboratoryMutation(string eventType) => new(
        eventType,
        Outcomes((AuditOutcome.Success, User), (AuditOutcome.Denied, UserOrAnonymous),
            (AuditOutcome.Failure, User)),
        AuditPresence.Optional,
        AuditPresence.Forbidden,
        null,
        Fields(
            ("laboratoryId", new AuditDetailField(AuditDetailFormat.Uuid,
                RequiredForOutcomes: new[] { AuditOutcome.Success }.ToFrozenSet())),
            ("reasonCode", new AuditDetailField(AuditDetailFormat.Code,
                new[] { AuditOutcome.Denied, AuditOutcome.Failure }.ToFrozenSet(),
                new[] { AuditOutcome.Denied, AuditOutcome.Failure }.ToFrozenSet(),
                ValuesByOutcome(
                    (AuditOutcome.Denied, Codes("unauthenticated", "access_denied")),
                    (AuditOutcome.Failure, Codes("invalid_title", "invalid_course", "not_found", "storage_failed")))))));

    private static AuditEventSchema Delegation(string eventType) => new(
        eventType,
        PrivilegedChange,
        AuditPresence.Required,
        AuditPresence.Required,
        AuditResourceTypes.Account,
        Fields(
            ("action", new AuditDetailField(AuditDetailFormat.ActionId)),
            ("delegationId", new AuditDetailField(AuditDetailFormat.Uuid)),
            ("reasonCode", ReasonCode)));

    private static AuditEventSchema Revision(string eventType) => new(eventType,
        Outcomes((AuditOutcome.Success, User)), AuditPresence.Required, AuditPresence.Required,
        AuditResourceTypes.Revision, Fields(
            ("authorId", new AuditDetailField(AuditDetailFormat.Uuid)),
            ("operationId", new AuditDetailField(AuditDetailFormat.Uuid)),
            ("contentHash", new AuditDetailField(AuditDetailFormat.Sha256)),
            ("laboratoryId", new AuditDetailField(AuditDetailFormat.Uuid)),
            ("revisionNumber", new AuditDetailField(AuditDetailFormat.RevisionNumber))),
        (eventType == AuditEventTypes.RevisionApproved
            ? new[] { "authorId", "operationId", "contentHash", "laboratoryId", "revisionNumber" }
            : new[] { "authorId", "operationId", "contentHash" }).ToFrozenSet(StringComparer.Ordinal));

    private static IReadOnlySet<AuditActorKind> Kinds(params AuditActorKind[] kinds) => kinds.ToFrozenSet();

    private static IReadOnlySet<string> Codes(params string[] values) =>
        values.ToFrozenSet(StringComparer.Ordinal);

    private static IReadOnlyDictionary<AuditOutcome, IReadOnlySet<string>> ValuesByOutcome(
        params (AuditOutcome Outcome, IReadOnlySet<string> Values)[] entries) =>
        entries.ToFrozenDictionary(entry => entry.Outcome, entry => entry.Values);

    private static IReadOnlyDictionary<AuditOutcome, IReadOnlySet<AuditActorKind>> Outcomes(
        params (AuditOutcome Outcome, IReadOnlySet<AuditActorKind> Actors)[] entries) =>
        entries.ToFrozenDictionary(entry => entry.Outcome, entry => entry.Actors);

    private static IReadOnlyDictionary<string, AuditDetailField> Fields(
        params (string Key, AuditDetailField Field)[] entries) =>
        entries.ToFrozenDictionary(entry => entry.Key, entry => entry.Field, StringComparer.Ordinal);
}
