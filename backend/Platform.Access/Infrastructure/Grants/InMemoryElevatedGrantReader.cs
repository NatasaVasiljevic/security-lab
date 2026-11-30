using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Access.Domain.Enums;

namespace Platform.Access.Infrastructure.Grants;

public sealed class InMemoryElevatedGrantReader : IElevatedGrantReader
{
    private readonly ElevatedGrant[] grants;

    private InMemoryElevatedGrantReader(IEnumerable<ElevatedGrant> grants) =>
        this.grants = grants.Where(grant => grant is not null).ToArray();

    public static AccessResult<InMemoryElevatedGrantReader> Create(IEnumerable<ElevatedGrant>? grants) =>
        grants is null
            ? AccessResult<InMemoryElevatedGrantReader>.Failure(AccessErrorCode.InvalidInput, "A grant collection is required.")
            : AccessResult<InMemoryElevatedGrantReader>.Success(new InMemoryElevatedGrantReader(grants));

    public ValueTask<IReadOnlyList<ElevatedGrant>> GetForHolderAsync(
        Guid holderId,
        string action,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ElevatedGrant> matching = grants
            .Where(grant => grant.HolderId == holderId
                && string.Equals(grant.Action, action, StringComparison.Ordinal))
            .ToArray();

        return ValueTask.FromResult(matching);
    }
}
