using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Models;

namespace Platform.Access.Infrastructure.Development;

internal sealed class DevelopmentAssignmentAttributeResolver(IResourceAttributeResolver source)
    : IResourceAttributeResolver
{
    public string ResourceType => source.ResourceType;

    public ValueTask<ResourceDescriptor?> ResolveAsync(ResourceRef resource, CancellationToken cancellationToken) =>
        ResolveForStudentAsync(resource, null, cancellationToken);

    public ValueTask<ResourceDescriptor?> ResolveAsync(
        ResourceRef resource, SubjectRef subject, CancellationToken cancellationToken) =>
        ResolveForStudentAsync(resource, subject, cancellationToken);

    private async ValueTask<ResourceDescriptor?> ResolveForStudentAsync(
        ResourceRef resource, SubjectRef? subject, CancellationToken cancellationToken)
    {
        var assignment = await source.ResolveAsync(resource, cancellationToken);
        if (assignment is null)
        {
            return null;
        }

        var isAssignedStudent = Guid.TryParseExact(subject?.Id, "D", out var studentId) &&
            assignment.OwnerId == studentId;
        var extendedDueAt = isAssignedStudent ? AccessDevelopmentSeed.GetIndividualDueAt(assignment) : null;
        if (isAssignedStudent && extendedDueAt is null)
        {
            return assignment;
        }

        var attributes = new Dictionary<string, AttributeValue>(assignment.Attributes, StringComparer.Ordinal);
        if (!isAssignedStudent)
        {
            attributes.Remove(ResourceAttributeKeys.AttemptsUsed);
        }
        else if (extendedDueAt is { } dueAt)
        {
            attributes[ResourceAttributeKeys.DueAtUtc] = AttributeValue.Of(dueAt);
        }

        return assignment with { Attributes = attributes.ToFrozenDictionary(StringComparer.Ordinal) };
    }
}
