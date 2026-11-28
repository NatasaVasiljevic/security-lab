using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.LabVisibility.Contracts;
using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using LabCourseRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.LabVisibility.Infrastructure.Membership;

public sealed class AccCourseMembership(IServiceScopeFactory scopeFactory) : ICourseMembership
{
    public async ValueTask<LabCourseRole> GetRoleAsync(Guid courseId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (courseId == Guid.Empty || userId == Guid.Empty)
            return LabCourseRole.None;

        try
        {
            // ACC reader može biti scoped, a politike pristupa su singleton.
            await using var scope = scopeFactory.CreateAsyncScope();

            var reader = scope.ServiceProvider.GetRequiredService<IMembershipReader>();

            var membership = await reader.GetAsync(userId, courseId, cancellationToken);

            if (membership is null || membership.AccountId != userId || membership.CourseId != courseId || membership.Status != MembershipStatus.Active)
            {
                return LabCourseRole.None;
            }

            return membership.Role switch
            {
                AccessCourseRole.Student => LabCourseRole.Student,
                AccessCourseRole.Teacher => LabCourseRole.Teacher,
                _ => LabCourseRole.None
            };
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Ispad ACC modula nikada ne daje pristup.
            return LabCourseRole.None;
        }
    }
}
