using System.Collections.Frozen;
using System.Collections.ObjectModel;
using Platform.Access.Application.Services;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Domain.ValueObjects;

namespace Platform.Access.Application.Snapshots;

public sealed class EvaluationSnapshotLoader : IEvaluationSnapshotLoader
{
    private readonly IMembershipReader membershipReader;
    private readonly IElevatedGrantReader grantReader;
    private readonly ICourseStatusAttributeReader? courseStatusAttributeReader;
    private readonly IReadOnlyDictionary<string, IResourceAttributeResolver> resolvers;
    private readonly TimeProvider timeProvider;

    internal EvaluationSnapshotLoader(
        IMembershipReader membershipReader,
        IEnumerable<IResourceAttributeResolver> resolvers,
        IElevatedGrantReader grantReader,
        TimeProvider timeProvider,
        ICourseStatusAttributeReader? courseStatusAttributeReader)
    {
        this.membershipReader = membershipReader;
        this.grantReader = grantReader;
        this.courseStatusAttributeReader = courseStatusAttributeReader;
        this.timeProvider = timeProvider;
        var byType = new Dictionary<string, IResourceAttributeResolver>(StringComparer.Ordinal);
        this.resolvers = byType;

        foreach (var resolver in resolvers)
        {
            if (resolver is null || !ResourceType.IsValid(resolver.ResourceType))
            {
                Configuration = AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                    "Resource attribute resolver has a missing or invalid ResourceType.");
                return;
            }

            if (!byType.TryAdd(resolver.ResourceType, resolver))
            {
                Configuration = AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                    $"More than one resource attribute resolver is registered for '{resolver.ResourceType}'.");
                return;
            }
        }

        Configuration = AccessResult.Success;
    }

    internal AccessResult Configuration { get; }

    public static AccessResult<EvaluationSnapshotLoader> Create(
        IMembershipReader? membershipReader,
        IEnumerable<IResourceAttributeResolver>? resolvers,
        IElevatedGrantReader? grantReader,
        TimeProvider? timeProvider,
        ICourseStatusAttributeReader? courseStatusAttributeReader = null)
    {
        if (membershipReader is null || resolvers is null || grantReader is null || timeProvider is null)
        {
            return AccessResult<EvaluationSnapshotLoader>.Failure(AccessErrorCode.InvalidConfiguration,
                "Snapshot loader requires membership, resource and grant sources and a clock.");
        }

        var loader = new EvaluationSnapshotLoader(membershipReader, resolvers, grantReader, timeProvider, courseStatusAttributeReader);
        return loader.Configuration.Error is { } error
            ? AccessResult<EvaluationSnapshotLoader>.Failure(error)
            : AccessResult<EvaluationSnapshotLoader>.Success(loader);
    }

    public async ValueTask<AccessResult<EvaluationSnapshot>> LoadAsync(
        AccessRequest request, CancellationToken cancellationToken)
    {
        if (Configuration.Error is { } error)
        {
            return AccessResult<EvaluationSnapshot>.Failure(error);
        }

        if (request?.Subject is not { } subject)
        {
            return AccessResult<EvaluationSnapshot>.Failure(AccessErrorCode.InvalidInput,
                "A snapshot requires an authenticated subject.");
        }

        
        var result = await AccessOperation.RunAsync(
            token => LoadCoreAsync(request, subject, token), Timeout.InfiniteTimeSpan, cancellationToken)
            .ConfigureAwait(false);
        return result.Error is { } operationError
            ? AccessResult<EvaluationSnapshot>.Failure(operationError)
            : result.Value!;
    }

    private async ValueTask<AccessResult<EvaluationSnapshot>> LoadCoreAsync(
        AccessRequest request, SubjectRef subject, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var accountId = ParseAccountId(subject.Id);
        var resourceTask = ResolveResourceAsync(request.Resource, subject, request.Action, cancellationToken);
        var grantsTask = LoadGrantsAsync(accountId, request.Action, cancellationToken);

        
        await Task.WhenAll(resourceTask, grantsTask).ConfigureAwait(false);
        var resource = await resourceTask.ConfigureAwait(false);
        if (resource.Error is { } resourceError)
        {
            return AccessResult<EvaluationSnapshot>.Failure(resourceError);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return AccessResult<EvaluationSnapshot>.Failure(AccessErrorCode.Cancelled, "Snapshot loading was cancelled.");
        }

        var grants = await grantsTask.ConfigureAwait(false);
        var membership = await LoadMembershipAsync(accountId, resource.Value, cancellationToken).ConfigureAwait(false);
        return membership.Error is { } membershipError
            ? AccessResult<EvaluationSnapshot>.Failure(membershipError)
            : AccessResult<EvaluationSnapshot>.Success(
                new EvaluationSnapshot(subject, membership.Value, resource.Value, grants, now));
    }

    private async Task<AccessResult<ResourceDescriptor>> ResolveResourceAsync(
        ResourceRef? resource,
        SubjectRef subject,
        string action,
        CancellationToken cancellationToken)
    {
        if (resource?.Type is null || !resolvers.TryGetValue(resource.Type, out var resolver))
        {
            return AccessResult<ResourceDescriptor>.Success(null);
        }

        var descriptor = await resolver.ResolveAsync(resource, subject, cancellationToken).ConfigureAwait(false);
        if (descriptor is null)
        {
            return AccessResult<ResourceDescriptor>.Success(null);
        }

        if (!string.Equals(descriptor.Type, resource.Type, StringComparison.Ordinal) ||
            !string.Equals(descriptor.Id, resource.Id, StringComparison.Ordinal))
        {
            return AccessResult<ResourceDescriptor>.Failure(AccessErrorCode.DependencyFailure,
                "Resolver returned a descriptor for a different resource.");
        }

        if (courseStatusAttributeReader is not null &&
            (action == AccessActions.AttemptCreate.Id || action == AccessActions.AssignmentManage.Id))
        {
            var status = descriptor.CourseId is { } courseId && courseId != Guid.Empty
                ? await courseStatusAttributeReader.GetStatusAttributeAsync(courseId, cancellationToken)
                    .ConfigureAwait(false)
                : AttributeValue.Missing;

            var attributes = new Dictionary<string, AttributeValue>(StringComparer.Ordinal);
            if (descriptor.Attributes is not null)
            {
                foreach (var attribute in descriptor.Attributes)
                {
                    attributes[attribute.Key] = attribute.Value;
                }
            }

            attributes[ResourceAttributeKeys.CourseStatus] = status;
            descriptor = descriptor with { Attributes = new ReadOnlyDictionary<string, AttributeValue>(attributes) };
        }

        return AccessResult<ResourceDescriptor>.Success(Freeze(descriptor));
    }

    private async Task<IReadOnlyList<ElevatedGrant>> LoadGrantsAsync(
        Guid? accountId,
        string action,
        CancellationToken cancellationToken)
    {
        if (accountId is not { } holderId || string.IsNullOrEmpty(action))
        {
            return Array.Empty<ElevatedGrant>();
        }

        var loaded = await grantReader.GetForHolderAsync(holderId, action, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return Array.Empty<ElevatedGrant>();
        }

        return Array.AsReadOnly(
            loaded
                .Where(grant => grant is not null &&
                                grant.HolderId == holderId &&
                                string.Equals(grant.Action, action, StringComparison.Ordinal))
                .ToArray());
    }

    private async Task<AccessResult<CourseMembership>> LoadMembershipAsync(
        Guid? accountId,
        ResourceDescriptor? resource,
        CancellationToken cancellationToken)
    {
        if (accountId is not { } holderId || resource?.CourseId is not { } courseId || courseId == Guid.Empty)
        {
            return AccessResult<CourseMembership>.Success(null);
        }

        var membership = await membershipReader.GetAsync(holderId, courseId, cancellationToken).ConfigureAwait(false);

        if (membership is not null && (membership.AccountId != holderId || membership.CourseId != courseId))
        {
            return AccessResult<CourseMembership>.Failure(AccessErrorCode.DependencyFailure,
                "Membership reader returned a membership for a different account or course.");
        }

        if (membership is null)
        {
            return AccessResult<CourseMembership>.Success(null);
        }

        return AccessResult<CourseMembership>.Success(membership with
        {
            DelegatedActions = membership.DelegatedActions is null
                ? Array.Empty<string>().ToFrozenSet(StringComparer.Ordinal)
                : membership.DelegatedActions.ToFrozenSet(StringComparer.Ordinal)
        });
    }

    private static ResourceDescriptor Freeze(ResourceDescriptor descriptor)
    {
        var copy = new Dictionary<string, AttributeValue>(StringComparer.Ordinal);
        if (descriptor.Attributes is not null)
        {
            foreach (var attribute in descriptor.Attributes)
            {
                copy[attribute.Key] = attribute.Value;
            }
        }

        return descriptor with { Attributes = new ReadOnlyDictionary<string, AttributeValue>(copy) };
    }

    private static Guid? ParseAccountId(string? subjectId) =>
        Guid.TryParseExact(subjectId, "D", out var id) && id != Guid.Empty ? id : null;
}
