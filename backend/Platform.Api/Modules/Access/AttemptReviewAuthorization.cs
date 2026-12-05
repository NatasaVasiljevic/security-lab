using System.Runtime.CompilerServices;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access;

public sealed class AttemptReviewAuthorization
{
    // A new server-created ResourceRef identifies this decision by reference, not by attempt ID.
    private readonly ConditionalWeakTable<ResourceRef, Resolution> pending = new();

    internal async ValueTask<(AccessDecision? Decision, AttemptSnapshot? Snapshot)> AuthorizeAsync(
        IAccessDecision access, AccessRequest request, CancellationToken ct)
    {
        if (request.Action != AccessActions.AttemptReadCourse.Id || request.Resource is not { } resource)
            return (null, null);

        var resolution = new Resolution();
        pending.Add(resource, resolution);
        try
        {
            var decision = await access.DecideAsync(request, ct);
            return (decision, decision?.Outcome == AccessOutcome.Allow ? resolution.GetSnapshot() : null);
        }
        finally
        {
            pending.Remove(resource);
        }
    }

    internal void Record(ResourceRef resource, AttemptSnapshot? snapshot)
    {
        if (pending.TryGetValue(resource, out var resolution))
            resolution.Record(snapshot);
    }

    private sealed class Resolution
    {
        private readonly object gate = new();
        private bool resolved;
        private AttemptSnapshot? snapshot;

        internal void Record(AttemptSnapshot? value)
        {
            lock (gate)
            {
                // Missing or multiple contextual resolutions cannot serve as proof of approval.
                snapshot = resolved ? null : value;
                resolved = true;
            }
        }

        internal AttemptSnapshot? GetSnapshot()
        {
            lock (gate)
                return snapshot;
        }
    }
}
