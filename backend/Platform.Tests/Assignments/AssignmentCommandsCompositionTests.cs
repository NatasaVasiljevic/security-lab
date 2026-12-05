// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Access.Middleware;
using Platform.Api.Modules.Assignments.Commands;
using Platform.Api.Modules.AssignmentsAccess;
using Platform.Assignments.Contracts;

namespace Platform.Tests.Assignments;

// Host composition of the assignment commands: the real Development host, nothing replaced.
// The authorization ports are the real adapters of member 4 (AddAssignmentsAccess). They still fail closed for
// invalid input (ACC-05). The stores of member 1 are not registered yet, so they stay unavailable and nothing is
// kept in memory.
[TestFixture]
public sealed class AssignmentCommandsCompositionTests
{
    private HostFactory _factory = null!;

    [OneTimeSetUp]
    public void SetUp() => _factory = new HostFactory();

    [OneTimeTearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task AuthorizationPorts_AreTheRealAdapters_AndStoresAreUnavailable()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;

        var start = services.GetRequiredService<IStartAttemptAuthorization>();
        var extend = services.GetRequiredService<IDeadlineExtensionAuthorization>();

        var canStart = await start.CanStartAsync("student", Guid.NewGuid(), "course");
        var canExtend = await extend.CanExtendAsync("teacher", Guid.NewGuid(), "course");

        Assert.Multiple(() =>
        {
            Assert.That(start, Is.TypeOf<AccessStartAttemptAuthorization>());
            Assert.That(extend, Is.TypeOf<AccessDeadlineExtensionAuthorization>());
            Assert.That(canStart, Is.False);
            Assert.That(canExtend, Is.False);
            Assert.That(services.GetRequiredService<IAttemptStore>(), Is.TypeOf<UnavailableAttemptStore>());
            Assert.That(services.GetRequiredService<IDeadlineExtensionStore>(), Is.TypeOf<UnavailableDeadlineExtensionStore>());
        });
    }

    [Test]
    public void UnavailableStores_Throw_SoTheApiAnswers503()
    {
        Assert.ThrowsAsync<AssignmentPortUnavailableException>(async () =>
            await new UnavailableAttemptStore().TryStartAsync(Guid.NewGuid(), "s", "r", 1, Guid.NewGuid()));
        Assert.ThrowsAsync<AssignmentPortUnavailableException>(async () =>
            await new UnavailableDeadlineExtensionStore().GetAsync(Guid.NewGuid(), "s"));
    }

    [Test]
    public async Task AuditPortOfTheUseCase_IsTheAuditAdapter()
    {
        await using var scope = _factory.Services.CreateAsyncScope();

        Assert.That(
            scope.ServiceProvider.GetRequiredService<IDeadlineExtensionAuditWriter>(),
            Is.TypeOf<AssignmentAuditWriter>());
    }

    // Each command route requires exactly its own Access action (central ACC-05 middleware).
    [TestCase("api/assignments/{id:guid}/attempts", AssignmentCommandActions.AttemptStart)]
    [TestCase("api/assignments/{id:guid}/deadline-extensions", AssignmentCommandActions.DeadlineExtend)]
    public void Route_RequiresItsAccessAction_AndIsPostOnly(string pattern, string action)
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => string.Equals(e.RoutePattern.RawText?.TrimStart('/'), pattern, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.That(endpoints, Has.Count.EqualTo(1));
        var endpoint = endpoints[0];
        Assert.That(endpoint.Metadata.GetMetadata<IAccessRequirementMetadata>()?.Action, Is.EqualTo(action));
        Assert.That(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods, Is.EqualTo(new[] { "POST" }));
    }

    [TestCase("2031-01-01T00:00:00Z", true)]
    [TestCase("2031-01-01T00:00:00.1234567+02:00", true)]
    [TestCase("2031-01-01T00:00Z", true)]
    [TestCase("2031-01-01T00:00:00", false)]   // no zone: the browser would decide it (OPS-09)
    [TestCase("2031-01-01", false)]
    [TestCase("01/01/2031 00:00:00 +00:00", false)]
    [TestCase("2031-01-01T00:00:00Z\n", false)]
    [TestCase(null, false)]
    public void TryParseDeadline_RequiresIsoWithZone(string? value, bool expected) =>
        Assert.That(AssignmentCommandInput.TryParseDeadline(value, out _), Is.EqualTo(expected));

    private sealed class HostFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureLogging(logging => logging.ClearProviders());
        }
    }
}