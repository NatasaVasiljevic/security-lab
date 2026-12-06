using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Platform.Tests.LabVisibility;

[TestFixture]
public sealed class EvaluatorKeyWriteSessionMembershipTests
{
    private const string Teacher = LabPreviewHostFactory.Teacher;
    private static readonly Guid TeacherId = Guid.Parse(Teacher);

    private LabPreviewHostFactory root = null!;
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient client = null!;

    [SetUp]
    public void SetUp()
    {
        root = new LabPreviewHostFactory();
        factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<RevocableSessions>();
                services.AddSingleton<ISessionManager>(
                    sp => sp.GetRequiredService<RevocableSessions>());

                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<ChangeableMembership>();
                services.AddSingleton<IMembershipReader>(
                    sp => sp.GetRequiredService<ChangeableMembership>());

                services.RemoveAll<ICourseMembership>();
                services.AddSingleton<ICourseMembership, AccCourseMembership>();
            }));

        client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
    }

    [TearDown]
    public void TearDown()
    {
        client.Dispose();
        factory.Dispose();
        root.Dispose();
    }

    [Test]
    public async Task RevokedSession_AfterSuccessfulPut_Returns401AndKeepsKey()
    {
        var csrf = await GetCsrfAsync();

        using var first = await PutAsync("FIRST-ANSWER", csrf);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var sessions = factory.Services.GetRequiredService<RevocableSessions>();
        Assert.That(
            await sessions.RevokeSession(TeacherId, sessions.Handle),
            Is.True);

        // Isti kolacic i isti CSRF token, ali je sesija opozvana.
        using var second = await PutAsync("SECOND-ANSWER", csrf);
        var body = await second.Content.ReadAsStringAsync();

        var stored = await GetStoredAnswerAsync();

        Assert.Multiple(() =>
        {
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(second.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(body, Does.Not.Contain("SECOND-ANSWER"));
            Assert.That(stored, Is.EqualTo("FIRST-ANSWER"));
        });
    }

    [Test]
    public async Task RemovedTeacher_AfterSuccessfulPut_Returns404AndKeepsKey()
    {
        var csrf = await GetCsrfAsync();

        using var first = await PutAsync("FIRST-ANSWER", csrf);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        // Sesija ostaje vazeca, ali ACC izvor vise ne vidi nastavnika.
        var membership = factory.Services.GetRequiredService<ChangeableMembership>();
        membership.Enrolled = false;

        using var second = await PutAsync("SECOND-ANSWER", csrf);
        var body = await second.Content.ReadAsStringAsync();

        var stored = await GetStoredAnswerAsync();

        Assert.Multiple(() =>
        {
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(second.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(body, Does.Contain("lab_not_available"));
            Assert.That(body, Does.Not.Contain("SECOND-ANSWER"));
            Assert.That(stored, Is.EqualTo("FIRST-ANSWER"));
        });
    }

    private async Task<string?> GetStoredAnswerAsync()
    {
        var key = await factory.Services
            .GetRequiredService<IEvaluatorKeyStore>()
            .GetAsync(LabVisibilityDemoSeed.DraftLabId);

        return key?.Answers.Single().ExpectedAnswer;
    }

    private async Task<(string Cookie, string Token)> GetCsrfAsync()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "/api/auth/csrf");

        request.Headers.Add("Cookie", $"{SessionCookie.Name}={Teacher}");

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var cookie = response.Headers.GetValues("Set-Cookie")
            .Single(x => x.StartsWith(CsrfToken.CookieName + "="))
            .Split(';')[0];

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var token = json.RootElement.GetProperty("token").GetString()!;
        return (cookie, token);
    }

    private async Task<HttpResponseMessage> PutAsync(
        string answer, (string Cookie, string Token) csrf)
    {
        var json = JsonSerializer.Serialize(new
        {
            answers = new[]
            {
                new { taskId = "t1", expectedAnswer = answer }
            }
        });

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/labs/{LabVisibilityDemoSeed.DraftLabId:D}/evaluator-key")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        request.Headers.Add(
            "Cookie", $"{SessionCookie.Name}={Teacher}; {csrf.Cookie}");
        request.Headers.Add(CsrfToken.HeaderName, csrf.Token);

        return await client.SendAsync(request);
    }

    private sealed class RevocableSessions : ISessionManager
    {
        public Guid Handle { get; } = Guid.NewGuid();
        private bool active = true;

        public Task<ValidateSession?> ValidateAsync(
            string token, CancellationToken ct = default) =>
            Task.FromResult<ValidateSession?>(
                active && token == Teacher
                    ? new ValidateSession(Handle, TeacherId, AuthLevel.Active)
                    : null);

        public Task<bool> RevokeSession(
            Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default)
        {
            if (ownerUserId != TeacherId || sessionHandle != Handle || !active)
                return Task.FromResult(false);

            active = false;
            return Task.FromResult(true);
        }

        public Task<int> RevokeAllForUser(
            Guid userId, string reason, CancellationToken ct = default)
        {
            if (userId != TeacherId || !active)
                return Task.FromResult(0);

            active = false;
            return Task.FromResult(1);
        }

        public Task<IReadOnlyList<SessionInfo>> ListForUser(
            Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(
                Array.Empty<SessionInfo>());
    }

    private sealed class ChangeableMembership : IMembershipReader
    {
        public bool Enrolled { get; set; } = true;

        public ValueTask<CourseMembership?> GetAsync(
            Guid accountId, Guid courseId,
            CancellationToken cancellationToken = default)
        {
            if (!Enrolled ||
                accountId != TeacherId ||
                courseId != LabVisibilityDemoSeed.DemoCourseId)
            {
                return ValueTask.FromResult<CourseMembership?>(null);
            }

            CourseMembership membership = new(
                accountId,
                courseId,
                Platform.Access.Domain.Enums.CourseRole.Teacher,
                MembershipStatus.Active,
                new HashSet<string>());

            return ValueTask.FromResult<CourseMembership?>(membership);
        }
    }
}
