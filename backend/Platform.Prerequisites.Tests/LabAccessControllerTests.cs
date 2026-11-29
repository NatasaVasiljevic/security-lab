using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Platform.Access.Domain.Models;
using Platform.Api.Controllers;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Models.Identity;
using Platform.Api.Enums.Identity;
using Platform.Api.Services.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces;
using Platform.Identity.Models;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class LabAccessControllerTests
{
    private static readonly Guid LabId = Guid.NewGuid();
    private static readonly Guid CourseId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid MissingLabId = Guid.NewGuid();

    [Test]
    public async Task Get_UnauthenticatedUser_Returns401()
    {
        var controller = CreateController(null, null, Lab(LabVisibilityState.Published), CourseRole.Student, Unlocked());

        var result = await controller.Get(LabId, CancellationToken.None);

        Assert.That(result, Is.TypeOf<UnauthorizedResult>());
    }

    [Test]
    public async Task Get_ArchivedAccount_Returns401()
    {
        var controller = CreateController(
            ActiveIdentity(),
            AccountStatus.Archived,
            Lab(LabVisibilityState.Published),
            CourseRole.Student,
            Unlocked());

        var result = await controller.Get(LabId, CancellationToken.None);

        Assert.That(result, Is.TypeOf<UnauthorizedResult>());
    }

    [Test]
    public async Task Get_UnknownLaboratory_Returns404()
    {
        var controller = CreateController(
            ActiveIdentity(),
            AccountStatus.Active,
            null,
            CourseRole.Student,
            Unlocked());

        var result = await controller.Get(LabId, CancellationToken.None);

        Assert.That(result, Is.TypeOf<NotFoundResult>());
    }

    [Test]
    public async Task Get_StudentAndDraftLaboratory_Returns404()
    {
        var access = Unlocked();
        var controller = CreateController(
            ActiveIdentity(),
            AccountStatus.Active,
            Lab(LabVisibilityState.Draft),
            CourseRole.Student,
            access);

        var result = await controller.Get(LabId, CancellationToken.None);

        Assert.That(result, Is.TypeOf<NotFoundResult>());
        Assert.That(access.Calls, Is.EqualTo(0));
    }

    [Test]
    public async Task Get_UserFromOtherCourse_Returns404()
    {
        var controller = CreateController(
            ActiveIdentity(),
            AccountStatus.Active,
            Lab(LabVisibilityState.Published),
            CourseRole.None,
            Unlocked());

        var result = await controller.Get(LabId, CancellationToken.None);

        Assert.That(result, Is.TypeOf<NotFoundResult>());
    }

    [Test]
    public async Task Get_Teacher_ReturnsUnlockedWithoutCheckingPrerequisites()
    {
        var access = LockedBy(MissingLabId);
        var controller = CreateController(
            ActiveIdentity(),
            AccountStatus.Active,
            Lab(LabVisibilityState.Draft),
            CourseRole.Teacher,
            access);

        var body = OkBody(await controller.Get(LabId, CancellationToken.None));

        Assert.That(body.IsUnlocked, Is.True);
        Assert.That(body.MissingPrerequisites, Is.Empty);
        Assert.That(access.Calls, Is.EqualTo(0));
    }

    [Test]
    public async Task Get_StudentWithCompletedPrerequisites_ReturnsUnlocked()
    {
        var controller = CreateController(
            ActiveIdentity(),
            AccountStatus.Active,
            Lab(LabVisibilityState.Published),
            CourseRole.Student,
            Unlocked());

        var body = OkBody(await controller.Get(LabId, CancellationToken.None));

        Assert.That(body.IsUnlocked, Is.True);
        Assert.That(body.MissingPrerequisites, Is.Empty);
    }

    [Test]
    public async Task Get_StudentWithMissingPrerequisite_ReturnsLockedWithMissingId()
    {
        var controller = CreateController(
            ActiveIdentity(),
            AccountStatus.Active,
            Lab(LabVisibilityState.Published),
            CourseRole.Student,
            LockedBy(MissingLabId));

        var body = OkBody(await controller.Get(LabId, CancellationToken.None));

        Assert.That(body.IsUnlocked, Is.False);
        Assert.That(body.MissingPrerequisites, Is.EqualTo(new[] { MissingLabId }));
    }

    private static LabAccessController CreateController(
        CallerIdentity? identity,
        AccountStatus? accountStatus,
        LabPublicContent? content,
        CourseRole role,
        FakeAccessService access)
    {
        var identityContext = new FixedIdentityContext(identity);
        var accountReader = new FixedAccountStatusReader(accountStatus);

        var controller = new LabAccessController(
            access,
            new FixedContentReader(content),
            new FixedMembership(role),
            new LabCaller(identityContext, accountReader),
            new InMemoryPrerequisiteRepository());

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        };

        return controller;
    }

    private static CallerIdentity ActiveIdentity() =>
        new(true, UserId, AuthenticationLevel.Active, Guid.NewGuid());

    private static LabPublicContent Lab(LabVisibilityState state) =>
        LabPublicContent.Create(LabId, CourseId, Guid.NewGuid(), state, "Naslov", "Cilj", Array.Empty<PublicTask>());

    private static FakeAccessService Unlocked() =>
        new(new PrerequisiteAccessResult(true, Array.Empty<Guid>()));

    private static FakeAccessService LockedBy(Guid missing) =>
        new(new PrerequisiteAccessResult(false, new[] { missing }));

    private static LabAccessController.LabAccessResponse OkBody(IActionResult result)
    {
        Assert.That(result, Is.TypeOf<OkObjectResult>());
        return (LabAccessController.LabAccessResponse)((OkObjectResult)result).Value!;
    }

    private sealed class FixedIdentityContext(CallerIdentity? identity) : IIdentityContext
    {
        public CallerIdentity? Current => identity;
    }

    private sealed class FixedAccountStatusReader(AccountStatus? status) : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(
            Guid accountId,
            CancellationToken cancellationToken = default)
        {
            AccountSnapshot? snapshot = status.HasValue
                ? new AccountSnapshot(accountId, status.Value)
                : null;

            return Task.FromResult(snapshot);
        }
    }

    private sealed class FixedContentReader(LabPublicContent? content) : ILabPublicContentReader
    {
        public ValueTask<LabPublicContent?> GetAsync(Guid labId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(content);
    }

    private sealed class FixedMembership(CourseRole role) : ICourseMembership
    {
        public ValueTask<CourseRole> GetRoleAsync(Guid courseId, Guid userId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(role);
    }

    private sealed class FakeAccessService(PrerequisiteAccessResult result) : IPrerequisiteAccessService
    {
        public int Calls { get; private set; }

        public Task<PrerequisiteAccessResult> CheckAccessAsync(
            Guid studentId,
            Guid laboratoryId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }
}