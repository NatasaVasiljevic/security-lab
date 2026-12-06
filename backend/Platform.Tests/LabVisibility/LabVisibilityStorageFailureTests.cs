using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Platform.Tests.LabVisibility;

// ADR-004 / #323: baza nedostupna posle autorizacije. Skladište hvata tehničku grešku na granici modula:
// čitanje vraća null (fail closed), upis Failure(storage.unavailable), a API odgovara 503 bez detalja,
// upisuje audit i ne menja ključ. Baza je namerno nedostižna (port 1), pa test ne traži PostgreSQL.
public class LabVisibilityStorageFailureTests
{
    private const string UnreachableDatabase = "Host=127.0.0.1;Port=1;Database=never;Username=none;Password=none;Timeout=2;Command Timeout=2";
    private const string Secret = "STORAGE-FAILURE-SECRET-ANSWER";

    [Test]
    public async Task EfKeyStore_UnreachableDatabase_SaveIsStorageUnavailable_ReadIsNull_LogHasNoDetails()
    {
        var logger = new RecordingLogger<EfEvaluatorKeyStore>();
        var store = new EfEvaluatorKeyStore(UnreachableFactory(), logger);
        var key = KeyWithSecret();

        var saved = await store.SaveAsync(key);
        var read = await store.GetAsync(key.LabId);

        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.InstanceOf<LabVisibilityResult.Failure>());
            Assert.That(((LabVisibilityResult.Failure)saved).Code, Is.EqualTo(LabVisibilityErrorCodes.StorageUnavailable));
            Assert.That(read, Is.Null);
            Assert.That(logger.Entries.Select(e => e.EventId.Id), Is.EqualTo(new[] { EfEvaluatorKeyStore.KeyStoreUnavailable.Id, EfEvaluatorKeyStore.KeyStoreUnavailable.Id }));
            Assert.That(logger.Entries.Select(e => e.Message), Has.None.Contains(Secret).And.None.Contains("127.0.0.1"));
        });
    }

    [Test]
    public async Task EfContentReader_UnreachableDatabase_IsNullWithAlarm()
    {
        var logger = new RecordingLogger<EfLabPublicContentReader>();
        var reader = new EfLabPublicContentReader(UnreachableFactory(), logger);

        var content = await reader.GetAsync(LabVisibilityDemoSeed.PublishedLabId);

        Assert.Multiple(() =>
        {
            Assert.That(content, Is.Null);
            Assert.That(logger.Entries.Single().EventId.Id, Is.EqualTo(EfLabPublicContentReader.ContentStoreUnavailable.Id));
            Assert.That(logger.Entries.Single().Message, Does.Not.Contain("127.0.0.1"));
        });
    }

    [Test]
    public void CancelledCaller_IsNotTurnedIntoStorageUnavailable()
    {
        var store = new EfEvaluatorKeyStore(UnreachableFactory());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.That(async () => await store.SaveAsync(KeyWithSecret(), cancelled.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    // Ceo HTTP put sa pravim SaveEvaluatorKey: nastavnik je ovlašćen, a skladište javlja da baza nije dostupna.
    [Test]
    public async Task KeyWrite_StorageUnavailableAfterAuthorization_Returns503_AuditsFailure_KeepsKey()
    {
        var audit = new RecordingAudit();
        using var root = new LabPreviewHostFactory();
        using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEvaluatorKeyStore>();
                services.AddSingleton<IEvaluatorKeyStore>(sp =>
                    new UnavailableOnSaveStore(sp.GetRequiredService<InMemoryEvaluatorKeyStore>()));
                services.RemoveAll<ILabVisibilityAudit>();
                services.AddSingleton<ILabVisibilityAudit>(audit);
            }));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });

        var before = await factory.Services.GetRequiredService<InMemoryEvaluatorKeyStore>()
            .GetAsync(LabVisibilityDemoSeed.DraftLabId);

        using var response = await PutAsync(client, LabPreviewHostFactory.Teacher);
        var body = await response.Content.ReadAsStringAsync();
        var after = await factory.Services.GetRequiredService<InMemoryEvaluatorKeyStore>()
            .GetAsync(LabVisibilityDemoSeed.DraftLabId);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(body, Does.Contain("storage_unavailable"));
            Assert.That(body, Does.Not.Contain(Secret));
            Assert.That(after?.Answers.Single().ExpectedAnswer, Is.EqualTo(before?.Answers.Single().ExpectedAnswer));
            Assert.That(audit.Events.Where(e => e.Action == LabVisibilityActions.KeyWrite).Select(e => e.Outcome),
                Is.EqualTo(new[] { "Unavailable" }));
        });
    }

    private static IDbContextFactory<LabVisibilityDbContext> UnreachableFactory()
    {
        // Ista registracija kao u aplikaciji (AddLabVisibility), samo sa nedostižnom bazom.
        var provider = LabVisibilityDependencyTests.BuildProvider(UnreachableDatabase);
        return provider.GetRequiredService<IDbContextFactory<LabVisibilityDbContext>>();
    }

    private static EvaluatorKey KeyWithSecret()
    {
        var demo = LabVisibilityDemoSeed.Create().Single(d => d.Content.LabId == LabVisibilityDemoSeed.DraftLabId);
        var answers = demo.Content.Tasks.Select(t => ((LabVisibilityResult<TaskAnswerKey>.Success)TaskAnswerKey.Create(t.TaskId, Secret)).Value).ToList();
        return ((LabVisibilityResult<EvaluatorKey>.Success)EvaluatorKey.Create(demo.Content, answers)).Value;
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string user)
    {
        using var csrfRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/csrf");
        csrfRequest.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");
        using var csrfResponse = await client.SendAsync(csrfRequest);
        csrfResponse.EnsureSuccessStatusCode();
        var csrfCookie = csrfResponse.Headers.GetValues("Set-Cookie")
            .Single(v => v.StartsWith(CsrfToken.CookieName + "=", StringComparison.Ordinal)).Split(';')[0];
        using var csrfJson = JsonDocument.Parse(await csrfResponse.Content.ReadAsStringAsync());
        var token = csrfJson.RootElement.GetProperty("token").GetString()!;

        var json = JsonSerializer.Serialize(new { answers = new[] { new { taskId = "t1", expectedAnswer = Secret } } });
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/labs/{LabVisibilityDemoSeed.DraftLabId:D}/evaluator-key")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}; {csrfCookie}");
        request.Headers.Add(CsrfToken.HeaderName, token);
        return await client.SendAsync(request);
    }

    // Čitanje radi (politika i use case vide nacrt), a upis javlja nedostupnu bazu, kao EfEvaluatorKeyStore.
    private sealed class UnavailableOnSaveStore(IEvaluatorKeyStore inner) : IEvaluatorKeyStore
    {
        public ValueTask<EvaluatorKey?> GetAsync(Guid labId, CancellationToken cancellationToken = default) =>
            inner.GetAsync(labId, cancellationToken);

        public ValueTask<LabVisibilityResult> SaveAsync(EvaluatorKey key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<LabVisibilityResult>(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StorageUnavailable));
    }

    private sealed class RecordingAudit : ILabVisibilityAudit
    {
        public System.Collections.Concurrent.ConcurrentQueue<LabVisibilityAuditEvent> Events { get; } = new();

        public ValueTask WriteAsync(LabVisibilityAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Enqueue(auditEvent);
            return ValueTask.CompletedTask;
        }
    }
}
