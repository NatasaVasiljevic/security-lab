using Platform.Membership.Domain;

namespace Team21.Acc.Tests.Support;

internal static class MembershipTestData
{
    public static CourseMember Enroll(Guid courseId, Guid accountId, MemberRole role, Guid actorId, DateTimeOffset now)
    {
        var result = CourseMember.Enroll(courseId, accountId, role, actorId, now);
        Assert.That(result.IsSuccess, Is.True, $"Could not create fixture membership: {result.Error}.");
        return result.Value!;
    }
}
