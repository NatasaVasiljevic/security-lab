using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Api.Modules.Team21.Integration;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using AccessMembership = Platform.Access.Domain.Models.CourseMembership;
using MembershipStatus = Platform.Access.Domain.Enums.MembershipStatus;

namespace Platform.Tests.Team21;

public class Team21CourseMembershipReaderTests
{
    private static readonly Guid AccountId = Guid.NewGuid();
    private static readonly Guid CourseId = Guid.NewGuid();

    [TestCase(AccessCourseRole.Student, CourseRole.Student)]
    [TestCase(AccessCourseRole.Assistant, CourseRole.Assistant)]
    [TestCase(AccessCourseRole.Teacher, CourseRole.Teacher)]
    public async Task FindAsync_MapsActiveRolesWithoutGrantingReview(AccessCourseRole role, CourseRole expected)
    {
        using var cancellation = new CancellationTokenSource();
        var source = new TestMembershipReader((accountId, courseId, ct) =>
        {
            Assert.That(accountId, Is.EqualTo(AccountId));
            Assert.That(courseId, Is.EqualTo(CourseId));
            Assert.That(ct, Is.EqualTo(cancellation.Token));
            return ValueTask.FromResult<AccessMembership?>(Membership(role: role));
        });

        var result = await CreateReader(source).FindAsync(AccountId, CourseId, cancellation.Token);

        Assert.That(result, Is.EqualTo(new CourseMembership(CourseId, expected, Active: true, CanReview: false)));
    }

    [TestCase(MembershipStatus.Left)]
    [TestCase(MembershipStatus.Suspended)]
    [TestCase(MembershipStatus.Unknown)]
    public async Task FindAsync_MembershipIsNotActive_ReturnsNoMembership(MembershipStatus status)
    {
        var result = await ReadAsync(Membership(status: status));

        Assert.That(result, Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FindAsync_MembershipHasDifferentIds_ReturnsNoMembership(bool differentAccount)
    {
        var membership = differentAccount
            ? Membership() with { AccountId = Guid.NewGuid() }
            : Membership() with { CourseId = Guid.NewGuid() };

        Assert.That(await ReadAsync(membership), Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FindAsync_EmptyId_SkipsSource(bool emptyAccount)
    {
        var source = new TestMembershipReader((_, _, _) => ValueTask.FromResult<AccessMembership?>(Membership()));
        var result = await CreateReader(source).FindAsync(
            emptyAccount ? Guid.Empty : AccountId, emptyAccount ? CourseId : Guid.Empty);

        Assert.That(result, Is.Null);
        Assert.That(source.Calls, Is.Zero);
    }

    [Test]
    public async Task FindAsync_MissingOrUnknownRole_ReturnsNoMembership()
    {
        Assert.That(await ReadAsync(null), Is.Null);
        Assert.That(await ReadAsync(Membership(role: AccessCourseRole.Unknown)), Is.Null);
    }

    [Test]
    public async Task FindAsync_SourceUnavailable_ReturnsNoMembership()
    {
        var source = new TestMembershipReader((_, _, _) =>
            ValueTask.FromException<AccessMembership?>(new InvalidOperationException("Test source unavailable.")));

        Assert.That(await CreateReader(source).FindAsync(AccountId, CourseId), Is.Null);
    }

    [Test]
    public void FindAsync_AlreadyCanceled_SkipsSource()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var source = new TestMembershipReader((_, _, _) => ValueTask.FromResult<AccessMembership?>(Membership()));

        var result = CreateReader(source).FindAsync(AccountId, CourseId, cancellation.Token);

        Assert.That(result.IsCanceled, Is.True);
        Assert.That(source.Calls, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FindAsync_CanceledDuringLookup_PreservesCancellation(bool sourceReturnsMembership)
    {
        using var cancellation = new CancellationTokenSource();
        var source = new TestMembershipReader((_, _, ct) =>
        {
            cancellation.Cancel();
            return sourceReturnsMembership
                ? ValueTask.FromResult<AccessMembership?>(Membership())
                : ValueTask.FromCanceled<AccessMembership?>(ct);
        });

        var result = CreateReader(source).FindAsync(AccountId, CourseId, cancellation.Token);
        await Task.WhenAny(result);

        Assert.That(result.IsCanceled, Is.True);
    }

    [TestCase("Production")]
    [TestCase("Testing")]
    public async Task Host_UsesSharedMembershipSource(string environment)
    {
        var source = new TestMembershipReader((_, _, _) => ValueTask.FromResult<AccessMembership?>(Membership()));
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<IMembershipReader>(source)));
        });

        await using var scope = factory.Services.CreateAsyncScope();
        await using var otherScope = factory.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ICourseMembershipReader>();
        var result = await reader.FindAsync(AccountId, CourseId);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader, Is.TypeOf<Team21CourseMembershipReader>());
            Assert.That(scope.ServiceProvider.GetServices<ICourseMembershipReader>(), Is.EqualTo(new[] { reader }));
            Assert.That(otherScope.ServiceProvider.GetRequiredService<ICourseMembershipReader>(), Is.Not.SameAs(reader));
            Assert.That(result, Is.EqualTo(new CourseMembership(CourseId, CourseRole.Teacher, Active: true, CanReview: false)));
            Assert.That(source.Calls, Is.EqualTo(1));
        }
    }

    private static Team21CourseMembershipReader CreateReader(IMembershipReader source) =>
        new(source, NullLogger<Team21CourseMembershipReader>.Instance);

    private static Task<CourseMembership?> ReadAsync(AccessMembership? membership) =>
        CreateReader(new TestMembershipReader((_, _, _) => ValueTask.FromResult(membership))).FindAsync(AccountId, CourseId);

    private static AccessMembership Membership(
        AccessCourseRole role = AccessCourseRole.Teacher,
        MembershipStatus status = MembershipStatus.Active) =>
        new(AccountId, CourseId, role, status, new HashSet<string> { "attempt.review" });

    private sealed class TestMembershipReader(
        Func<Guid, Guid, CancellationToken, ValueTask<AccessMembership?>> read) : IMembershipReader
    {
        public int Calls { get; private set; }

        public ValueTask<AccessMembership?> GetAsync(Guid accountId, Guid courseId, CancellationToken cancellationToken)
        {
            Calls++;
            return read(accountId, courseId, cancellationToken);
        }
    }
}
