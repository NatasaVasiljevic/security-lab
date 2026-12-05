using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Access.Infrastructure.Grants;

public sealed class ActionScopedElevatedGrantReader(IElevatedGrantReader inner, IEnumerable<string>? grantActions)
    : IElevatedGrantReader
{
    private readonly FrozenSet<string> grantActions =
        (grantActions ?? []).Where(action => action is not null).ToFrozenSet(StringComparer.Ordinal);

    public ValueTask<IReadOnlyList<ElevatedGrant>> GetForHolderAsync(
        Guid holderId,
        string action,
        CancellationToken cancellationToken) =>
        action is not null && grantActions.Contains(action)
            ? inner.GetForHolderAsync(holderId, action, cancellationToken)
            : ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>([]);
}
