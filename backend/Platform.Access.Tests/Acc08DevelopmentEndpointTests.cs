using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Antiforgery;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.AspNet;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Models.Identity;
using Platform.Api.Modules.Access.Development;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Development;
using Platform.Api.Services.Identity;
using Platform.Identity.Enums;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class Acc08DevelopmentEndpointTests
{
    private sealed class ValidSessionManager : ISessionManager
    {
        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
            Task.FromResult<ValidateSession?>(
                new ValidateSession(Guid.NewGuid(), Guid.NewGuid(), AuthLevel.Active));

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }

    private sealed class TestAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => Tokens();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => Tokens();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }

        private static AntiforgeryTokenSet Tokens() =>
            new("test-cookie", "test-request", "__RequestVerificationToken", "X-CSRF-TOKEN");
    }

    private sealed class InnerSubjectProvider : IAccessSubjectProvider
    {
        public SubjectRef? Subject { get; init; }

        public ValueTask<SubjectRef?> GetSubjectAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Subject);
    }

    [Test]
    public async Task ACC08_ValidPersonaMapsToSeedAccount()
    {
        var inner = new InnerSubjectProvider
        {
            Subject = new SubjectRef("99999999-9999-9999-9999-999999999999", AccountState.Active)
        };
        var provider = new Acc08DevelopmentSubjectProvider(inner);
        var context = DemoContext("student-a");

        var subject = await provider.GetSubjectAsync(context);

        Assert.That(subject, Is.Not.Null);
        Assert.That(subject!.Id, Is.EqualTo(AccessDevelopmentSeed.StudentA.ToString("D")));
        Assert.That(subject.State, Is.EqualTo(AccountState.Active));
    }

    [Test]
    public async Task ACC08_InvalidPersonaReturnsNoSubject()
    {
        var provider = new Acc08DevelopmentSubjectProvider(new InnerSubjectProvider());
        var subject = await provider.GetSubjectAsync(DemoContext("unknown-persona"));

        Assert.That(subject, Is.Null);
    }

    [Test]
    public async Task ACC08_NonDemoRouteFallsBackToInnerProvider()
    {
        var innerSubject = new SubjectRef("99999999-9999-9999-9999-999999999999", AccountState.Active);

        var provider = new Acc08DevelopmentSubjectProvider(new InnerSubjectProvider
        {
            Subject = innerSubject
        });
        var context = new DefaultHttpContext();
        context.SetEndpoint(new Endpoint(
            null,
            new EndpointMetadataCollection(),
            "non-demo"));

        var subject = await provider.GetSubjectAsync(context);

        Assert.That(subject, Is.SameAs(innerSubject));
    }

    [TestCase("false")]
    [TestCase("0")]
    [TestCase("yes")]
    [TestCase("")]
    [TestCase(null)]
    public void ACC08_DemoDisabledWithoutExplicitTrue(string? flag)
    {
        var environment = new FakeEnvironment("Development");
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(flag is null ? new Dictionary<string, string?>() : new Dictionary<string, string?>
                {
                    [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = flag
                })
            .Build();

        Assert.That( Acc08DevelopmentEndpoints.Enabled(environment, configuration), Is.False);
    }

    [Test]
    public void ACC08_DemoEnabledOnlyInDevelopmentWithFlag()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = "TRUE"
            })
            .Build();

        Assert.That( Acc08DevelopmentEndpoints.Enabled(new FakeEnvironment("Development"), configuration),Is.True);
        Assert.That( Acc08DevelopmentEndpoints.Enabled(new FakeEnvironment("Production"), configuration), Is.False);
    }

    [Test]
    public void ACC08_DemoRoutes_AreNotMappedOutsideDevelopmentOrWithoutFlag()
    {
        Assert.That(
            Acc08DevelopmentEndpoints.Enabled(
                new FakeEnvironment("Production"),
                new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = "true"
                    })
                    .Build()),
            Is.False);

        using var noFlag = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = "false"
                    }));
            });

        Assert.That(
            noFlag.Services.GetRequiredService<IMembershipReader>(),
            Is.InstanceOf<DevelopmentLaboratoryMembershipReader>());
        Assert.That(
            noFlag.Services.GetRequiredService<IResourceDescriptorResolver>(),
            Is.InstanceOf<DevelopmentLaboratoryResourceDescriptorResolver>());

        var noFlagRoutes = noFlag.Services
            .GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Where(route => route?.StartsWith("/api/acc08-demo/", StringComparison.Ordinal) == true)
            .ToArray();

        Assert.That(noFlagRoutes, Is.Empty);
    }

    [Test]
    public void ACC08_DemoHostKeepsItsMembershipAndResourceRegistrations()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = "true"
                    }));
            });

        Assert.That(
            factory.Services.GetRequiredService<IMembershipReader>(),
            Is.InstanceOf<DevelopmentLaboratoryMembershipReader>());
        Assert.That(
            factory.Services.GetRequiredService<IResourceDescriptorResolver>(),
            Is.InstanceOf<DevelopmentLaboratoryResourceDescriptorResolver>());
    }

    [Test]
    public async Task ACC08_DemoRoutes_UseCentralAuthorizationWithIsolatedTestSources()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = "true"
                    }));
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ISessionManager>();
                    services.AddSingleton<ISessionManager, ValidSessionManager>();
                    services.RemoveAll<IAntiforgery>();
                    services.AddSingleton<IAntiforgery, TestAntiforgery>();
                    services.RemoveAll<IAccessSubjectProvider>();
                    services.AddSingleton<IAccessSubjectProvider>(
                        new Acc08DevelopmentSubjectProvider(new InnerSubjectProvider()));

                    var memberships = new InMemoryMembershipReader();
                    var resources = new InMemoryResourceDescriptorResolver();
                    AccessDevelopmentSeed.Populate(memberships, resources);

                    services.RemoveAll<IMembershipReader>();
                    services.AddSingleton<IMembershipReader>(memberships);
                    services.RemoveAll<IResourceDescriptorResolver>();
                    services.AddSingleton<IResourceDescriptorResolver>(resources);
                    services.RemoveAll<IResourceOwnershipResolver>();
                    services.AddSingleton<IResourceOwnershipResolver>(resources);
                    services.RemoveAll<IResourceAttributeResolver>();
                    foreach (var resolver in AccessDevelopmentSeed.CreateAttributeResolvers())
                    {
                        services.AddSingleton<IResourceAttributeResolver>(resolver);
                    }
                });
            });
        Assert.That(
            factory.Services.GetRequiredService<IMembershipReader>(),
            Is.InstanceOf<InMemoryMembershipReader>());
        Assert.That(
            factory.Services.GetRequiredService<IResourceDescriptorResolver>(),
            Is.InstanceOf<InMemoryResourceDescriptorResolver>());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}=test-session");

        var ownAttempt = await client.GetAsync(
            "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000a1");
        Assert.That(ownAttempt.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var otherCourse = await client.GetAsync(
            "/api/acc08-demo/student-b/attempts/20000000-0000-0000-0000-0000000000a1");
        Assert.That(otherCourse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var formerStudent = await client.GetAsync(
            "/api/acc08-demo/former-student-a/attempts/20000000-0000-0000-0000-0000000000c1");
        Assert.That(formerStudent.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var ownCourseTeacher = await client.GetAsync(
            "/api/acc08-demo/teacher-a/attempts/20000000-0000-0000-0000-0000000000a3/course");
        Assert.That(ownCourseTeacher.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var otherCourseTeacher = await client.GetAsync(
            "/api/acc08-demo/teacher-b/attempts/20000000-0000-0000-0000-0000000000a3/course");
        Assert.That(otherCourseTeacher.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var delegatedReview = await client.GetAsync(
            "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a3/review");
        Assert.That(delegatedReview.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var undelegatedSubmit = await client.PostAsync(
            "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a1/submit",
            null);
        Assert.That(undelegatedSubmit.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var createAttempt = await client.PostAsync(
            "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000a1",
            null);
        Assert.That(createAttempt.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var teacherCreateAttempt = await client.PostAsync(
            "/api/acc08-demo/teacher-a/attempts/create/10000000-0000-0000-0000-0000000000a1",
            null);
        Assert.That(teacherCreateAttempt.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var ownAssignment = await client.GetAsync(
            "/api/acc08-demo/student-a/assignments/10000000-0000-0000-0000-0000000000a1/own");
        Assert.That(ownAssignment.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var foreignAssignment = await client.GetAsync(
            "/api/acc08-demo/student-b/assignments/10000000-0000-0000-0000-0000000000a1/own");
        Assert.That(foreignAssignment.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var manageAssignment = await client.PutAsync(
            "/api/acc08-demo/teacher-a/assignments/10000000-0000-0000-0000-0000000000a1/manage",
            null);
        Assert.That(manageAssignment.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var studentManageAssignment = await client.PutAsync(
            "/api/acc08-demo/student-a/assignments/10000000-0000-0000-0000-0000000000a1/manage",
            null);
        Assert.That(studentManageAssignment.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var studentLab = await client.GetAsync(
            "/api/acc08-demo/student-a/labs/44444444-4444-4444-4444-444444444444");
        Assert.That(studentLab.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var teacherManageLab = await client.PutAsync(
            "/api/acc08-demo/teacher-a/labs/44444444-4444-4444-4444-444444444444/draft",
            null);
        Assert.That(teacherManageLab.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var studentManageLab = await client.PutAsync(
            "/api/acc08-demo/student-a/labs/44444444-4444-4444-4444-444444444444/draft",
            null);
        Assert.That(studentManageLab.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var teacherPublishLab = await client.PostAsync(
            "/api/acc08-demo/teacher-a/labs/44444444-4444-4444-4444-444444444444/publish",
            null);
        Assert.That(teacherPublishLab.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var studentPublishLab = await client.PostAsync(
            "/api/acc08-demo/student-a/labs/44444444-4444-4444-4444-444444444444/publish",
            null);
        Assert.That(studentPublishLab.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var teacherCriteria = await client.GetAsync(
            "/api/acc08-demo/teacher-a/labs/44444444-4444-4444-4444-444444444444/criteria");
        Assert.That(teacherCriteria.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var studentCriteria = await client.GetAsync(
            "/api/acc08-demo/student-a/labs/44444444-4444-4444-4444-444444444444/criteria");
        Assert.That(studentCriteria.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var unknownPersona = await client.GetAsync(
            "/api/acc08-demo/unknown/attempts/20000000-0000-0000-0000-0000000000a1");
        Assert.That(unknownPersona.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static DefaultHttpContext DemoContext(string persona)
    {
        var context = new DefaultHttpContext();
        context.Request.RouteValues["persona"] = persona;
        context.SetEndpoint(new Endpoint( null, new EndpointMetadataCollection(new Acc08DevelopmentEndpointMetadata()),"acc08-demo"));
        
        return context;
    }

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Platform.Access.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
