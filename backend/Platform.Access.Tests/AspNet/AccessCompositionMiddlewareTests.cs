using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Access.Middleware;
using Platform.Access.Application.Options;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests.AspNet;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class AccessCompositionMiddlewareTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CourseId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherOwnerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OwnerAttemptId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ForeignAttemptId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid G7AttemptId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid AssignmentId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private sealed class TestMembershipReader : IMembershipReader
    {
        private int callCount;

        public ValueTask<CourseMembership?> GetAsync(
            Guid accountId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref callCount);
            var membership = call switch
            {
                1 => Member(CourseRole.Assistant, MembershipStatus.Active, AccessActions.AttemptReview.Id),
                2 => Member(CourseRole.Assistant, MembershipStatus.Suspended, AccessActions.AttemptReview.Id),
                _ => Member(CourseRole.Student, MembershipStatus.Active)
            };
            return ValueTask.FromResult<CourseMembership?>(membership);
        }

        private static CourseMembership Member(
            CourseRole role,
            MembershipStatus status,
            params string[] delegated) =>
            new(
                AccountId,
                CourseId,
                role,
                status,
                delegated.ToHashSet(StringComparer.Ordinal));
    }

    private sealed class FixedSubjectProvider : IAccessSubjectProvider
    {
        public ValueTask<SubjectRef?> GetSubjectAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<SubjectRef?>(
                new SubjectRef(AccountId.ToString("D"), AccountState.Active));
    }

    private sealed class RecordingAuditWriter : IAccessAuditWriter
    {
        public List<(AccessRequest Request, AccessDecision Decision)> Writes { get; } = [];

        public ValueTask WriteAsync(
            AccessRequest request,
            AccessDecision decision,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((request, decision));
            return ValueTask.CompletedTask;
        }

        public ValueTask WriteAsync(
            AccessRequest request,
            AccessDecision decision,
            DecisionTrace trace,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((request, decision));
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public async Task MiddlewareUsesAccessCompositionAndKeepsDenialsUniform()
    {
        var resources = new InMemoryResourceDescriptorResolver();
        var attributes = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();
        var assignmentAttributes = InMemoryResourceAttributeResolver.Create("assignment").RequireValue();
        AddAttempt(OwnerAttemptId, AccountId, "InProgress");
        AddAttempt(ForeignAttemptId, OtherOwnerId, "InProgress");
        AddAttempt(G7AttemptId, AccountId, "AwaitingManualReview");
        var assignment = new ResourceRef("assignment", AssignmentId.ToString("D"));
        resources.SetCourse(assignment, CourseId);
        Assert.That(assignmentAttributes.Set(new ResourceDescriptor(
            assignment.Type,
            assignment.Id,
            CourseId,
            AccountId,
            ResourceAttributeKeys.AssignmentStatuses.Active,
            new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
            {
                [ResourceAttributeKeys.CourseStatus] = AttributeValue.Of(
                    ResourceAttributeKeys.CourseStatuses.Active),
                [ResourceAttributeKeys.Availability] = AttributeValue.Of(
                    ResourceAttributeKeys.AssignmentAvailabilities.Available),
                [ResourceAttributeKeys.DueAtUtc] = AttributeValue.Of(Now.AddHours(1)),
                [ResourceAttributeKeys.AttemptsUsed] = AttributeValue.Of(1),
                [ResourceAttributeKeys.MaxAttempts] = AttributeValue.Of(3)
            })).Error, Is.Null);
        var audit = new RecordingAuditWriter();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IMembershipReader, TestMembershipReader>();
        builder.Services.AddSingleton<IResourceDescriptorResolver>(resources);
        builder.Services.AddSingleton<IResourceOwnershipResolver>(resources);
        builder.Services.AddSingleton<IResourceAttributeResolver>(attributes);
        builder.Services.AddSingleton<IResourceAttributeResolver>(assignmentAttributes);
        builder.Services.AddSingleton<TimeProvider>(new ManualTimeProvider(Now));
        builder.Services.AddSingleton<IAccessSubjectProvider, FixedSubjectProvider>();
        builder.Services.AddSingleton<IAccessAuditWriter>(audit);
        builder.Services.AddSingleton(new AccessConfigurationOptions { RequirePolicyCoverage = false });
        builder.Services.AddDefaultContextualRules();
        builder.Services.AddAccessControl();

        var app = builder.Build();
        var handlerCalls = 0;
        app.UseRouting();
        app.UseAccessControl();
        app.MapPost("/attempts/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptSubmit.Id, "attempt", "id");
        app.MapGet("/attempt-reviews/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptReview.Id, "attempt", "id");
        app.MapPost("/assignments/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptCreate.Id, "assignment", "id");
#pragma warning disable CS0618
        app.MapPost("/legacy-public/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptSubmit.Id, "attempt", "id")
          .WithMetadata(new AllowPublicAttribute());
        app.MapPost("/legacy-delegated/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptSubmit.Id, "attempt", "id")
          .WithMetadata(new DelegatedAuthorizationAttribute());
        app.MapGet("/legacy-public-metadata/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptSubmit.Id, "attempt", "id")
          .WithMetadata(new PublicEndpointMetadata());
#pragma warning restore CS0618

        await app.StartAsync();
        using var client = app.GetTestClient();
        try
        {
            var g7Denied = await client.GetAsync($"/attempt-reviews/{G7AttemptId:D}");
            var ownerRequest = new HttpRequestMessage(
                HttpMethod.Post,
                $"/attempts/{OwnerAttemptId:D}?userId=attacker&role=administrator&correlationId=client" +
                $"&courseId={OtherOwnerId:D}&ownerId={OtherOwnerId:D}&status=Submitted" +
                "&dueAtUtc=2000-01-01T00:00:00Z&now=2099-01-01T00:00:00Z");
            ownerRequest.Headers.Add("X-Role", "Administrator");
            ownerRequest.Headers.Add("X-User-Id", "attacker");
            var ownerAllowed = await client.SendAsync(ownerRequest);
            var foreignDenied = await client.PostAsync($"/attempts/{ForeignAttemptId:D}", null);
            var missingDenied = await client.PostAsync($"/attempts/{Guid.NewGuid():D}", null);
            var legacyPublicDenied = await client.PostAsync(
                $"/legacy-public/{OwnerAttemptId:D}?userId=attacker&role=administrator",
                null);
            var legacyDelegatedDenied = await client.PostAsync(
                $"/legacy-delegated/{OwnerAttemptId:D}?userId=attacker&role=administrator",
                null);
            var legacyPublicMetadataDenied = await client.GetAsync(
                $"/legacy-public-metadata/{OwnerAttemptId:D}?userId=attacker&role=administrator");
            var assignmentWithConflictingInputs = await client.PostAsync(
                $"/assignments/{AssignmentId:D}?courseId={OtherOwnerId:D}&ownerId={OtherOwnerId:D}" +
                "&status=Archived&availability=Expired&dueAtUtc=2000-01-01T00:00:00Z" +
                "&now=2099-01-01T00:00:00Z&attemptsUsed=3&maxAttempts=3",
                null);

            var foreignBody = await NormalizeCorrelationAsync(foreignDenied);
            var missingBody = await NormalizeCorrelationAsync(missingDenied);
            var requestAudits = audit.Writes.ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(g7Denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(ownerAllowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(foreignDenied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(missingDenied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(foreignBody, Is.EqualTo(missingBody));
                Assert.That(foreignDenied.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
                Assert.That(missingDenied.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
                Assert.That(foreignDenied.Headers.CacheControl?.NoStore, Is.True);
                Assert.That(missingDenied.Headers.CacheControl?.NoStore, Is.True);
                Assert.That(legacyPublicDenied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(legacyDelegatedDenied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(legacyPublicMetadataDenied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(assignmentWithConflictingInputs.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(handlerCalls, Is.EqualTo(2));
                Assert.That(requestAudits, Has.Length.EqualTo(8));
                Assert.That(requestAudits[0].Decision.DenialReason, Is.EqualTo(AccessDenialReason.NotPermitted));
                Assert.That(requestAudits[1].Decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
                Assert.That(requestAudits[2].Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
                Assert.That(requestAudits[3].Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
                Assert.That(requestAudits[4].Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
                Assert.That(requestAudits[5].Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
                Assert.That(requestAudits[6].Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
                Assert.That(requestAudits[1].Request.Subject?.Id, Is.EqualTo(AccountId.ToString("D")));
                Assert.That(requestAudits[1].Request.CorrelationId, Does.Not.Contain("client"));
                Assert.That(requestAudits[7].Request.Action, Is.EqualTo(AccessActions.AttemptCreate.Id));
                Assert.That(requestAudits[7].Decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            });
        }
        finally
        {
            await app.DisposeAsync();
        }

        void AddAttempt(Guid id, Guid ownerId, string status)
        {
            var resource = new ResourceRef("attempt", id.ToString("D"));
            resources.SetCourse(resource, CourseId);
            resources.SetOwner(resource, ownerId);
            Assert.That(attributes.Set(new ResourceDescriptor(
                resource.Type,
                resource.Id,
                CourseId,
                ownerId,
                status,
                new Dictionary<string, AttributeValue>(StringComparer.Ordinal))).Error, Is.Null);
        }
    }

    private static async Task<string> NormalizeCorrelationAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var correlationId = document.RootElement.GetProperty("correlationId").GetString();
        return correlationId is null
            ? body
            : body.Replace(correlationId, "<correlation>", StringComparison.Ordinal);
    }
}
