using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.AssignmentOverview.Infrastructure;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.MyAssignments.Tests;

// ASN-02 / ASN-06 granica (Tim 16, završni pregled 05.12.2026.).
// Na `main` tim 15 u AddAssignmentCommands registruje UnavailableDeadlineExtensionStore u SVIM okruženjima
// (TryAddSingleton), a njegov GetAsync uvek baca AssignmentPortUnavailableException. MyAssignmentsService prima
// IDeadlineExtensionStore kao opcionu zavisnost i, kad je registrovan, čita individualni rok za svaku dodelu.
// Posle spajanja sa `main` lista zato ne može da vrati 200 (CI za PR #535: 500 pre commit-a 5e4b5bef, 503 posle).
// Ovaj test ponavlja tu konfiguraciju na ovoj grani (bez koda sa `main`): skladište rokova je registrovano i
// nedostupno. Zahtev je fail-closed: kontrolisan 503, bez liste i bez detalja, a ne 500 niti lista sa
// pogrešnim (opštim) rokom. Kako lista treba da radi dok ASN-06 nema pravo skladište, odluka je timova 15 i 16.
[TestFixture]
public sealed class MyAssignmentsDeadlineStoreUnavailableHttpTests
{
    private const string Route = "/api/me/assignments";
    private const string Token = "deadline-store-session-token";

    [Test]
    public async Task RegisteredDeadlineStoreUnavailable_Returns503_WithoutDataOrErrorDetails()
    {
        var store = new UnavailableDeadlineStore();
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(
                    new FixedSession(Token, Guid.Parse(DevelopmentAssignmentData.StudentId)));

                services.RemoveAll<IDeadlineExtensionStore>();
                services.AddSingleton<IDeadlineExtensionStore>(store);
            });
        });
        using var client = factory.CreateClient();

        var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={Token}");
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body);
        using var json = JsonDocument.Parse(body);
        Assert.Multiple(() =>
        {
            Assert.That(store.Calls, Is.GreaterThan(0), "lista je stvarno pozvala registrovano skladište rokova");
            Assert.That(json.RootElement.GetProperty("error").GetString(), Is.EqualTo("service_unavailable"));
            Assert.That(
                json.RootElement.GetProperty("correlationId").GetString(),
                Is.EqualTo(response.Headers.GetValues("X-Correlation-ID").Single()));
            Assert.That(json.RootElement.TryGetProperty("assignments", out _), Is.False);
            Assert.That(body, Does.Not.Contain(DevelopmentAssignmentData.OibAssignmentId.ToString()));
            Assert.That(body, Does.Not.Contain("IDeadlineExtensionStore"));
            Assert.That(body, Does.Not.Contain("Exception"));
            Assert.That(body, Does.Not.Contain("   at "));
        });
    }

    // Ponaša se kao UnavailableDeadlineExtensionStore tima 15 sa `main` (isti tekst greške), bez njegovog tipa.
    private sealed class UnavailableDeadlineStore : IDeadlineExtensionStore
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ValueTask<StudentDeadlineOverride?> GetAsync(
            Guid assignmentId,
            string studentId,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("Assignment port 'IDeadlineExtensionStore' is not available.");
        }

        public ValueTask SaveAsync(
            StudentDeadlineOverride deadlineOverride,
            DeadlineExtensionAuditEntry auditEntry,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Assignment port 'IDeadlineExtensionStore' is not available.");
    }

    private sealed class FixedSession(string token, Guid userId) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string value, CancellationToken ct = default)
            => Task.FromResult<ValidateSession?>(
                value == token ? new ValidateSession(Guid.NewGuid(), userId, AuthLevel.Active) : null);

        public Task<int> RevokeAllForUser(Guid ownerUserId, string reason, CancellationToken ct = default)
            => Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid ownerUserId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }
}
