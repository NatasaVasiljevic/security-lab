using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NUnit.Framework;
using Platform.Access.Application.Services;
using Platform.Access.Middleware;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Kt1;

namespace Platform.Kt1.Tests;

[TestFixture]
public class AccessIntegrationTests
{
    [Test]
    public void EveryKt1RouteHasExactlyOneRegisteredActionAndNoLegacyMarker()
    {
        using var factory = new Kt1Factory();
        using var client = factory.CreateClient();
        var catalog = factory.Services.GetRequiredService<IActionCatalog>();
        var policies = factory.Services.GetRequiredService<IAccessPolicyRegistry>();
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(e => e.Metadata.GetMetadata<Kt1EndpointMetadata>() is not null).ToArray();
        Assert.That(routes, Has.Length.EqualTo(9));
        foreach (var endpoint in routes)
        {
            var requirements = endpoint.Metadata.GetOrderedMetadata<IAccessRequirementMetadata>();
            Assert.That(requirements, Has.Count.EqualTo(1), endpoint.DisplayName);
            var action = requirements[0].Action;
            Assert.That(action, Does.StartWith("kt1."));
            Assert.That(catalog.TryGet(action, out var definition), Is.True);
            Assert.That(policies.TryGet(action, out _), Is.True);
            Assert.That(definition!.ResourceType, Is.EqualTo(requirements[0].ResourceType));
            Assert.That(definition.Scope, Is.EqualTo(requirements[0].ResourceType is null ? ActionScope.Public : ActionScope.Course));
#pragma warning disable CS0618
            Assert.That(endpoint.Metadata.GetMetadata<PublicEndpointMetadata>(), Is.Null);
            Assert.That(endpoint.Metadata.GetMetadata<DelegatedAuthorizationAttribute>(), Is.Null);
#pragma warning restore CS0618
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GlobalCentralDenialOrFailureStopsHttpAndDirectServiceDraftWrites(bool providerUnavailable)
    {
        var calls = new ConcurrentQueue<AccessRequest>();
        var warnings = FakeLogCollector.Create(new FakeLogCollectorOptions());
        var audit = new RecordingCentralAudit();
        using var baseline = new Kt1Factory();
        using var factory = baseline.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAccessDecision>();
            services.AddSingleton<IAccessDecision>(sp => new ObservedDecision(
                ActivatorUtilities.CreateInstance<DefaultDenyAccessDecision>(sp), calls, providerUnavailable));
            services.AddSingleton<ILogger<Kt1AccessContractMiddleware>>(new FakeLogger<Kt1AccessContractMiddleware>(warnings));
            services.RemoveAll<IAccessAuditWriter>();
            services.AddSingleton<IAccessAuditWriter>(audit);
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Kt1-Demo", "1");
        Assert.That((await client.PostAsync("/api/kt1/session/ana", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var path = $"/api/kt1/attempts/{DemoStore.DraftAttempt}/answer";
        using var response = await client.PutAsJsonAsync(path, new UpdateDraftRequest("must not persist", 1));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<AttemptService>();
        Assert.That((await service.Execute(DemoStore.Ana, DemoStore.DraftAttempt,
            new("also denied", 1), "direct-service")).Status, Is.EqualTo(404));
        var writes = calls.Where(c => c.Action == Kt1AccessActions.Central(AttemptPolicy.Update)).ToArray();
        Assert.That(writes, Has.Length.EqualTo(2));
        Assert.That(writes.All(c => c.Subject?.Id == DemoStore.Ana.ToString("D") &&
            c.Resource == new ResourceRef("attempt", DemoStore.DraftAttempt.ToString("D"))), Is.True);
        var store = factory.Services.GetRequiredService<DemoStore>();
        Assert.That(store.FindAttempt(DemoStore.DraftAttempt).Value!.Version, Is.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(warnings.GetSnapshot().Any(entry => entry.Level == LogLevel.Warning &&
                entry.Message.StartsWith("KT1 central decision failed", StringComparison.Ordinal) &&
                entry.GetStructuredStateValue("CorrelationId") == correlation), Is.EqualTo(providerUnavailable));
            Assert.That(audit.Entries.Count(entry => entry.Request.CorrelationId == correlation &&
                entry.Request.Action == Kt1AccessActions.Central(AttemptPolicy.Update) &&
                entry.Decision.DenialReason == AccessDenialReason.PolicyError), Is.EqualTo(providerUnavailable ? 1 : 0));
            Assert.That(store.Events.Where(entry => entry.CorrelationId == "direct-service").Select(entry => entry.Reason),
                Is.EqualTo(new[] { providerUnavailable ? "DECISION_UNAVAILABLE" : "ACCESS_DENIED" }));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ForgedHeadersAndInvalidCookieCannotAuthenticateKt1(bool write)
    {
        using var factory = new Kt1Factory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Kt1-Demo", "1");
        client.DefaultRequestHeaders.Add("X-Test-User", $"{DemoStore.Ana}:Administrator");
        client.DefaultRequestHeaders.Add("X-Stub-User", DemoStore.Ana.ToString());
        client.DefaultRequestHeaders.Add("X-Account-Id", DemoStore.Ana.ToString());
        client.DefaultRequestHeaders.Add("Cookie", "SecurityLab.CourseworkKt1=forged");
        var path = $"/api/kt1/attempts/{DemoStore.DraftAttempt}";
        var response = write ? await client.PutAsJsonAsync(path + "/answer", new UpdateDraftRequest("denied", 1))
            : await client.GetAsync(path);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(factory.Services.GetRequiredService<DemoStore>().FindAttempt(DemoStore.DraftAttempt).Value!.Version,
            Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationDuringCentralDecisionStopsDirectServiceDraftWrite()
    {
        using var cancellation = new CancellationTokenSource();
        using var baseline = new Kt1Factory();
        using var factory = baseline.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAccessDecision>();
            services.AddSingleton<IAccessDecision>(new DecisionThatCancelsRequest(cancellation));
        }));
        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<AttemptService>();

        var result = await service.Execute(
            DemoStore.Ana, DemoStore.DraftAttempt, new("must not persist", 1), "cancelled-service", cancellation.Token);
        Assert.That(result.Status, Is.EqualTo(404));
        Assert.That(factory.Services.GetRequiredService<DemoStore>().FindAttempt(DemoStore.DraftAttempt).Value!.Version,
            Is.EqualTo(1));
    }

    [Test]
    public async Task LogoutRemovesKt1IdentityAndUnknownSyntheticActionsStayDenied()
    {
        using var factory = new Kt1Factory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Kt1-Demo", "1");
        Assert.That((await client.PostAsync("/api/kt1/session/ana", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetAsync($"/api/kt1/attempts/{DemoStore.AnaAttempt}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.PostAsync("/api/kt1/logout", null)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await client.GetAsync($"/api/kt1/attempts/{DemoStore.AnaAttempt}")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var decision = await factory.Services.GetRequiredService<IAccessDecision>().DecideAsync(new(
            new(DemoStore.Admin.ToString(), AccountState.Active), "kt1.attempt.delete",
            new("attempt", DemoStore.AnaAttempt.ToString()), "unknown-kt1"));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.UnknownAction));
    }

    [TestCase("ana", HttpStatusCode.OK, AuditWriteStatus.Recorded)]
    [TestCase(null, HttpStatusCode.Unauthorized)]
    [TestCase("marko", HttpStatusCode.NotFound)]
    [TestCase("ana", HttpStatusCode.OK)]
    public async Task DiagnosticAuditStatusDoesNotChangeKt1AccessResponse(string? persona, HttpStatusCode expectedStatus,
        AuditWriteStatus status = AuditWriteStatus.Unavailable)
    {
        var warnings = FakeLogCollector.Create(new FakeLogCollectorOptions());
        using var baseline = new Kt1Factory();
        using var factory = baseline.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILogger<Kt1AccessContractMiddleware>>(new FakeLogger<Kt1AccessContractMiddleware>(warnings));
                services.AddSingleton<ILogger<AttemptService>>(new FakeLogger<AttemptService>(warnings));
                services.RemoveAll<ISecurityAudit>();
                services.AddSingleton<ISecurityAudit>(new FixedSecurityAudit(status));
            });
        });
        using var client = factory.CreateClient();
        if (persona is not null)
        {
            client.DefaultRequestHeaders.Add("X-Kt1-Demo", "1");
            using var login = await client.PostAsync($"/api/kt1/session/{persona}", null);
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        using var response = await client.GetAsync($"/api/kt1/attempts/{DemoStore.AnaAttempt}");

        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));
        var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
        var recorded = warnings.GetSnapshot().Any(entry =>
            entry.Level == LogLevel.Warning &&
            entry.GetStructuredStateValue("AuditStatus") == status.ToString() &&
            entry.GetStructuredStateValue("CorrelationId") == correlation);
        Assert.That(recorded, Is.EqualTo(status != AuditWriteStatus.Recorded));
    }

    [Test]
    public void Kt1RegistrationMustPrecedeCentralCatalogFreeze()
    {
        var services = new ServiceCollection();
        services.AddAccessControl();
        services.AddCourseworkKt1();

        using var provider = services.BuildServiceProvider();
        Assert.That(provider.ValidateAccessConfiguration().Error?.Code, Is.EqualTo(AccessErrorCode.RegistrationClosed));
    }

    private sealed class FixedSecurityAudit(AuditWriteStatus status) : ISecurityAudit
    {
        public ValueTask<AuditWriteStatus> WriteAsync(SecurityEvent entry, CancellationToken ct = default) =>
            ValueTask.FromResult(status);
    }

    private sealed class RecordingCentralAudit : IAccessAuditWriter
    {
        public ConcurrentQueue<(AccessRequest Request, AccessDecision Decision)> Entries { get; } = new();

        public ValueTask WriteAsync(AccessRequest request, AccessDecision decision, CancellationToken cancellationToken = default)
        {
            Entries.Enqueue((request, decision));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ObservedDecision(IAccessDecision inner, ConcurrentQueue<AccessRequest> calls, bool providerUnavailable) : IAccessDecision
    {
        public ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default)
        {
            calls.Enqueue(request);
            if (request.Action != Kt1AccessActions.Central(AttemptPolicy.Update))
                return inner.DecideAsync(request, cancellationToken);
            return providerUnavailable
                ? ValueTask.FromCanceled<AccessDecision>(new CancellationToken(canceled: true))
                : ValueTask.FromResult(AccessDecision.Deny(AccessDenialReason.PolicyDenied, request.CorrelationId));
        }
    }

    private sealed class DecisionThatCancelsRequest(CancellationTokenSource cancellation) : IAccessDecision
    {
        public ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            return ValueTask.FromResult(AccessDecision.Allow("test-policy", request.CorrelationId));
        }
    }
}
