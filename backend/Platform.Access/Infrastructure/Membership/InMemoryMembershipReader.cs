using Platform.Access.Domain.Enums;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Access.Infrastructure.Membership;

public sealed class InMemoryMembershipReader : IMembershipReader
{
    private readonly ConcurrentDictionary<(Guid AccountId, Guid CourseId), CourseMembership> memberships = new();

    public AccessResult Set(CourseMembership? membership)
    {
        if (membership is null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidInput, "A membership is required.");
        }


        var snapshot = membership with
        {
            DelegatedActions = membership.DelegatedActions is null
                ? new HashSet<string>(StringComparer.Ordinal).ToFrozenSet()
                : membership.DelegatedActions.ToFrozenSet(StringComparer.Ordinal)
        };
        memberships[(membership.AccountId, membership.CourseId)] = snapshot;
        return AccessResult.Success;
    }

    public bool Remove(Guid accountId, Guid courseId) =>
        memberships.TryRemove((accountId, courseId), out _);

    public ValueTask<CourseMembership?> GetAsync(
        Guid accountId,
        Guid courseId,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<CourseMembership?>(cancellationToken);
        }


        memberships.TryGetValue((accountId, courseId), out var membership);
        return ValueTask.FromResult(membership);
    }
}
