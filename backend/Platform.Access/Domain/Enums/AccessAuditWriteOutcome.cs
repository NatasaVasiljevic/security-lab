namespace Platform.Access.Domain.Enums;

public enum AccessAuditWriteOutcome
{
    Failed,
    Recorded,
    Skipped,
    InvalidSubjectId,
    Rejected,
    Unavailable
}
