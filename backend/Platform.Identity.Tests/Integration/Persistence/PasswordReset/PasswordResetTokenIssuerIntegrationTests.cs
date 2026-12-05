using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence.PasswordReset;
using Platform.Identity.Services.PasswordReset;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetTokenIssuerIntegrationTests
    : IntegrationTestBase
{
    private const string TestPassword =
        "BeforeReset123!";

    private static readonly DateTimeOffset Now =
        new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void Resolve_RegisteredIssuer_ShouldReturnExpectedImplementation()
    {
        // Arrange & Act
        IPasswordResetTokenIssuer issuer =
            GetService<IPasswordResetTokenIssuer>();

        // Assert
        Assert.That(
            issuer,
            Is.TypeOf<PasswordResetTokenIssuer>());
    }

    [Test]
    public void Resolve_RegisteredTokenStore_ShouldReturnExpectedImplementation()
    {
        // Arrange & Act
        IPasswordResetTokenStore store =
            GetService<IPasswordResetTokenStore>();

        // Assert
        Assert.That(
            store,
            Is.TypeOf<EfPasswordResetTokenStore>());
    }

    [Test]
    public async Task IssueAsync_ExistingAccount_ShouldPersistHashAndSendRawToken()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        string capturedToken = string.Empty;

        Mock<IPasswordResetLinkSender> sender =
            new(MockBehavior.Strict);

        sender
            .Setup(service => service.SendAsync(
                account.Id,
                It.IsAny<string>(),
                Now.AddMinutes(30),
                CancellationToken.None))
            .Callback<Guid, string, DateTimeOffset,
                CancellationToken>(
                (accountId, token, expiresAt, cancellationToken) =>
                {
                    capturedToken = token;
                })
            .ReturnsAsync(
                PasswordResetLinkDeliveryResult.Delivered());

        using WebApplicationFactory<Program> host =
            CreateHost(sender);

        using IServiceScope scope =
            host.Services.CreateScope();

        IPasswordResetTokenIssuer issuer =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenIssuer>();

        IResetTokenGenerator generator =
            scope.ServiceProvider
                .GetRequiredService<IResetTokenGenerator>();

        // Act
        await issuer.IssueAsync(account.Id);

        // Assert
        Assert.That(capturedToken, Has.Length.EqualTo(43));

        bool hashComputed = generator.TryComputeHash(
            capturedToken,
            out string tokenHash);

        Assert.That(hashComputed, Is.True);
        Assert.That(tokenHash, Has.Length.EqualTo(64));
        Assert.That(tokenHash, Is.Not.EqualTo(capturedToken));

        using IServiceScope verificationScope =
            host.Services.CreateScope();

        IPasswordResetTokenStore registeredStore =
            verificationScope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenStore>();

        Assert.That(
            registeredStore,
            Is.TypeOf<EfPasswordResetTokenStore>());

        EfPasswordResetTokenStore store =
            (EfPasswordResetTokenStore)registeredStore;

        PasswordResetTokenState state =
            await store.GetStateAsync(tokenHash);

        Assert.Multiple(() =>
        {
            Assert.That(state.Exists, Is.True);
            Assert.That(state.CreatedAt, Is.EqualTo(Now));

            Assert.That(
                state.ExpiresAt,
                Is.EqualTo(Now.AddMinutes(30)));

            Assert.That(state.IsUsed, Is.False);
        });

        PasswordResetTokenState rawTokenState =
            await store.GetStateAsync(capturedToken);

        Assert.That(rawTokenState.Exists, Is.False);

        sender.Verify(
            service => service.SendAsync(
                account.Id,
                capturedToken,
                Now.AddMinutes(30),
                CancellationToken.None),
            Times.Once());

        sender.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_UnknownAccount_ShouldNotSendLink()
    {
        // Arrange
        Mock<IPasswordResetLinkSender> sender =
            new(MockBehavior.Strict);

        using WebApplicationFactory<Program> host =
            CreateHost(sender);

        using IServiceScope scope =
            host.Services.CreateScope();

        IPasswordResetTokenIssuer issuer =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenIssuer>();

        // Act
        await issuer.IssueAsync(Guid.NewGuid());

        // Assert
        sender.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_DeliveryFailed_ShouldPreservePersistedTokenUntilExpiry()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        string capturedToken = string.Empty;

        Mock<IPasswordResetLinkSender> sender =
            new(MockBehavior.Strict);

        sender
            .Setup(service => service.SendAsync(
                account.Id,
                It.IsAny<string>(),
                Now.AddMinutes(30),
                CancellationToken.None))
            .Callback<Guid, string, DateTimeOffset,
                CancellationToken>(
                (accountId, token, expiresAt, cancellationToken) =>
                {
                    capturedToken = token;
                })
            .ReturnsAsync(
                PasswordResetLinkDeliveryResult.DeliveryFailed());

        using WebApplicationFactory<Program> host =
            CreateHost(sender);

        using IServiceScope scope =
            host.Services.CreateScope();

        IPasswordResetTokenIssuer issuer =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenIssuer>();

        IResetTokenGenerator generator =
            scope.ServiceProvider
                .GetRequiredService<IResetTokenGenerator>();

        // Act
        await issuer.IssueAsync(account.Id);

        // Assert
        Assert.That(capturedToken, Has.Length.EqualTo(43));

        bool hashComputed = generator.TryComputeHash(
            capturedToken,
            out string tokenHash);

        Assert.That(hashComputed, Is.True);

        using IServiceScope verificationScope =
            host.Services.CreateScope();

        IPasswordResetTokenStore registeredStore =
            verificationScope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenStore>();

        Assert.That(
            registeredStore,
            Is.TypeOf<EfPasswordResetTokenStore>());

        EfPasswordResetTokenStore store =
            (EfPasswordResetTokenStore)registeredStore;

        PasswordResetTokenState state =
            await store.GetStateAsync(tokenHash);

        Assert.Multiple(() =>
        {
            Assert.That(state.Exists, Is.True);
            Assert.That(state.IsUsed, Is.False);

            Assert.That(
                state.ExpiresAt,
                Is.EqualTo(Now.AddMinutes(30)));
        });

        sender.Verify(
            service => service.SendAsync(
                account.Id,
                capturedToken,
                Now.AddMinutes(30),
                CancellationToken.None),
            Times.Once());

        sender.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_RepeatedRequests_ShouldGenerateDistinctTokens()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        List<string> capturedTokens = new();

        Mock<IPasswordResetLinkSender> sender =
            new(MockBehavior.Strict);

        sender
            .Setup(service => service.SendAsync(
                account.Id,
                It.IsAny<string>(),
                Now.AddMinutes(30),
                CancellationToken.None))
            .Callback<Guid, string, DateTimeOffset,
                CancellationToken>(
                (accountId, token, expiresAt, cancellationToken) =>
                {
                    capturedTokens.Add(token);
                })
            .ReturnsAsync(
                PasswordResetLinkDeliveryResult.Delivered());

        using WebApplicationFactory<Program> host =
            CreateHost(sender);

        using IServiceScope scope =
            host.Services.CreateScope();

        IPasswordResetTokenIssuer issuer =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenIssuer>();

        IResetTokenGenerator generator =
            scope.ServiceProvider
                .GetRequiredService<IResetTokenGenerator>();

        // Act
        await issuer.IssueAsync(account.Id);
        await issuer.IssueAsync(account.Id);

        // Assert
        Assert.That(capturedTokens, Has.Count.EqualTo(2));

        Assert.That(
            capturedTokens[0],
            Is.Not.EqualTo(capturedTokens[1]));

        using IServiceScope verificationScope =
            host.Services.CreateScope();

        IPasswordResetTokenStore registeredStore =
            verificationScope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenStore>();

        Assert.That(
            registeredStore,
            Is.TypeOf<EfPasswordResetTokenStore>());

        EfPasswordResetTokenStore store =
            (EfPasswordResetTokenStore)registeredStore;

        List<string> hashes = new();

        foreach (string rawToken in capturedTokens)
        {
            bool hashComputed = generator.TryComputeHash(
                rawToken,
                out string tokenHash);

            Assert.That(hashComputed, Is.True);

            hashes.Add(tokenHash);

            PasswordResetTokenState state =
                await store.GetStateAsync(tokenHash);

            Assert.Multiple(() =>
            {
                Assert.That(state.Exists, Is.True);
                Assert.That(state.IsUsed, Is.False);

                Assert.That(
                    state.ExpiresAt,
                    Is.EqualTo(Now.AddMinutes(30)));
            });
        }

        Assert.That(hashes[0], Is.Not.EqualTo(hashes[1]));

        sender.Verify(
            service => service.SendAsync(
                account.Id,
                It.IsAny<string>(),
                Now.AddMinutes(30),
                CancellationToken.None),
            Times.Exactly(2));

        sender.VerifyNoOtherCalls();
    }

    private static async Task<UserAccount> CreateAccountAsync()
    {
        return await UserTestData.AddAsync(
            Factory,
            $"reset-issuer-{Guid.NewGuid():N}@example.test",
            TestPassword);
    }

    private static WebApplicationFactory<Program> CreateHost(
        Mock<IPasswordResetLinkSender> sender)
    {
        Mock<TimeProvider> clock =
            new(MockBehavior.Strict);

        clock
            .Setup(provider => provider.GetUtcNow())
            .Returns(Now);

        return Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPasswordResetLinkSender>();
                services.RemoveAll<TimeProvider>();

                services.AddSingleton(sender.Object);
                services.AddSingleton(clock.Object);
            });
        });
    }
}
