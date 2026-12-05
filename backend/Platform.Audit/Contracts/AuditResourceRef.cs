namespace Platform.Audit.Contracts;

/// <param name="Type">One of <see cref="AuditResourceTypes"/>.</param>
/// <param name="Id">
/// At most 64 characters: ASCII letters, digits, '-' and '_'. For <see cref="AuditResourceTypes.Attempt"/>,
/// it must be a non-empty UUID and is accepted only for <see cref="AuditEventTypes.ResultsSensitiveAccessed"/>
/// and <see cref="AuditEventTypes.AssignmentAttemptStarted"/> (ASN-04, Team 15).
/// </param>
public sealed record AuditResourceRef(string Type, string Id);

public static class AuditResourceTypes
{
    public const string Account = "Account";
    public const string Course = "Course";
    public const string Group = "Group";
    public const string Delegation = "Delegation";
    public const string Revision = "Revision";
    public const string Attempt = "Attempt";
}
