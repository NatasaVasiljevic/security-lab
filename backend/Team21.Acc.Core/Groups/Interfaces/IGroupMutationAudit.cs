using System.Data.Common;
using Team21.Acc.Core.Common;

namespace Team21.Acc.Core.Groups.Interfaces;

/// <summary>
/// Records successful group mutations in the caller's transaction.
/// The caller owns the transaction and confirms the mutation only after commit.
/// </summary>
public interface IGroupMutationAudit
{
    ValueTask<Result> RecordGroupCreatedAsync(
        Guid actorId, Guid courseId, Guid groupId,
        DbTransaction transaction, CancellationToken ct = default);

    ValueTask<Result> RecordMemberAddedAsync(
        Guid actorId, Guid courseId, Guid groupId, Guid memberAccountId,
        DbTransaction transaction, CancellationToken ct = default);

    ValueTask<Result> RecordMemberRemovedAsync(
        Guid actorId, Guid courseId, Guid groupId, Guid memberAccountId,
        DbTransaction transaction, CancellationToken ct = default);
}
