using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.LabVisibility.Infrastructure.Membership;
using AccessRole = Platform.Access.Domain.Enums.CourseRole;
using LabRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.Tests.LabVisibility;

[TestFixture]
public class AccCourseMembershipTests
{
    private static readonly Guid CourseId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    [TestCase(AccessRole.Teacher, LabRole.Teacher)]
    [TestCase(AccessRole.Student, LabRole.Student)]
    public async Task ActiveMember_GetsCorrectRole(AccessRole role, LabRole expected)
    {
        var membership = CreateMembership(role);

        var result = await GetRoleAsync(membership);

        Assert.That(result, Is.EqualTo(expected));
    }

    [TestCase(MembershipStatus.Left)]
    [TestCase(MembershipStatus.Suspended)]
    [TestCase(MembershipStatus.Unknown)]
    public async Task InactiveMember_IsDenied(MembershipStatus status)
    {
        var membership = CreateMembership(AccessRole.Teacher, status);

        var result = await GetRoleAsync(membership);

        Assert.That(result, Is.EqualTo(LabRole.None));
    }

    [Test]
    public async Task UnknownMember_IsDenied()
    {
        var result = await GetRoleAsync(null);

        Assert.That(result, Is.EqualTo(LabRole.None));
    }

    [Test]
    public async Task WrongCourse_IsDenied()
    {
        var membership = CreateMembership(AccessRole.Teacher) with
        {
            CourseId = Guid.NewGuid()
        };

        var result = await GetRoleAsync(membership);

        Assert.That(result, Is.EqualTo(LabRole.None));
    }

    [Test]
    public async Task WrongUser_IsDenied()
    {
        var membership = CreateMembership(AccessRole.Teacher) with
        {
            AccountId = Guid.NewGuid()
        };

        var result = await GetRoleAsync(membership);

        Assert.That(result, Is.EqualTo(LabRole.None));
    }

    [Test]
    public async Task Assistant_IsNotTreatedAsTeacher()
    {
        var result = await GetRoleAsync(CreateMembership(AccessRole.Assistant));

        Assert.That(result, Is.EqualTo(LabRole.None));
    }

    [Test]
    public async Task AccFailure_IsDenied()
    {
        var result = await GetRoleAsync(null, fail: true);

        Assert.That(result, Is.EqualTo(LabRole.None));
    }

    private static CourseMembership CreateMembership(AccessRole role, MembershipStatus status = MembershipStatus.Active) =>
        new(UserId, CourseId, role, status, new HashSet<string>());

    private static async Task<LabRole> GetRoleAsync(CourseMembership? membership, bool fail = false)
    {
        var services = new ServiceCollection();

        services.AddScoped<IMembershipReader>(_ => new FakeReader(membership, fail));

        services.AddSingleton<AccCourseMembership>();

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

        return await provider.GetRequiredService<AccCourseMembership>().GetRoleAsync(CourseId, UserId);
    }

    private sealed class FakeReader(CourseMembership? membership, bool fail) : IMembershipReader
    {
        public ValueTask<CourseMembership?> GetAsync(Guid accountId, Guid courseId, CancellationToken cancellationToken = default)
        {
            if (fail)
                throw new InvalidOperationException("ACC unavailable");

            return ValueTask.FromResult(membership);
        }
    }
}
