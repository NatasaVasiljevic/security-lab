using Platform.Api.Modules.Laboratories.Domain;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.Api.Modules.Laboratories.Application;

public sealed class LaboratoryReadAccess(ICourseMembership membership, ILabPublicContentReader publicContent)
{
    public async ValueTask<(bool Allowed, LabPublicContent? PublishedContent)> CheckAsync(
        Laboratory laboratory, Guid callerId, CancellationToken cancellationToken)
    {
        if (laboratory.CourseId == Guid.Empty)
            return (false, null);

        CourseRole role = await membership.GetRoleAsync(laboratory.CourseId, callerId, cancellationToken);
        LabPublicContent? published = role == CourseRole.Student && laboratory.Status != LabStatus.Archived
            ? await ReadPublishedContentAsync(laboratory, cancellationToken)
            : null;
        LabOpenDecision decision = LabOpenPolicy.DecideOpen(laboratory.CourseId, role,
            isCreator: laboratory.CreatedBy == callerId, isPublished: published is not null);
        return (decision.Allowed, published);
    }

    private async ValueTask<LabPublicContent?> ReadPublishedContentAsync(
        Laboratory laboratory, CancellationToken cancellationToken)
    {
        LabPublicContent? content = await publicContent.GetAsync(laboratory.Id, cancellationToken);
        return content is { State: LabVisibilityState.Published }
            && content.LabId == laboratory.Id
            && content.CourseId == laboratory.CourseId
            ? content
            : null;
    }
}
