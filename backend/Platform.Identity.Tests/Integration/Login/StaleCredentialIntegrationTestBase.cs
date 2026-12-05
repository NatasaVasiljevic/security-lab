using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Tests.Integration.Persistence.PasswordReset;

namespace Platform.Identity.Tests.Integration.Login;

public abstract class StaleCredentialIntegrationTestBase
    : PasswordResetCompletionIntegrationTestBase
{
    private const string LoginUrl =
        "/api/auth/login";

    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(30);

    protected static async Task<UserAccount> CreateLoginAccountAsync(
        bool mfaEnabled)
    {
        UserAccount account =
            await UserTestData.AddAsync(
                Factory,
                $"credential-regression-{Guid.NewGuid():N}@example.test",
                OldPassword);

        if (mfaEnabled)
        {
            await MfaTestData.AddEnabledAsync(
                Factory,
                account.Id,
                TotpHelpers.GenerateSecret());
        }

        return account;
    }

    protected static async Task<LoginObservation> LoginAsync(
        string email,
        string password)
    {
        using HttpClient client =
            Factory.CreateCsrfClient();

        using HttpResponseMessage response =
            await SendLoginAsync(
                client,
                email,
                password,
                CancellationToken.None);

        return ObserveLogin(response);
    }

    protected static async Task<LoginObservation>
        LoginDuringCredentialChangeAsync(
            UserAccount account,
            Func<CancellationToken, Task> changeCredentials)
    {
        using CancellationTokenSource timeout =
            new(OperationTimeout);

        TaskCompletionSource<bool> verificationCompleted =
            new(
                TaskCreationOptions
                    .RunContinuationsAsynchronously);

        TaskCompletionSource<bool> releaseLogin =
            new(
                TaskCreationOptions
                    .RunContinuationsAsynchronously);

        using WebApplicationFactory<Program> host =
            CreateSynchronizedHost(
                account.Id,
                verificationCompleted,
                releaseLogin);

        using HttpClient client =
            host.CreateCsrfClient();

        Task<HttpResponseMessage> loginTask =
            SendLoginAsync(
                client,
                account.Email,
                OldPassword,
                timeout.Token);

        LoginObservation observation;

        try
        {
            await verificationCompleted.Task.WaitAsync(
                timeout.Token);

            Assert.That(
                await SessionTestData.GetForUserAsync(
                    Factory,
                    account.Id),
                Is.Empty,
                "Session creation must not precede the credential change.");

            await changeCredentials(timeout.Token);

            await AssertPasswordAsync(
                account.Id,
                NewPassword,
                OldPassword);
        }
        finally
        {
            releaseLogin.TrySetResult(true);

            using HttpResponseMessage response =
                await loginTask;

            observation =
                ObserveLogin(response);
        }

        return observation;
    }

    private static WebApplicationFactory<Program>
        CreateSynchronizedHost(
            Guid accountId,
            TaskCompletionSource<bool> verificationCompleted,
            TaskCompletionSource<bool> releaseLogin)
    {
        Mock<IMfaCredentialsStore> synchronizedStore =
            new(MockBehavior.Strict);

        synchronizedStore
            .Setup(store => store.GetAsync(
                accountId,
                It.IsAny<CancellationToken>()))
            .Returns(
                (Guid userId, CancellationToken ct) =>
                    ReadMfaStateAndSynchronizeAsync(
                        userId,
                        verificationCompleted,
                        releaseLogin,
                        ct));

        return Factory.WithWebHostBuilder(
            builder =>
                builder.ConfigureTestServices(
                    services =>
                    {
                        services.RemoveAll<
                            IMfaCredentialsStore>();

                        services.AddSingleton<
                            IMfaCredentialsStore>(
                                synchronizedStore.Object);
                    }));
    }

    private static async Task<MfaCredentials?>
        ReadMfaStateAndSynchronizeAsync(
            Guid userId,
            TaskCompletionSource<bool> verificationCompleted,
            TaskCompletionSource<bool> releaseLogin,
            CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        IMfaCredentialsStore realStore =
            scope.ServiceProvider.GetRequiredService<
                IMfaCredentialsStore>();

        MfaCredentials? credentials =
            await realStore.GetAsync(
                userId,
                cancellationToken);

        verificationCompleted.TrySetResult(true);

        await releaseLogin.Task.WaitAsync(
            cancellationToken);

        return credentials;
    }

    private static Task<HttpResponseMessage> SendLoginAsync(
        HttpClient client,
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        return client.PostAsJsonAsync(
            LoginUrl,
            new
            {
                Email = email,
                Password = password
            },
            cancellationToken);
    }

    private static LoginObservation ObserveLogin(
        HttpResponseMessage response)
    {
        bool sessionCookieIssued =
            response.Headers.TryGetValues(
                "Set-Cookie",
                out IEnumerable<string>? cookies)
            && cookies.Any(
                cookie => cookie.StartsWith(
                    $"{SessionCookie.Name}=",
                    StringComparison.Ordinal));

        return new LoginObservation(
            response.StatusCode,
            sessionCookieIssued);
    }

    protected static async Task AssertRejectedLoginAsync(
        Guid accountId,
        LoginObservation observation)
    {
        List<Session> sessions =
            await SessionTestData.GetForUserAsync(
                Factory,
                accountId);

        Assert.Multiple(() =>
        {
            Assert.That(
                observation.StatusCode,
                Is.EqualTo(HttpStatusCode.Unauthorized));

            Assert.That(
                observation.SessionCookieIssued,
                Is.False);

            Assert.That(
                sessions,
                Is.Empty);
        });
    }

    protected static async Task AssertSuccessfulLoginAsync(
        Guid accountId,
        LoginObservation observation,
        bool mfaEnabled)
    {
        List<Session> sessions =
            await SessionTestData.GetForUserAsync(
                Factory,
                accountId);

        AuthLevel expectedLevel =
            mfaEnabled
                ? AuthLevel.MfaPending
                : AuthLevel.Active;

        Assert.Multiple(() =>
        {
            Assert.That(
                observation.StatusCode,
                Is.EqualTo(HttpStatusCode.OK));

            Assert.That(
                observation.SessionCookieIssued,
                Is.True);

            Assert.That(
                sessions.Count(session =>
                    !session.RevokedAt.HasValue),
                Is.EqualTo(1));

            Assert.That(
                sessions.Count(session =>
                    !session.RevokedAt.HasValue &&
                    session.AuthLevel == expectedLevel),
                Is.EqualTo(1));
        });
    }

    protected static async Task AssertAllSessionsRevokedAsync(
        Guid accountId)
    {
        List<Session> sessions =
            await SessionTestData.GetForUserAsync(
                Factory,
                accountId);

        Assert.Multiple(() =>
        {
            Assert.That(
                sessions,
                Is.Not.Empty);

            Assert.That(
                sessions.All(
                    session => session.RevokedAt.HasValue),
                Is.True);
        });
    }

    protected sealed record LoginObservation(
        HttpStatusCode StatusCode,
        bool SessionCookieIssued);
}