using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetRequestWorkflowIntegrationTests
    : IntegrationTestBase
{
    private const string TestPassword =
        "BeforeReset123!";

    [Test]
    public void Resolve_RequestService_ShouldReturnExpectedImplementation()
    {
        // Arrange & Act
        IPasswordResetRequestService service =
            GetService<IPasswordResetRequestService>();

        // Assert
        Assert.That(
            service,
            Is.TypeOf<PasswordResetRequestService>());
    }

    [Test]
    public void Resolve_RequestQueue_ShouldUseSingletonLifetime()
    {
        // Arrange
        IPasswordResetRequestQueue first =
            GetService<IPasswordResetRequestQueue>();

        // Act
        IPasswordResetRequestQueue second =
            GetService<IPasswordResetRequestQueue>();

        // Assert
        Assert.That(
            first,
            Is.TypeOf<PasswordResetRequestQueue>());

        Assert.That(second, Is.SameAs(first));
    }

    [Test]
    public void Resolve_HostedServices_ShouldContainSingleResetWorker()
    {
        // Arrange & Act
        IEnumerable<IHostedService> services =
            GetService<IEnumerable<IHostedService>>();

        // Assert
        Assert.That(
            services.OfType<PasswordResetRequestWorker>().Count(),
            Is.EqualTo(1));
    }

    [Test]
    public async Task RequestAsync_IssuanceStillRunning_ShouldReturnWithoutWaiting()
    {
        // Arrange
        string email =
            $"active-{Guid.NewGuid():N}@example.test";

        UserAccount account = await UserTestData.AddAsync(
            Factory,
            email,
            TestPassword);

        TaskCompletionSource<bool> issuanceStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        TaskCompletionSource<bool> releaseIssuance =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        TaskCompletionSource<bool> issuanceFinished =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        Mock<IPasswordResetTokenIssuer> issuer =
            new(MockBehavior.Strict);

        issuer
            .Setup(service => service.IssueAsync(
                account.Id,
                It.IsAny<CancellationToken>()))
            .Returns(
                async (Guid accountId, CancellationToken token) =>
                {
                    issuanceStarted.TrySetResult(true);

                    await releaseIssuance.Task.WaitAsync(token);

                    issuanceFinished.TrySetResult(true);
                });

        using WebApplicationFactory<Program> host =
            CreateHost(issuer);

        using IServiceScope scope =
            host.Services.CreateScope();

        IPasswordResetRequestService requestService =
            scope.ServiceProvider
                .GetRequiredService<
                    IPasswordResetRequestService>();

        // Act
        Task<PasswordResetRequestResult> request =
            requestService.RequestAsync(email);

        try
        {
            await issuanceStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(10));

            PasswordResetRequestResult result =
                await request.WaitAsync(
                    TimeSpan.FromSeconds(10));

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(
                    result,
                    Is.EqualTo(
                        PasswordResetRequestResult.Accepted()));

                Assert.That(
                    issuanceFinished.Task.IsCompleted,
                    Is.False);

                Assert.That(
                    releaseIssuance.Task.IsCompleted,
                    Is.False);
            });
        }
        finally
        {
            releaseIssuance.TrySetResult(true);
        }

        await issuanceFinished.Task.WaitAsync(
            TimeSpan.FromSeconds(10));

        issuer.Verify(
            service => service.IssueAsync(
                account.Id,
                It.IsAny<CancellationToken>()),
            Times.Once());

        issuer.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RequestAsync_DifferentAccountStatuses_ShouldReturnIdenticalResponses()
    {
        // Arrange
        string activeEmail =
            $"active-{Guid.NewGuid():N}@example.test";

        string blockedEmail =
            $"blocked-{Guid.NewGuid():N}@example.test";

        string archivedEmail =
            $"archived-{Guid.NewGuid():N}@example.test";

        string missingEmail =
            $"missing-{Guid.NewGuid():N}@example.test";

        UserAccount active = await UserTestData.AddAsync(
            Factory,
            activeEmail,
            TestPassword);

        await UserTestData.AddAsync(
            Factory,
            blockedEmail,
            TestPassword,
            AccountStatus.Blocked);

        await UserTestData.AddAsync(
            Factory,
            archivedEmail,
            TestPassword,
            AccountStatus.Archived);

        TaskCompletionSource<bool> activeProcessed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        Mock<IPasswordResetTokenIssuer> issuer =
            new(MockBehavior.Strict);

        issuer
            .Setup(service => service.IssueAsync(
                active.Id,
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                activeProcessed.TrySetResult(true);

                return Task.CompletedTask;
            });

        using WebApplicationFactory<Program> host =
            CreateHost(issuer);

        using IServiceScope scope =
            host.Services.CreateScope();

        IPasswordResetRequestService requestService =
            scope.ServiceProvider
                .GetRequiredService<
                    IPasswordResetRequestService>();

        // Act
        PasswordResetRequestResult missingResult =
            await requestService.RequestAsync(missingEmail);

        PasswordResetRequestResult blockedResult =
            await requestService.RequestAsync(blockedEmail);

        PasswordResetRequestResult archivedResult =
            await requestService.RequestAsync(archivedEmail);

        PasswordResetRequestResult activeResult =
            await requestService.RequestAsync(activeEmail);

        await activeProcessed.Task.WaitAsync(
            TimeSpan.FromSeconds(10));

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                activeResult,
                Is.EqualTo(
                    PasswordResetRequestResult.Accepted()));

            Assert.That(
                missingResult,
                Is.EqualTo(activeResult));

            Assert.That(
                blockedResult,
                Is.EqualTo(activeResult));

            Assert.That(
                archivedResult,
                Is.EqualTo(activeResult));
        });

        issuer.Verify(
            service => service.IssueAsync(
                active.Id,
                It.IsAny<CancellationToken>()),
            Times.Once());

        issuer.VerifyNoOtherCalls();
    }

    private static WebApplicationFactory<Program> CreateHost(
        Mock<IPasswordResetTokenIssuer> issuer)
    {
        return Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPasswordResetTokenIssuer>();

                services.AddSingleton(issuer.Object);
            });
        });
    }
}
