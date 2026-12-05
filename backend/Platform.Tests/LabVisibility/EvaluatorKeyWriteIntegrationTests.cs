using Platform.Identity.Services.Sessions;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Services.Csrf;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Platform.Tests.LabVisibility;

[TestFixture]
public sealed class EvaluatorKeyWriteIntegrationTests
{
    private const string Secret = "E2E-ANSWER-AFTER-SAVE";

    private LabPreviewHostFactory factory = null!;
    private HttpClient client = null!;

    [SetUp]
    public void SetUp()
    {
        factory = new LabPreviewHostFactory();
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
    }

    [Test]
    public async Task CourseTeacher_CanSaveDraftKey_ThroughRealHttpPipeline()
    {
        using var response = await PutAsync(LabPreviewHostFactory.Teacher);
        var body = await response.Content.ReadAsStringAsync();
        var stored = await factory.Services.GetRequiredService<IEvaluatorKeyStore>()
            .GetAsync(LabVisibilityDemoSeed.DraftLabId);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(body, Is.Empty);
            Assert.That(stored, Is.Not.Null);
            Assert.That(stored?.Answers, Has.Count.EqualTo(1));
            Assert.That(stored?.Answers[0].TaskId, Is.EqualTo("t1"));
            Assert.That(stored?.Answers[0].ExpectedAnswer, Is.EqualTo(Secret));
        });
    }

    [Test]
    public async Task Student_CannotReplaceDraftKey_ThroughRealHttpPipeline()
    {
        using var response = await PutAsync(LabPreviewHostFactory.Student);
        var body = await response.Content.ReadAsStringAsync();
        var stored = await factory.Services.GetRequiredService<IEvaluatorKeyStore>()
            .GetAsync(LabVisibilityDemoSeed.DraftLabId);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(body, Does.Not.Contain(Secret));
            Assert.That(stored, Is.Not.Null);
            Assert.That(stored?.Answers[0].ExpectedAnswer, Is.EqualTo("SHA-256"));
        });
    }

    private async Task<HttpResponseMessage> PutAsync(string user)
    {
        var csrf = await GetCsrfPairAsync(user);
        var json = JsonSerializer.Serialize(new
        {
            answers = new[] { new { taskId = "t1", expectedAnswer = Secret } }
        });

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/labs/{LabVisibilityDemoSeed.DraftLabId:D}/evaluator-key")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}; {csrf.Cookie}");
        request.Headers.Add(CsrfToken.HeaderName, csrf.Token);

        return await client.SendAsync(request);
    }

    private async Task<(string Cookie, string Token)> GetCsrfPairAsync(string user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/csrf");
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var cookie = response.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith(CsrfToken.CookieName + "=", StringComparison.Ordinal))
            .Split(';')[0];

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = json.RootElement.GetProperty("token").GetString()!;
        return (cookie, token);
    }
}
