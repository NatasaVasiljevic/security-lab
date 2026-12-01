using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Models;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;

namespace Platform.Api.Modules.Access.Integration;

public sealed class Team21CourseStatusAttributeReader(IServiceScopeFactory scopes)
    : ICourseStatusAttributeReader
{
    public async ValueTask<AttributeValue> GetStatusAttributeAsync(
        Guid courseId,
        CancellationToken cancellationToken = default)
    {
        if (courseId == Guid.Empty)
        {
            return AttributeValue.Missing;
        }

        await using var scope = scopes.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ICourseStateReader>();
        var state = await reader.GetStateAsync(courseId, cancellationToken).ConfigureAwait(false);

        return state switch
        {
            CourseState.Active => AttributeValue.Of(ResourceAttributeKeys.CourseStatuses.Active),
            CourseState.Archived => AttributeValue.Of(ResourceAttributeKeys.CourseStatuses.Archived),
            _ => AttributeValue.Missing
        };
    }
}
