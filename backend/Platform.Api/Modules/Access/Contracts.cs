namespace Platform.Api.Modules.Access;

public enum PortStatus { Ok, NotFound, Unavailable }
public sealed record PortResult<T>(PortStatus Status, T? Value) where T : class
{
    public static PortResult<T> Found(T value) => new(PortStatus.Ok, value);
    public static PortResult<T> Missing() => new(PortStatus.NotFound, null);
    public static PortResult<T> Offline() => new(PortStatus.Unavailable, null);
}
public enum CourseRole { Student, Teacher, Assistant }
public enum AttemptState { InProgress = 0, Submitted = 1, Completed = 2, AwaitingManualReview = 3 }
public enum WriteStatus { Updated, Conflict, Denied, Unavailable }
public sealed record AccountSnapshot(Guid Id, bool IsActive);
public sealed record MembershipSnapshot(Guid AccountId, Guid CourseId, CourseRole Role, bool IsActive);
public sealed record AttemptSnapshot(Guid Id, Guid OwnerId, Guid CourseId, AttemptState State, int Version);
public sealed record AttemptView(Guid Id, string Answer, int Version);
public sealed record UpdateDraftRequest(string? Answer, int ExpectedVersion);
public sealed record OperationResult(int Status, object? Value = null);
public sealed record WriteResult(WriteStatus Status, AttemptView? Value = null, Guid? AuditEventId = null);
public sealed record SecurityEvent(DateTimeOffset Timestamp, string CorrelationId, Guid? ActorId,
    string Action, Guid TargetId, Guid? CourseId, string Outcome, string Reason,
    string PolicyVersion, int? VersionBefore = null, int? VersionAfter = null);

// The account, membership and attempt modules own these records. I/O ports
// expose explicit failure results and have one asynchronous contract.
public interface IAccountReader
{
    ValueTask<PortResult<AccountSnapshot>> FindAccountAsync(Guid id, CancellationToken ct = default);
}
public interface IMembershipReader
{
    ValueTask<PortResult<MembershipSnapshot>> FindMembershipAsync(Guid actorId, Guid courseId, CancellationToken ct = default);
}
public interface IAttemptStore
{
    ValueTask<PortResult<AttemptSnapshot>> FindAttemptAsync(Guid id, CancellationToken ct = default);
    ValueTask<PortResult<AttemptView>> ReadAnswerAsync(AttemptSnapshot snapshot, CancellationToken ct = default);
    ValueTask<WriteResult> UpdateDraftAuthorizedAsync(AttemptSnapshot snapshot, int expectedVersion, string answer,
        Guid actor, string correlation, CancellationToken ct = default);
}
public enum AuditWriteStatus { Unavailable, Recorded, DoesNotMatchMutation }
public interface ISecurityAudit
{
    ValueTask<AuditWriteStatus> WriteAsync(SecurityEvent entry, CancellationToken ct = default);
}
