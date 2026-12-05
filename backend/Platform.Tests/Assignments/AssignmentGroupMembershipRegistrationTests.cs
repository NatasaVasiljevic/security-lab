// ASN-05 TIM 13
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Platform.Api.Modules.Assignments;
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Infrastructure;
using Team21.Acc.Api.Groups;
using Team21.Acc.Core.Groups;

namespace Platform.Tests.Assignments;

// Which IGroupMembership AddAssignments registers, and that the ACC-06 adapter registered outside
// Development decides visibility. ACC-06's reader is faked; no database is used.
[TestFixture]
public sealed class AssignmentGroupMembershipRegistrationTests
{
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid GroupA = Guid.NewGuid();
    private static readonly Guid GroupB = Guid.NewGuid();
    private static readonly Guid StudentA = Guid.NewGuid();
    private static readonly Guid StudentB = Guid.NewGuid();

    [TestCase("Production")]
    [TestCase("Staging")]
    public void AddAssignments_OutsideDevelopment_RegistersScopedAcc06Adapter(string environment)
    {
        var services = new ServiceCollection().AddAssignments(new FakeEnvironment(environment));

        var membership = services.Single(d => d.ServiceType == typeof(IGroupMembership));

        Assert.That(membership.ImplementationType, Is.EqualTo(typeof(AssignmentGroupMembershipAdapter)));
        Assert.That(membership.Lifetime, Is.EqualTo(ServiceLifetime.Scoped));
    }

    [Test]
    public void AddAssignments_InDevelopment_KeepsInMemoryMembership()
    {
        var services = new ServiceCollection().AddAssignments(new FakeEnvironment("Development"));
        using var provider = services.BuildServiceProvider();

        Assert.That(provider.GetRequiredService<IGroupMembership>(), Is.InstanceOf<InMemoryGroupMembership>());
    }

    [Test]
    public async Task OutsideDevelopment_GroupMemberSeesAssignment_AndAnotherGroupDoesNot()
    {
        var reader = new FakeReader((StudentA, GroupA), (StudentB, GroupB));
        using var provider = Compose(reader);
        using var scope = provider.CreateScope();
        var membership = scope.ServiceProvider.GetRequiredService<IGroupMembership>();

        Assert.That(await IsVisibleAsync(membership, StudentA), Is.True);
        Assert.That(await IsVisibleAsync(membership, StudentB), Is.False);
    }

    [Test]
    public async Task OutsideDevelopment_WhenReaderFails_AssignmentStaysHidden()
    {
        using var provider = Compose(new FakeReader((StudentA, GroupA)) { Fails = true });
        using var scope = provider.CreateScope();
        var membership = scope.ServiceProvider.GetRequiredService<IGroupMembership>();

        Assert.That(await IsVisibleAsync(membership, StudentA), Is.False);
    }

    private static ServiceProvider Compose(IGroupMembershipReader reader)
    {
        var services = new ServiceCollection().AddAssignments(new FakeEnvironment("Production"));
        services.AddScoped(_ => reader);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static async Task<bool> IsVisibleAsync(IGroupMembership membership, Guid studentId)
    {
        var assignment = new Assignment(
            Guid.NewGuid(), Course.ToString("D"), "revision-1", null,
            new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), 1,
            AssignmentScope.Group, groupId: GroupA.ToString("D"));
        var repository = new InMemoryAssignmentRepository();
        await repository.AddAsync(assignment);

        var service = new AssignmentLookupService(repository, new EveryoneEnrolled(), membership, new SilentLog());

        return await service.GetVisibleByIdAsync(assignment.Id, studentId.ToString("D")) is not null;
    }

    private sealed class FakeReader(params (Guid Student, Guid Group)[] members) : IGroupMembershipReader
    {
        public bool Fails { get; init; }

        public Task<IReadOnlyList<GroupMembership>> GroupsOfAsync(
            Guid accountId,
            Guid courseId,
            CancellationToken ct = default)
        {
            if (Fails)
            {
                return Task.FromException<IReadOnlyList<GroupMembership>>(
                    new InvalidOperationException("group store unavailable"));
            }

            return Task.FromResult<IReadOnlyList<GroupMembership>>(members
                .Where(m => m.Student == accountId && courseId == Course)
                .Select(m => new GroupMembership(m.Group, "group", Course, DateTime.UtcNow))
                .ToList());
        }
    }

    private sealed class EveryoneEnrolled : ICourseEnrollmentCheck
    {
        public ValueTask<bool> IsActiveStudentAsync(
            string studentId,
            string courseId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    }

    private sealed class SilentLog : IAssignmentVisibilityLog
    {
        public ValueTask RecordHiddenAsync(
            string studentId,
            Guid assignmentId,
            string reasonCode,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Platform.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
