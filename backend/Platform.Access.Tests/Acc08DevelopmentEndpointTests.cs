using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Antiforgery;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Platform.Access.Middleware;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;
using Platform.Api.Modules.Access.Api;
using Platform.Api.Modules.Access.Development;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Development;
using Platform.Access.Tests.Support;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class Acc08DevelopmentEndpointTests
{
    [Test]
    public void ACC08_DemoRegistrationWithoutSubjectProvider_ReturnsConfigurationError()
    {
        var services = new ServiceCollection();

        var result = services.AddAcc08DevelopmentEndpoints();

        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(services, Is.Empty);
    }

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
    public async Task ACC08_BlockedPersonaMapsToBlockedAccountState()
    {
        var provider = new Acc08DevelopmentSubjectProvider(new InnerSubjectProvider());

        var subject = await provider.GetSubjectAsync(DemoContext("blocked-student-a"));

        Assert.That(subject, Is.Not.Null);
        Assert.That(subject!.Id, Is.EqualTo(AccessDevelopmentSeed.BlockedStudentA.ToString("D")));
        Assert.That(subject.State, Is.EqualTo(AccountState.Blocked));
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

        Assert.That(Acc08DevelopmentEndpoints.Enabled(environment, configuration), Is.False);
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

        Assert.That(Acc08DevelopmentEndpoints.Enabled(new FakeEnvironment("Development"), configuration), Is.True);
        Assert.That(Acc08DevelopmentEndpoints.Enabled(new FakeEnvironment("Production"), configuration), Is.False);
    }

    [TestCase(true, typeof(InMemoryMembershipReader), typeof(InMemoryResourceDescriptorResolver))]
    [TestCase(false, typeof(DevelopmentLaboratoryMembershipReader), typeof(LaboratoryResourceAccessResolver))]
    public void ACC08_DemoHost_SelectsSourcesAndRoutesForFlag(
        bool enabled,
        Type membershipReaderType,
        Type descriptorResolverType)
    {
        var flag = enabled ? "true" : "false";
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting(Acc08DevelopmentEndpoints.DevelopmentSourcesKey, flag);
            });

        var services = factory.Services;
        var demoRoutes = services
            .GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<Acc08DevelopmentEndpointMetadata>() is not null)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(services.GetRequiredService<IConfiguration>()[Acc08DevelopmentEndpoints.DevelopmentSourcesKey],
                Is.EqualTo(flag));
            Assert.That(services.GetRequiredService<IMembershipReader>(), Is.InstanceOf(membershipReaderType));
            Assert.That(services.GetRequiredService<IResourceDescriptorResolver>(), Is.InstanceOf(descriptorResolverType));
            if (!enabled)
            {
                Assert.That(
                    services.GetServices<IResourceAttributeResolver>(),
                    Has.Some.InstanceOf<LaboratoryResourceAccessResolver>());
            }
            Assert.That(demoRoutes.Length > 0, Is.EqualTo(enabled));
        });
    }

    [Test]
    public void ACC08_ProductionHostWithDemoFlag_DoesNotRegisterDemoSourcesOrRoutes()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting(Acc08DevelopmentEndpoints.DevelopmentSourcesKey, "true");
            });

        var services = factory.Services;
        var demoRoutes = services
            .GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<Acc08DevelopmentEndpointMetadata>() is not null)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(services.GetRequiredService<IConfiguration>()[Acc08DevelopmentEndpoints.DevelopmentSourcesKey],
                Is.EqualTo("true"));
            Assert.That(services.GetRequiredService<IHostEnvironment>().IsProduction(), Is.True);
            Assert.That(services.GetRequiredService<IMembershipReader>(), Is.Not.InstanceOf<InMemoryMembershipReader>());
            Assert.That(services.GetRequiredService<IResourceDescriptorResolver>(),
                Is.Not.InstanceOf<InMemoryResourceDescriptorResolver>());
            Assert.That(services.GetServices<IResourceAttributeResolver>(),
                Has.None.InstanceOf<InMemoryResourceAttributeResolver>());
            Assert.That(demoRoutes, Is.Empty);
        });
    }

    [Test]
    public async Task ACC08_DevelopmentDemoWithoutSession_AllowsOwnerAndDeniesClassmate()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting(Acc08DevelopmentEndpoints.DevelopmentSourcesKey, "true");
                builder.UseSetting(AttemptEndpoints.EnabledSetting, "false");
            });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var attemptId = AccessDevelopmentSeed.AttemptA.Id;

        using var allowed = await client.PostAsync($"/api/acc08-demo/student-a/attempts/{attemptId}/submit", null);
        using var denied = await client.GetAsync($"/api/acc08-demo/student-b/attempts/{attemptId}");

        Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        var submission = await allowed.Content.ReadFromJsonAsync<JsonElement>();
        var refusal = await denied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Multiple(() =>
        {
            Assert.That(submission.GetProperty("outcome").GetString(), Is.EqualTo("Allow"));
            Assert.That(submission.GetProperty("action").GetString(), Is.EqualTo("attempt.submit"));
            Assert.That(submission.GetProperty("resource").GetProperty("id").GetString(), Is.EqualTo(attemptId));
            Assert.That(refusal.GetProperty("correlationId").GetString(),
                Is.EqualTo(denied.Headers.GetValues("X-Correlation-ID").Single()));
        });
    }

    [Test]
    public async Task ACC08_DevelopmentAssignments_UseStudentFactsAndFailClosed()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting(Acc08DevelopmentEndpoints.DevelopmentSourcesKey, "true");
                builder.UseSetting(AttemptEndpoints.EnabledSetting, "false");
            });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var resolver = factory.Services.GetServices<IResourceAttributeResolver>()
            .Single(source => source.ResourceType == "assignment");
        var decisions = factory.Services.GetRequiredService<Platform.Access.Contracts.IAccessDecision>();
        var extended = AccessDevelopmentSeed.AssignmentExtendedA;
        var studentA = new SubjectRef(AccessDevelopmentSeed.StudentA.ToString("D"), AccountState.Active);
        var studentB = new SubjectRef(AccessDevelopmentSeed.StudentB.ToString("D"), AccountState.Active);
        var ownerFacts = await resolver.ResolveAsync(extended, studentA, CancellationToken.None);
        var classmateFacts = await resolver.ResolveAsync(extended, studentB, CancellationToken.None);
        var request = new AccessRequest(studentB, AccessActions.AttemptCreate.Id, extended, "demo-assignment-deadline");
        var denied = await decisions.DecideAsync(request);
        var policies = factory.Services.GetRequiredService<IAccessPolicyRegistry>();
        Assert.That(policies.TryGet(request.Action, out var policy), Is.True);
        Assert.That(policy, Is.InstanceOf<IOutcomeAccessPolicy>());
        var policyResult = await ((IOutcomeAccessPolicy)policy!).EvaluateOutcomeAsync(request, CancellationToken.None);

        Assert.That(ownerFacts, Is.Not.Null);
        Assert.That(classmateFacts, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(ownerFacts!.CourseId, Is.EqualTo(AccessDevelopmentSeed.CourseA));
            Assert.That(classmateFacts!.CourseId, Is.EqualTo(ownerFacts.CourseId));
            var ownerDueAt = ownerFacts.Attributes[ResourceAttributeKeys.DueAtUtc].Value;
            var classmateDueAt = classmateFacts.Attributes[ResourceAttributeKeys.DueAtUtc].Value;
            Assert.That(ownerDueAt, Is.TypeOf<DateTimeOffset>());
            Assert.That(classmateDueAt, Is.TypeOf<DateTimeOffset>());
            if (ownerDueAt is DateTimeOffset ownerDueDate &&
                classmateDueAt is DateTimeOffset classmateDueDate)
            {
                Assert.That(ownerDueDate, Is.GreaterThan(classmateDueDate));
            }
            Assert.That(ownerFacts.Attributes[ResourceAttributeKeys.AttemptsUsed].Value, Is.EqualTo(1));
            Assert.That(classmateFacts.Attributes.ContainsKey(ResourceAttributeKeys.AttemptsUsed), Is.False);
            Assert.That(denied.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(denied.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
            Assert.That(policyResult.Trace.Steps, Does.Contain(
                new TraceStep("rule.attempt.create.deadline", TraceResult.Failed)));
        });

        var scenarios = new (string Persona, ResourceRef Assignment, HttpStatusCode Expected)[]
        {
            ("student-a", AccessDevelopmentSeed.AssignmentExtendedA, HttpStatusCode.OK),
            ("student-b", AccessDevelopmentSeed.AssignmentExtendedA, HttpStatusCode.Forbidden),
            ("student-a", AccessDevelopmentSeed.AssignmentLateStartA, HttpStatusCode.OK),
            ("student-a", AccessDevelopmentSeed.AssignmentAtLimitA, HttpStatusCode.Forbidden),
            ("student-a", AccessDevelopmentSeed.AssignmentArchivedA, HttpStatusCode.Forbidden),
            ("student-a", AccessDevelopmentSeed.AssignmentArchivedLabA, HttpStatusCode.Forbidden),
            ("student-a", AccessDevelopmentSeed.AssignmentMissingAttemptCountA, HttpStatusCode.Forbidden),
            ("student-a", AccessDevelopmentSeed.AssignmentIncompleteA, HttpStatusCode.Forbidden)
        };
        foreach (var (persona, assignment, expected) in scenarios)
        {
            using var response = await client.PostAsync($"/api/acc08-demo/{persona}/attempts/create/{assignment.Id}", null);
            Assert.That(response.StatusCode, Is.EqualTo(expected), $"{persona} on {assignment.Id}");
        }

        const string manage = "/api/acc08-demo/teacher-a/assignments/";
        using var activeCourse = await client.PutAsync($"{manage}{AccessDevelopmentSeed.AssignmentA.Id}/manage", null);
        using var archivedCourse = await client.PutAsync($"{manage}{AccessDevelopmentSeed.AssignmentArchivedCourse.Id}/manage", null);
        Assert.That(activeCourse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(archivedCourse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task ACC08_DemoRoutes_UseCentralAuthorizationWithIsolatedTestSources()
    {
        var audit = new RecordingAuditWriter();
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting(Acc08DevelopmentEndpoints.DevelopmentSourcesKey, "true");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IAccessAuditWriter>();
                    services.AddSingleton<IAccessAuditWriter>(audit);
                    services.RemoveAll<ISessionManager>();
                    services.AddSingleton<ISessionManager, ValidSessionManager>();
                    services.RemoveAll<IAntiforgery>();
                    services.AddSingleton<IAntiforgery, TestAntiforgery>();
                    services.RemoveAll<IAccessSubjectProvider>();
                    services.AddSingleton<IAccessSubjectProvider>(
                        new Acc08DevelopmentSubjectProvider(new InnerSubjectProvider()));

                    var memberships = new InMemoryMembershipReader();
                    var resources = new InMemoryResourceDescriptorResolver();
                    Assert.That(AccessDevelopmentSeed.Populate(memberships, resources).Error, Is.Null);

                    services.RemoveAll<IMembershipReader>();
                    services.AddSingleton<IMembershipReader>(memberships);
                    services.RemoveAll<IResourceDescriptorResolver>();
                    services.AddSingleton<IResourceDescriptorResolver>(resources);
                    services.RemoveAll<IResourceOwnershipResolver>();
                    services.AddSingleton<IResourceOwnershipResolver>(resources);
                    services.RemoveAll<IResourceAttributeResolver>();
                    foreach (var resolver in AccessDevelopmentSeed.CreateAttributeResolvers().RequireValue())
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

        var labScenarios = new (string Persona, ResourceRef Lab, HttpStatusCode Status)[]
        {
            ("student-a", AccessDevelopmentSeed.LabArchivedA, HttpStatusCode.Forbidden),
            ("student-b", AccessDevelopmentSeed.LabB, HttpStatusCode.Forbidden),
            ("teacher-b", AccessDevelopmentSeed.LabB, HttpStatusCode.OK)
        };
        foreach (var (persona, lab, status) in labScenarios)
        {
            using var response = await client.GetAsync($"/api/acc08-demo/{persona}/labs/{lab.Id}");
            Assert.That(response.StatusCode, Is.EqualTo(status), $"{persona} on {lab.Id}");
        }

        var ownAttempt = await client.GetAsync(
            "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000a1");
        Assert.That(ownAttempt.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var classmateAttempt = await client.GetAsync(
            "/api/acc08-demo/student-b/attempts/20000000-0000-0000-0000-0000000000a1");
        Assert.That(classmateAttempt.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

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

        var createAttemptInArchivedCourse = await client.PostAsync(
            $"/api/acc08-demo/student-a/attempts/create/{AccessDevelopmentSeed.AssignmentArchivedCourse.Id}",
            null);
        Assert.That(createAttemptInArchivedCourse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var historicalAttemptRead = await client.GetAsync(
            $"/api/acc08-demo/student-a/attempts/{AccessDevelopmentSeed.HistoricalAttemptOib2025.Id}");
        Assert.That(historicalAttemptRead.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var administratorCourseAttemptRead = await client.GetAsync(
            $"/api/acc08-demo/administrator/attempts/{AccessDevelopmentSeed.AttemptA.Id}");
        Assert.That(administratorCourseAttemptRead.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var blockedStudentAttemptRead = await client.GetAsync(
            $"/api/acc08-demo/blocked-student-a/attempts/{AccessDevelopmentSeed.AttemptA.Id}");
        Assert.That(blockedStudentAttemptRead.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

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

        var labId = AccessDevelopmentSeed.LabA.Id;
        var studentLab = await client.GetAsync(
            $"/api/acc08-demo/student-a/labs/{labId}");
        Assert.That(studentLab.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var ownCourseLab = await client.GetAsync($"/api/acc08-demo/teacher-a/labs/{labId}");
        using var otherCourseLab = await client.GetAsync($"/api/acc08-demo/teacher-b/labs/{labId}");
        Assert.That(ownCourseLab.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(otherCourseLab.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        var labDenial = await otherCourseLab.Content.ReadFromJsonAsync<JsonElement>();
        var labCorrelation = otherCourseLab.Headers.GetValues("X-Correlation-ID").Single();
        var labDecision = audit.Entries.Single(entry => entry.Request.CorrelationId == labCorrelation);
        Assert.Multiple(() =>
        {
            Assert.That(labDenial.GetProperty("correlationId").GetString(), Is.EqualTo(labCorrelation));
            Assert.That(labDecision.Request.Subject?.Id, Is.EqualTo(AccessDevelopmentSeed.TeacherB.ToString("D")));
            Assert.That(labDecision.Request.Resource, Is.EqualTo(AccessDevelopmentSeed.LabA));
            Assert.That(labDecision.Request.Action, Is.EqualTo(AccessActions.LabRead.Id));
            Assert.That(labDecision.Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(labDecision.Decision.DenialReason, Is.EqualTo(AccessDenialReason.NotPermitted));
        });

        var teacherManageLab = await client.PutAsync(
            $"/api/acc08-demo/teacher-a/labs/{labId}/draft",
            null);
        Assert.That(teacherManageLab.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var studentManageLab = await client.PutAsync(
            $"/api/acc08-demo/student-a/labs/{labId}/draft",
            null);
        Assert.That(studentManageLab.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var teacherPublishLab = await client.PostAsync(
            $"/api/acc08-demo/teacher-a/labs/{labId}/publish",
            null);
        Assert.That(teacherPublishLab.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var studentPublishLab = await client.PostAsync(
            $"/api/acc08-demo/student-a/labs/{labId}/publish",
            null);
        Assert.That(studentPublishLab.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var teacherCriteria = await client.GetAsync(
            $"/api/acc08-demo/teacher-a/labs/{labId}/criteria");
        Assert.That(teacherCriteria.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var studentCriteria = await client.GetAsync(
            $"/api/acc08-demo/student-a/labs/{labId}/criteria");
        Assert.That(studentCriteria.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var unknownPersona = await client.GetAsync(
            "/api/acc08-demo/unknown/attempts/20000000-0000-0000-0000-0000000000a1");
        Assert.That(unknownPersona.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static DefaultHttpContext DemoContext(string persona)
    {
        var context = new DefaultHttpContext();
        context.Request.RouteValues["persona"] = persona;
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new Acc08DevelopmentEndpointMetadata()), "acc08-demo"));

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
