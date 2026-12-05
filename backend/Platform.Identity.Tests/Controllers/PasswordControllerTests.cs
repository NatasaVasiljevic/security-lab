using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Moq;
using Platform.Api.Contracts.Identity;
using Platform.Api.Controllers.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Microsoft.Extensions.Options;
using Platform.Api.Modules.Identity.RateLimiting;
using System.Threading.RateLimiting;

namespace Platform.Identity.Tests.Controllers;

[TestFixture]
[Category("IDN-04")]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class PasswordControllerTests
{
    private const string Email = "account@example.com";
    private const string CurrentPassword = "CurrentPassword123!";
    private const string NewPassword = "NewPassword456!";
    private const string ResetToken = "test-reset-token";

    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _sessionHandle = Guid.NewGuid();

    private readonly Mock<IPasswordResetRequestService>
        _resetRequest = new(MockBehavior.Strict);

    private readonly Mock<IPasswordResetCompletionService>
        _resetCompletion = new(MockBehavior.Strict);

    private readonly Mock<IPasswordChangeService>
        _passwordChange = new(MockBehavior.Strict);

    private readonly Mock<IIdentityContext>
        _identity = new(MockBehavior.Strict);

    private readonly IOptions<IdentityRateLimitOptions>
        _rateLimitOptions =
            new OptionsWrapper<IdentityRateLimitOptions>(
                new IdentityRateLimitOptions());

    private readonly PasswordChangeAccountRateLimiter
        _accountRateLimiter;

    public PasswordControllerTests()
    {
        _accountRateLimiter =
            new PasswordChangeAccountRateLimiter(
                _rateLimitOptions);
    }

    [TearDown]
    public void DisposeRateLimiter()
    {
        _accountRateLimiter.Dispose();
    }

    [TestCase(true, 202)]
    [TestCase(false, 400)]
    public async Task RequestPasswordReset_ServiceResult_ShouldReturnExpectedStatus(
        bool accepted,
        int expectedStatus)
    {
        // Arrange
        PasswordResetRequest request = new(Email);

        PasswordResetRequestResult serviceResult =
            accepted
                ? PasswordResetRequestResult.Accepted()
                : PasswordResetRequestResult.InvalidEmail();

        _resetRequest
            .Setup(service => service.RequestAsync(
                Email,
                CancellationToken.None))
            .ReturnsAsync(serviceResult);

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.RequestPasswordReset(
                request,
                CancellationToken.None);

        // Assert
        AssertStatus(response, expectedStatus);
        AssertNoStore(controller);

        _resetRequest.Verify(
            service => service.RequestAsync(
                Email,
                CancellationToken.None),
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    [TestCase("Account exists.")]
    [TestCase("Account does not exist.")]
    [TestCase("Mail delivery unavailable.")]
    public async Task RequestPasswordReset_AcceptedResult_ShouldReturnGenericMessage(
        string internalMessage)
    {
        // Arrange
        _resetRequest
            .Setup(service => service.RequestAsync(
                Email,
                CancellationToken.None))
            .ReturnsAsync(
                new PasswordResetRequestResult(
                    true,
                    internalMessage));

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.RequestPasswordReset(
                new PasswordResetRequest(Email),
                CancellationToken.None);

        // Assert
        AssertStatus(response, 202);

        Assert.That(
            response,
            Is.InstanceOf<ObjectResult>());

        if (response is ObjectResult objectResult)
        {
            string body =
                System.Text.Json.JsonSerializer.Serialize(
                    objectResult.Value);

            Assert.That(
                body,
                Does.Contain(
                    PasswordResetRequestResult.Accepted().Message));

            Assert.That(
                body,
                Does.Not.Contain(internalMessage));
        }

        AssertNoStore(controller);

        _resetRequest.Verify(
            service => service.RequestAsync(
                Email,
                CancellationToken.None),
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    [TestCase(0, 400)]
    [TestCase(1, 400)]
    [TestCase(2, 503)]
    [TestCase(3, 204)]
    public async Task CompletePasswordReset_ServiceResult_ShouldReturnExpectedStatus(
        int outcome,
        int expectedStatus)
    {
        // Arrange
        PasswordResetCompletionResult serviceResult =
            outcome switch
            {
                0 => PasswordResetCompletionResult.Rejected(),

                1 => PasswordResetCompletionResult.InvalidPassword(
                    ["Password does not meet policy."]),

                2 => PasswordResetCompletionResult.Unavailable(),

                _ => PasswordResetCompletionResult.Success()
            };

        _resetCompletion
            .Setup(service => service.CompleteAsync(
                ResetToken,
                NewPassword,
                CancellationToken.None))
            .ReturnsAsync(serviceResult);

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.CompletePasswordReset(
                new PasswordResetCompletionRequest(
                    ResetToken,
                    NewPassword),
                CancellationToken.None);

        // Assert
        AssertStatus(response, expectedStatus);
        AssertNoStore(controller);

        Assert.That(
            controller.Response.Headers.SetCookie.Count,
            Is.Zero);

        _resetCompletion.Verify(
            service => service.CompleteAsync(
                ResetToken,
                NewPassword,
                CancellationToken.None),
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    [TestCase(PasswordChangeOutcome.Success, 204)]
    [TestCase(PasswordChangeOutcome.NotAuthenticated, 401)]
    [TestCase(PasswordChangeOutcome.InvalidCurrentPassword, 401)]
    [TestCase(PasswordChangeOutcome.InvalidNewPassword, 400)]
    [TestCase(PasswordChangeOutcome.Failed, 503)]
    [TestCase((PasswordChangeOutcome)999, 503)]
    public async Task ChangePassword_ServiceResult_ShouldReturnExpectedStatus(
        PasswordChangeOutcome outcome,
        int expectedStatus)
    {
        // Arrange
        SetupCaller(
            true,
            _userId,
            AuthLevel.Active);

        _passwordChange
            .Setup(service => service.ChangePasswordForSessionAsync(
                _userId,
                _sessionHandle,
                CurrentPassword,
                NewPassword,
                CancellationToken.None))
            .ReturnsAsync(
                new PasswordChangeResult(outcome));

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.ChangePassword(
                new PasswordChangeRequest(
                    CurrentPassword,
                    NewPassword),
                CancellationToken.None);

        // Assert
        AssertStatus(response, expectedStatus);
        AssertNoStore(controller);

        if (outcome is PasswordChangeOutcome.Success or
            PasswordChangeOutcome.NotAuthenticated)
        {
            Assert.That(
                controller.Response.Headers.SetCookie.ToString(),
                Does.Contain(SessionCookie.Name + "="));
        }
        else
        {
            Assert.That(
                controller.Response.Headers.SetCookie.Count,
                Is.Zero);
        }

        _identity.VerifyGet(
            context => context.Current,
            Times.Once);

        _passwordChange.Verify(
            service => service.ChangePasswordForSessionAsync(
                _userId,
                _sessionHandle,
                CurrentPassword,
                NewPassword,
                CancellationToken.None),
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    [Test]
    public async Task ChangePassword_WithoutCaller_ShouldReturn401()
    {
        // Arrange
        _identity
            .SetupGet(context => context.Current)
            .Returns(default(CallerIdentity));

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.ChangePassword(
                new PasswordChangeRequest(
                    CurrentPassword,
                    NewPassword),
                CancellationToken.None);

        // Assert
        AssertStatus(response, 401);
        AssertNoStore(controller);

        _identity.VerifyGet(
            context => context.Current,
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    [TestCase(false, AuthLevel.Active)]
    [TestCase(true, AuthLevel.MfaPending)]
    public async Task ChangePassword_WithoutActiveAuthentication_ShouldReturn401(
        bool authenticated,
        AuthLevel level)
    {
        // Arrange
        SetupCaller(
            authenticated,
            _userId,
            level);

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.ChangePassword(
                new PasswordChangeRequest(
                    CurrentPassword,
                    NewPassword),
                CancellationToken.None);

        // Assert
        AssertStatus(response, 401);
        AssertNoStore(controller);

        _identity.VerifyGet(
            context => context.Current,
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    [Test]
    public async Task ChangePassword_EmptyUserId_ShouldReturn401()
    {
        // Arrange
        SetupCaller(
            true,
            Guid.Empty,
            AuthLevel.Active);

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.ChangePassword(
                new PasswordChangeRequest(
                    CurrentPassword,
                    NewPassword),
                CancellationToken.None);

        // Assert
        AssertStatus(response, 401);
        AssertNoStore(controller);

        _identity.VerifyGet(
            context => context.Current,
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangePassword_InvalidSessionHandle_ShouldReturn401(
        bool useEmptyHandle)
    {
        // Arrange
        Guid? sessionHandle =
            useEmptyHandle
                ? Guid.Empty
                : default(Guid?);

        _identity
            .SetupGet(context => context.Current)
            .Returns(
                new CallerIdentity(
                    true,
                    _userId,
                    AuthLevel.Active,
                    sessionHandle));

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.ChangePassword(
                new PasswordChangeRequest(
                    CurrentPassword,
                    NewPassword),
                CancellationToken.None);

        // Assert
        AssertStatus(response, 401);
        AssertNoStore(controller);

        _identity.VerifyGet(
            context => context.Current,
            Times.Once);

        VerifyNoUnexpectedCalls();
    }
    [Test]
    public async Task ChangePassword_AccountRateLimitExceeded_ShouldReturn429WithoutCallingService()
    {
        // Arrange
        SetupCaller(
            true,
            _userId,
            AuthLevel.Active);

        int permitLimit =
            _rateLimitOptions.Value
                .PasswordChangePerAccount.PermitLimit;

        for (int index = 0; index < permitLimit; index++)
        {
            using RateLimitLease lease =
                _accountRateLimiter.Acquire(_userId);

            Assert.That(lease.IsAcquired, Is.True);
        }

        PasswordController controller = CreateController();

        // Act
        IActionResult response =
            await controller.ChangePassword(
                new PasswordChangeRequest(
                    CurrentPassword,
                    NewPassword),
                CancellationToken.None);

        // Assert
        AssertStatus(response, 429);
        AssertNoStore(controller);

        Assert.That(
            controller.Response.Headers.RetryAfter.ToString(),
            Is.Not.Empty);

        Assert.That(
            controller.Response.Headers
                .ContainsKey("X-Correlation-ID"),
            Is.True);

        Assert.That(
            controller.Response.Headers.SetCookie.Count,
            Is.Zero);

        Assert.That(
            response,
            Is.InstanceOf<ObjectResult>());

        if (response is ObjectResult objectResult)
        {
            string body =
                System.Text.Json.JsonSerializer.Serialize(
                    objectResult.Value);

            Assert.That(
                body,
                Does.Contain("rate_limited"));

            Assert.That(
                body,
                Does.Not.Contain(CurrentPassword));

            Assert.That(
                body,
                Does.Not.Contain(NewPassword));
        }

        _identity.VerifyGet(
            context => context.Current,
            Times.Once);

        VerifyNoUnexpectedCalls();
    }

    private PasswordController CreateController() =>
    new(
        _resetRequest.Object,
        _resetCompletion.Object,
        _passwordChange.Object,
        _identity.Object,
        _accountRateLimiter,
        _rateLimitOptions)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        }
    };

    private void SetupCaller(
        bool authenticated,
        Guid userId,
        AuthLevel level)
    {
        _identity
            .SetupGet(context => context.Current)
            .Returns(
                new CallerIdentity(
                    authenticated,
                    userId,
                    level,
                    _sessionHandle));
    }

    private static void AssertStatus(
        IActionResult response,
        int expectedStatus)
    {
        Assert.That(
            response,
            Is.InstanceOf<IStatusCodeActionResult>());

        if (response is IStatusCodeActionResult statusResult)
        {
            Assert.That(
                statusResult.StatusCode,
                Is.EqualTo(expectedStatus));
        }
    }

    private static void AssertNoStore(
        PasswordController controller)
    {
        Assert.That(
            controller.Response.Headers.CacheControl.ToString(),
            Is.EqualTo("no-store"));
    }

    private void VerifyNoUnexpectedCalls()
    {
        _resetRequest.VerifyNoOtherCalls();
        _resetCompletion.VerifyNoOtherCalls();
        _passwordChange.VerifyNoOtherCalls();
        _identity.VerifyNoOtherCalls();
    }
}
