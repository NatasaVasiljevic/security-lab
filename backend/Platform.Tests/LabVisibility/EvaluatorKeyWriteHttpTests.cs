using System.Net;
using Platform.Identity.Services.Sessions;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Domain.Models;
using Platform.Identity.Services.Csrf;
using Platform.LabVisibility.Application.EvaluatorKeys;

namespace Platform.Tests.LabVisibility;

[TestFixture]
public sealed class EvaluatorKeyWriteHttpTests
{
    private const string Teacher = LabPreviewHostFactory.Teacher;
    private const string Secret = "SECRET-EVALUATOR-ANSWER-123";

    private static readonly Guid LabId =
        Guid.Parse("55555555-5555-5555-5555-555555555555");

    private LabPreviewHostFactory rootFactory = null!;
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient client = null!;
    private FakeSaveEvaluatorKey fake = null!;

    [SetUp]
    public void SetUp()
    {
        rootFactory = new LabPreviewHostFactory();

        factory = rootFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISaveEvaluatorKey>();
                services.AddSingleton<FakeSaveEvaluatorKey>();
                services.AddScoped<ISaveEvaluatorKey>(
                    sp => sp.GetRequiredService<FakeSaveEvaluatorKey>());
            }));

        client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });

        fake = factory.Services.GetRequiredService<FakeSaveEvaluatorKey>();
    }

    [TearDown]
    public void TearDown()
    {
        client.Dispose();
        factory.Dispose();
        rootFactory.Dispose();
    }

    [TestCase(SaveEvaluatorKeyOutcome.Saved, 204, null)]
    [TestCase(SaveEvaluatorKeyOutcome.Invalid, 400, "key.unknown_task")]
    [TestCase(SaveEvaluatorKeyOutcome.Unauthenticated, 401, "unauthenticated")]
    [TestCase(SaveEvaluatorKeyOutcome.NotFound, 404, "lab_not_available")]
    [TestCase(SaveEvaluatorKeyOutcome.Published, 409, "lab.published")]
    [TestCase(SaveEvaluatorKeyOutcome.Unavailable, 503, "storage_unavailable")]
    public async Task MapsOutcomeWithoutExposingAnswers(SaveEvaluatorKeyOutcome outcome, int expectedStatus, string? expectedCode)
    {
        fake.Result = new SaveEvaluatorKeyResult(outcome,
            outcome == SaveEvaluatorKeyOutcome.Invalid
                ? SaveEvaluatorKeyErrors.UnknownTask
                : null);

        using var response = await PutAsync(Teacher);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(expectedStatus));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(body, Does.Not.Contain(Secret));
            Assert.That(fake.Calls, Is.EqualTo(1));
            Assert.That(fake.LastCommand?.LabId, Is.EqualTo(LabId));
            Assert.That(fake.LastSubject?.Id, Is.EqualTo(Teacher));
        });

        if (expectedStatus == 204)
            Assert.That(body, Is.Empty);
        else
            Assert.That(body, Does.Contain(expectedCode));
    }

    [Test]
    public async Task MissingSession_Returns401WithoutCallingUseCase()
    {
        using var response = await PutAsync(null);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(fake.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task InvalidSession_Returns401WithoutCallingUseCase()
    {
        using var response = await PutAsync("invalid-session", false);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(fake.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task MissingCsrfToken_Returns403()
    {
        using var response = await PutAsync(Teacher, false);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(fake.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task InvalidCsrfToken_Returns403WithoutCallingUseCase()
    {
        using var response = await PutAsync(
            Teacher, csrfTokenOverride: "invalid-csrf-token");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(fake.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task CsrfTokenFromAnotherSession_Returns403WithoutCallingUseCase()
    {
        using var response = await PutAsync(
            Teacher, csrfSession: LabPreviewHostFactory.Student);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(fake.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task MissingAnswers_Returns400WithoutCallingUseCase()
    {
        using var response = await PutAsync(Teacher, true, "{}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(fake.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task InvalidJson_Returns400WithoutCallingUseCase()
    {
        using var response = await PutAsync(Teacher, true, "{ invalid json");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(fake.Calls, Is.Zero);
        });
    }

    [Test]
    public void EvaluatorKeyPut_HasFourMiBRequestSizeLimit()
    {
        var limit = typeof(Platform.Api.Controllers.LabVisibility.EvaluatorKeyWriteController)
            .GetMethod("Put")!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute), false)
            .Cast<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>()
            .Single();

        Assert.That(limit.MaxRequestBodySize, Is.EqualTo(4 * 1024 * 1024));
    }

    [Test]
    public async Task LargeValidCyrillicKey_RealKestrel_ReachesUseCase()
    {
        using var kestrelRoot = new LabPreviewHostFactory();
        using var kestrelFactory = kestrelRoot.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISaveEvaluatorKey>();
                services.AddSingleton<FakeSaveEvaluatorKey>();
                services.AddScoped<ISaveEvaluatorKey>(
                    sp => sp.GetRequiredService<FakeSaveEvaluatorKey>());
            }));

        kestrelFactory.UseKestrel(0);
        kestrelFactory.ClientOptions.HandleCookies = false;
        using var kestrelClient = kestrelFactory.CreateClient();
        kestrelClient.BaseAddress = new UriBuilder(kestrelClient.BaseAddress!)
        {
            Host = "127.0.0.1"
        }.Uri;

        var kestrelFake = kestrelFactory.Services.GetRequiredService<FakeSaveEvaluatorKey>();
        var answer = new string('\u0416', 4096);

        var json = JsonSerializer.Serialize(new
        {
            answers = Enumerable.Range(1, 128).Select(i => new
            {
                taskId = $"t{i}",
                expectedAnswer = answer
            }).ToArray()
        }, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        var bodyBytes = Encoding.UTF8.GetByteCount(json);

        Assert.That(bodyBytes, Is.GreaterThan(1024 * 1024));
        Assert.That(bodyBytes, Is.LessThan(4 * 1024 * 1024));

        using var response = await PutAsync(Teacher, json: json, targetClient: kestrelClient);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(kestrelFake.Calls, Is.EqualTo(1));
            Assert.That(kestrelFake.LastCommand?.Answers.Count, Is.EqualTo(128));
            Assert.That(kestrelFake.LastCommand?.Answers.All(a => a.ExpectedAnswer.Length == 4096), Is.True);
        });
    }

    [Test]
    public async Task OversizedRequest_RealKestrel_Returns413WithoutCallingUseCase()
    {
        using var kestrelRoot = new LabPreviewHostFactory();
        using var kestrelFactory = kestrelRoot.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISaveEvaluatorKey>();
                services.AddSingleton<FakeSaveEvaluatorKey>();
                services.AddScoped<ISaveEvaluatorKey>(
                    sp => sp.GetRequiredService<FakeSaveEvaluatorKey>());
            }));

        kestrelFactory.UseKestrel(0);
        kestrelFactory.ClientOptions.HandleCookies = false;
        using var kestrelClient = kestrelFactory.CreateClient();
        kestrelClient.BaseAddress = new UriBuilder(kestrelClient.BaseAddress!)
        {
            Host = "127.0.0.1"
        }.Uri;
        var kestrelFake = kestrelFactory.Services.GetRequiredService<FakeSaveEvaluatorKey>();

        var json = JsonSerializer.Serialize(new
        {
            answers = new[]
            {
                new { taskId = "t1", expectedAnswer = Secret + new string('X', 4 * 1024 * 1024) }
            }
        });

        using var response = await PutAsync(Teacher, json: json, targetClient: kestrelClient, expectContinue: true);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(413));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(kestrelFake.Calls, Is.Zero);
            Assert.That(body, Does.Not.Contain(Secret));
        });
    }

    private async Task<HttpResponseMessage> PutAsync(string? session, bool attachCsrf = true, string? json = null,
        string? csrfTokenOverride = null, string? csrfSession = null, HttpClient? targetClient = null, bool expectContinue = false)
    {
        json ??= JsonSerializer.Serialize(new
        {
            answers = new[]
            {
                new { taskId = "t1", expectedAnswer = Secret }
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/labs/{LabId:D}/evaluator-key")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        if (expectContinue)
            request.Headers.ExpectContinue = true;

        if (session is not null)
        {
            var cookie = $"{SessionCookie.Name}={session}";

            if (attachCsrf)
            {
                var pair = await GetCsrfPairAsync(csrfSession ?? session, targetClient);
                cookie += $"; {pair.Cookie}";
                request.Headers.Add(CsrfToken.HeaderName, csrfTokenOverride ?? pair.Token);
            }

            request.Headers.Add("Cookie", cookie);
        }

        return await (targetClient ?? client).SendAsync(request);
    }

    private async Task<(string Cookie, string Token)> GetCsrfPairAsync(string session, HttpClient? targetClient = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/csrf");

        request.Headers.Add("Cookie", $"{SessionCookie.Name}={session}");

        using var response = await (targetClient ?? client).SendAsync(request);
        response.EnsureSuccessStatusCode();

        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(CsrfToken.CookieName + "=", StringComparison.Ordinal)).Split(';')[0];

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return (cookie, document.RootElement.GetProperty("token").GetString()!);
    }

    private sealed class FakeSaveEvaluatorKey : ISaveEvaluatorKey
    {
        public SaveEvaluatorKeyResult Result { get; set; } =
            new(SaveEvaluatorKeyOutcome.NotFound);

        public int Calls { get; private set; }

        public SaveEvaluatorKeyCommand? LastCommand { get; private set; }

        public SubjectRef? LastSubject { get; private set; }

        public ValueTask<SaveEvaluatorKeyResult> ExecuteAsync(SaveEvaluatorKeyCommand command, SubjectRef? subject, string correlationId, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastCommand = command;
            LastSubject = subject;

            return ValueTask.FromResult(Result);
        }
    }
}
