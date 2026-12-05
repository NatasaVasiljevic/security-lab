using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using Platform.Access.Domain.Models;
using Platform.Api.Controllers;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Security.LabAccess;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;
using Platform.TestSupport;

namespace Platform.Tests;

public sealed class LaboratoryDependencyFailureTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid CourseId = Guid.NewGuid();
    private static readonly Guid LabId = Guid.NewGuid();
    private static readonly Guid RequiredId = Guid.NewGuid();

    [TestCase("read", "database")]
    [TestCase("add", "database")]
    [TestCase("remove", "database")]
    [TestCase("read", "timeout")]
    [TestCase("add", "wrapped")]
    [TestCase("remove", "wrapped")]
    public async Task Prerequisites_ExpectedDependencyFailure_Returns503(string operation, string kind)
    {
        var failure = Failure(kind);
        var repository = new Mock<IPrerequisiteRepository>();
        repository.Setup(value => value.GetForLaboratoryAsync(LabId, It.IsAny<CancellationToken>()))
            .Returns(Task.FromException<PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>>(failure));
        repository.Setup(value => value.RemoveAsync(It.IsAny<LabPrerequisite>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromException<PrerequisiteRepositoryResult<bool>>(failure));
        var laboratories = new Mock<ILaboratoryRepository>();
        laboratories.Setup(value => value.GetByIdAsync(RequiredId, It.IsAny<CancellationToken>()))
            .Returns(Task.FromException<Laboratory?>(failure));
        var decision = new Mock<Platform.Access.Contracts.IAccessDecision>();
        decision.Setup(value => value.DecideAsync(It.IsAny<AccessRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AccessRequest request, CancellationToken _) =>
                ValueTask.FromResult(AccessDecision.Allow("test-policy", request.CorrelationId)));
        var controller = new PrerequisitesController(repository.Object, decision.Object, Caller(), laboratories.Object)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };

        var result = operation switch
        {
            "read" => await controller.Get(LabId, CancellationToken.None),
            "add" => await controller.Add(LabId, new(RequiredId), CancellationToken.None),
            _ => await controller.Remove(LabId, RequiredId, CancellationToken.None)
        };

        Assert.That(result, Is.TypeOf<ObjectResult>());
        Assert.That(((ObjectResult)result).StatusCode, Is.EqualTo(503));
        repository.Verify(value => value.AddAsync(It.IsAny<LabPrerequisite>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestCase("content")]
    [TestCase("membership")]
    [TestCase("decision")]
    public async Task Access_ExpectedDependencyFailure_Returns503(string dependency)
    {
        var content = new Mock<ILabPublicContentReader>();
        var membership = new Mock<ICourseMembership>();
        var access = new Mock<IPrerequisiteAccessService>();
        content.Setup(value => value.GetAsync(LabId, It.IsAny<CancellationToken>()))
            .Returns(() => dependency == "content"
                ? ValueTask.FromException<LabPublicContent?>(Failure("database"))
                : ValueTask.FromResult<LabPublicContent?>(TestLabs.NewLab(
                    LabId, CourseId, UserId, LabVisibilityState.Published, "Test", "Goal", [])));
        membership.Setup(value => value.GetRoleAsync(CourseId, UserId, It.IsAny<CancellationToken>()))
            .Returns(() => dependency == "membership"
                ? ValueTask.FromException<CourseRole>(Failure("database"))
                : ValueTask.FromResult(CourseRole.Student));
        access.Setup(value => value.CheckAccessAsync(UserId, LabId, It.IsAny<CancellationToken>()))
            .Returns(Task.FromException<PrerequisiteAccessResult>(Failure("wrapped")));
        var controller = new LabAccessController(access.Object, content.Object, membership.Object, Caller());

        var result = await controller.Get(LabId, CancellationToken.None);

        Assert.That(result, Is.TypeOf<ObjectResult>());
        Assert.That(((ObjectResult)result).StatusCode, Is.EqualTo(503));
    }

    [Test]
    public async Task CancelledControllerRead_Returns499WithoutCallingStorage()
    {
        var repository = new Mock<IPrerequisiteRepository>(MockBehavior.Strict);
        var controller = new PrerequisitesController(repository.Object,
            Mock.Of<Platform.Access.Contracts.IAccessDecision>(), Caller(), Mock.Of<ILaboratoryRepository>());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await controller.Get(LabId, cancellation.Token);

        Assert.That(result, Is.TypeOf<StatusCodeResult>());
        Assert.That(((StatusCodeResult)result).StatusCode, Is.EqualTo(499));
        repository.VerifyNoOtherCalls();
    }

    private static LabCaller Caller()
    {
        var identity = new Mock<Platform.Identity.Interfaces.Sessions.IIdentityContext>();
        identity.SetupGet(value => value.Current).Returns(new CallerIdentity(true, UserId, AuthLevel.Active, Guid.NewGuid()));
        var accounts = new Mock<IAccountStatusReader>();
        accounts.Setup(value => value.FindAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountSnapshot(UserId, AccountStatus.Active));
        return new LabCaller(identity.Object, accounts.Object);
    }

    private static Exception Failure(string kind) => kind switch
    {
        "wrapped" => new InvalidOperationException("expected wrapper", new DbUpdateException("database", new TestDatabaseException())),
        "timeout" => new TimeoutException("database timeout"),
        _ => new TestDatabaseException()
    };

    private sealed class TestDatabaseException() : DbException("simulated database failure");
}
