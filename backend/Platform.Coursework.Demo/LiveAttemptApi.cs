using FluentResults;
using System.Collections.Frozen;
using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Membership;
using PortStatus = Platform.Api.Modules.Access.PortStatus;
using Platform.Api.Modules.Access.Integration;

namespace Platform.Coursework.Demo;

/// <summary>Starts the actual API entry point on Kestrel in the isolated demo child.</summary>
internal sealed class LiveAttemptApi(Uri stubAddress, byte[] stubPin, IMembershipReader memberships)
    : WebApplicationFactory<global::Program>
{
    public const string ChildArgument = "--attempt-api-child";

    public static async Task<int> RunAsync()
    {
        // Only the isolated launcher supplies these demonstration fixtures.
        var rawPin = Environment.GetEnvironmentVariable("COURSEWORK_DEMO_ATT_PIN");
        if (!Uri.TryCreate(Environment.GetEnvironmentVariable("CourseworkAttempts__ProviderBaseUrl"), UriKind.Absolute, out var address) ||
            address is not { Scheme: "https", Host: "127.0.0.1" } || rawPin is not { Length: 64 } || !rawPin.All(Uri.IsHexDigit) ||
            !TryDemoId("COURSEWORK_DEMO_COURSE", out var course) ||
            !TryDemoId("COURSEWORK_DEMO_OWNER", out var owner) ||
            !TryDemoId("COURSEWORK_DEMO_OTHER_STUDENT", out var other) ||
            !TryDemoId("COURSEWORK_DEMO_DRAFT", out var draftId))
        {
            Console.Error.WriteLine("Start the attempt demo using the isolated launcher.");
            return 2;
        }
        var pin = Convert.FromHexString(rawPin);
        var memberships = new InMemoryMembershipReader();
        foreach (var id in new[] { owner, other })
            memberships.Set(new CourseMembership(id, course, CourseRole.Student,
                MembershipStatus.Active, Array.Empty<string>().ToFrozenSet(StringComparer.Ordinal)));

        await using var factory = new LiveAttemptApi(address, pin, memberships);
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps()));
        factory.StartServer();

        // Warm the same named HTTP handler and the stub's metadata route before the
        // first access decision has to load them within the normal policy timeout.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<HttpAttemptStore>();
            var probe = await store.FindAttemptAsync(draftId);
            if (probe.Status != PortStatus.Ok || probe.Value?.Id != draftId)
            {
                Console.WriteLine($"ATT_DEMO_DIAG metadata_{probe.Status}");
                return 1;
            }
        }
        var apiAddress = factory.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();
        Console.WriteLine($"ATT_DEMO_READY {apiAddress}");
        var stopping = factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stopping.Register(() => stopped.TrySetResult());
        await stopped.Task;
        return 0;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseContentRoot(Directory.GetCurrentDirectory());
        builder.ConfigureServices(services =>
        {
            // Only this demo host substitutes the shared membership provider and pins the stub certificate.
            // The API still sends requests through the real HttpAttemptStore and checks real Identity sessions.
            services.Replace(ServiceDescriptor.Singleton(memberships));
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddHttpClient<HttpAttemptStore>()
                .ConfigurePrimaryHttpMessageHandler(() => LoopbackTls.CreateHandler(stubAddress.Port, stubPin))
                .AddHttpMessageHandler(() => new AttemptTransportDiagnostics());
        });
    }

    private sealed class AttemptTransportDiagnostics : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var sent = await Result.Try<HttpResponseMessage>(() => base.SendAsync(request, ct));
            if (sent.ValueOrDefault is not { } response)
            {
                Console.WriteLine("ATT_DEMO_DIAG att_transport_unavailable");
                return new(HttpStatusCode.ServiceUnavailable);
            }
            Console.WriteLine($"ATT_DEMO_DIAG att_http_{(int)response.StatusCode}");
            return response;
        }
    }

    private static bool TryDemoId(string key, out Guid id)
        => Guid.TryParse(Environment.GetEnvironmentVariable(key), out id) && id != Guid.Empty;
}
