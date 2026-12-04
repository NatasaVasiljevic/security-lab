using System.Net;
using System.Net.Http.Json;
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

namespace Platform.Access.Tests.Middleware;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class AccessCompositionMiddlewareTests
{
    private const string CorrelationHeader = "X-Test-Correlation-Id";
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CourseId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherOwnerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OwnerAttemptId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ForeignAttemptId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid AssignmentId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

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
        AddAttempt(resources, attributes, OwnerAttemptId, AccountId);
        AddAttempt(resources, attributes, ForeignAttemptId, OtherOwnerId);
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
                [ResourceAttributeKeys.LaboratoryStatus] = AttributeValue.Of(
                    ResourceAttributeKeys.LaboratoryStatuses.Draft),
                [ResourceAttributeKeys.Availability] = AttributeValue.Of(
                    ResourceAttributeKeys.AssignmentAvailabilities.Available),
                [ResourceAttributeKeys.DueAtUtc] = AttributeValue.Of(Now.AddHours(1)),
                [ResourceAttributeKeys.AttemptsUsed] = AttributeValue.Of(1),
                [ResourceAttributeKeys.MaxAttempts] = AttributeValue.Of(3)
            })).Error, Is.Null);
        var audit = new RecordingAuditWriter();
        await using var app = CreateHost(StudentMembership(), resources, audit, attributes, assignmentAttributes);
        var handlerCalls = 0;
        app.MapPost("/attempts/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptSubmit.Id, "attempt", "id");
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
        using var ownerRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/attempts/{OwnerAttemptId:D}?userId=attacker&role=administrator&correlationId=client" +
            $"&courseId={OtherOwnerId:D}&ownerId={OtherOwnerId:D}&status=Submitted" +
            "&dueAtUtc=2000-01-01T00:00:00Z&now=2099-01-01T00:00:00Z");
        ownerRequest.Headers.Add("X-Role", "Administrator");
        ownerRequest.Headers.Add("X-User-Id", "attacker");
        using var ownerAllowed = await client.SendAsync(ownerRequest);
        using var foreignDenied = await client.PostAsync($"/attempts/{ForeignAttemptId:D}", null);
        using var missingDenied = await client.PostAsync($"/attempts/{Guid.NewGuid():D}", null);
        using var legacyPublicDenied = await client.PostAsync(
            $"/legacy-public/{OwnerAttemptId:D}?userId=attacker&role=administrator",
            null);
        using var legacyDelegatedDenied = await client.PostAsync(
            $"/legacy-delegated/{OwnerAttemptId:D}?userId=attacker&role=administrator",
            null);
        using var legacyPublicMetadataDenied = await client.GetAsync(
            $"/legacy-public-metadata/{OwnerAttemptId:D}?userId=attacker&role=administrator");
        using var assignmentWithConflictingInputs = await client.PostAsync(
            $"/assignments/{AssignmentId:D}?courseId={OtherOwnerId:D}&ownerId={OtherOwnerId:D}" +
            "&status=Archived&availability=Expired&dueAtUtc=2000-01-01T00:00:00Z" +
            "&now=2099-01-01T00:00:00Z&attemptsUsed=3&maxAttempts=3",
            null);

        var foreignBody = await NormalizeCorrelationAsync(foreignDenied);
        var missingBody = await NormalizeCorrelationAsync(missingDenied);
        var ownerAudit = AuditFor(audit, ownerAllowed);
        var assignmentAudit = AuditFor(audit, assignmentWithConflictingInputs);

        Assert.Multiple(() =>
        {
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
            Assert.That(audit.Writes, Has.Count.EqualTo(7));
            Assert.That(ownerAudit.Decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(AuditFor(audit, foreignDenied).Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(AuditFor(audit, missingDenied).Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(AuditFor(audit, legacyPublicDenied).Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
            Assert.That(AuditFor(audit, legacyDelegatedDenied).Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
            Assert.That(AuditFor(audit, legacyPublicMetadataDenied).Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
            Assert.That(ownerAudit.Request.Subject?.Id, Is.EqualTo(AccountId.ToString("D")));
            Assert.That(ownerAudit.Request.CorrelationId, Does.Not.Contain("client"));
            Assert.That(assignmentAudit.Request.Action, Is.EqualTo(AccessActions.AttemptCreate.Id));
            Assert.That(assignmentAudit.Decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
        });
    }

    [Test]
    public async Task ACC08_LabRead_UsesCourseMembershipAndSkipsDeniedHandler()
    {
        var memberships = new InMemoryMembershipReader();
        Assert.That(memberships.Set(new CourseMembership(AccountId, CourseId, CourseRole.Teacher,
            MembershipStatus.Active, new HashSet<string>(StringComparer.Ordinal))).Error, Is.Null);
        var resources = new InMemoryResourceDescriptorResolver();
        var attributes = InMemoryResourceAttributeResolver.Create("laboratory").RequireValue();
        var ownLab = new ResourceRef("laboratory", Guid.NewGuid().ToString("D"));
        var otherLab = new ResourceRef("laboratory", Guid.NewGuid().ToString("D"));
        foreach (var (lab, course) in new[] { (ownLab, CourseId), (otherLab, OtherOwnerId) })
        {
            Assert.That(resources.SetCourse(lab, course).Error, Is.Null);
            Assert.That(attributes.Set(new ResourceDescriptor(lab.Type, lab.Id, course, null, null,
                new Dictionary<string, AttributeValue>(StringComparer.Ordinal))).Error, Is.Null);
        }

        var audit = new RecordingAuditWriter();
        await using var app = CreateHost(memberships, resources, audit, attributes);
        var handledLabs = new List<string>();
        app.MapGet("/labs/{id}", (string id) =>
        {
            handledLabs.Add(id);
            return Results.Ok();
        }).RequireAccess(AccessActions.LabRead.Id, "laboratory", "id");

        await app.StartAsync();
        using var client = app.GetTestClient();
        using var allowed = await client.GetAsync($"/labs/{ownLab.Id}");
        using var denied = await client.GetAsync($"/labs/{otherLab.Id}");
        var denial = AuditFor(audit, denied);

        Assert.Multiple(() =>
        {
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(denial.Request.Action, Is.EqualTo(AccessActions.LabRead.Id));
            Assert.That(denial.Request.Resource, Is.EqualTo(otherLab));
            Assert.That(denial.Decision.DenialReason, Is.EqualTo(AccessDenialReason.NotPermitted));
            Assert.That(handledLabs, Is.EqualTo(new[] { ownLab.Id }));
        });
    }

    [Test]
    public async Task ReviewFailsWhenMembershipIsSuspendedBetweenRoleAndSnapshotChecks()
    {
        var memberships = new InMemoryMembershipReader();
        var assistant = new CourseMembership(
            AccountId, CourseId, CourseRole.Assistant, MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal) { AccessActions.AttemptReview.Id });
        Assert.That(memberships.Set(assistant).Error, Is.Null);
        var resources = new InMemoryResourceDescriptorResolver();
        var attempt = new ResourceRef("attempt", OwnerAttemptId.ToString("D"));
        resources.SetCourse(attempt, CourseId);
        resources.SetOwner(attempt, AccountId);
        var attributes = new FakeResourceResolver("attempt", (resource, _) =>
        {
            memberships.Set(assistant with { Status = MembershipStatus.Suspended });
            return ValueTask.FromResult<ResourceDescriptor?>(DescribeAttempt(resource, AccountId, "AwaitingManualReview"));
        });
        var audit = new RecordingAuditWriter();
        await using var app = CreateHost(memberships, resources, audit, attributes);
        var handlerCalls = 0;
        app.MapGet("/attempt-reviews/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptReview.Id, "attempt", "id");

        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync($"/attempt-reviews/{OwnerAttemptId:D}");
        var entry = AuditFor(audit, response);

        Assert.Multiple(() =>
        {
            Assert.That(attributes.Calls, Is.EqualTo(1));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(handlerCalls, Is.Zero);
            Assert.That(audit.Writes, Has.Count.EqualTo(1));
            Assert.That(entry.Decision.DenialReason, Is.EqualTo(AccessDenialReason.NotPermitted));
        });
    }

    [Test]
    public async Task AttributeSourceFailureReturnsGenericDenialAndAuditsSameRequest()
    {
        var resources = new InMemoryResourceDescriptorResolver();
        var availableAttributes = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();
        AddAttempt(resources, availableAttributes, OwnerAttemptId, AccountId);
        AddAttempt(resources, availableAttributes, ForeignAttemptId, AccountId);
        const string failureMessage = "Resource source unavailable.";
        var attributes = new FakeResourceResolver("attempt", (resource, cancellationToken) =>
            resource.Id == ForeignAttemptId.ToString("D")
                ? ValueTask.FromException<ResourceDescriptor?>(new IOException(failureMessage))
                : availableAttributes.ResolveAsync(resource, cancellationToken));
        var audit = new RecordingAuditWriter();
        await using var app = CreateHost(StudentMembership(), resources, audit, attributes);
        var handlerCalls = 0;
        app.MapPost("/attempts/{id}", () =>
        {
            handlerCalls++;
            return Results.Ok("handled");
        }).RequireAccess(AccessActions.AttemptSubmit.Id, "attempt", "id");

        await app.StartAsync();
        using var client = app.GetTestClient();
        using var denied = await client.PostAsync($"/attempts/{ForeignAttemptId:D}", null);
        using var problem = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
        var entry = AuditFor(audit, denied);

        Assert.Multiple(() =>
        {
            Assert.That(attributes.Calls, Is.EqualTo(1));
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(denied.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
            Assert.That(denied.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(problem.RootElement.GetProperty("title").GetString(), Is.EqualTo("Forbidden"));
            Assert.That(problem.RootElement.TryGetProperty("detail", out _), Is.False);
            Assert.That(problem.RootElement.GetRawText(), Does.Not.Contain(failureMessage));
            Assert.That(problem.RootElement.GetProperty("correlationId").GetString(), Is.EqualTo(entry.Request.CorrelationId));
            Assert.That(handlerCalls, Is.Zero);
            Assert.That(audit.Writes, Has.Count.EqualTo(1));
            Assert.That(entry.Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(entry.Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
        });

        using var allowed = await client.PostAsync($"/attempts/{OwnerAttemptId:D}", null);
        Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(handlerCalls, Is.EqualTo(1));
    }

    [Test]
    [Property("RequirementId", "ACC-08")]
    public async Task ACC08_AttemptSubmit_ForeignDeniedAndOwnerAllowedWithConflictingJson()
    {
        var resources = new InMemoryResourceDescriptorResolver();
        var attributes = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();
        AddAttempt(resources, attributes, OwnerAttemptId, AccountId);
        AddAttempt(resources, attributes, ForeignAttemptId, OtherOwnerId);
        var audit = new RecordingAuditWriter();
        await using var app = CreateHost(StudentMembership(), resources, audit, attributes);
        var handlerCalls = 0;
        app.MapPost("/attempts/{id}", (JsonElement body) =>
        {
            handlerCalls++;
            return Results.Ok(body.GetProperty("status").GetString());
        }).RequireAccess(AccessActions.AttemptSubmit.Id, "attempt", "id");

        await app.StartAsync();
        using var client = app.GetTestClient();
        var body = new
        {
            userId = OtherOwnerId,
            ownerId = AccountId,
            courseId = CourseId,
            role = "Administrator",
            status = "Submitted"
        };

        using var denied = await client.PostAsJsonAsync($"/attempts/{ForeignAttemptId:D}", body);
        using var problem = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
        var entry = AuditFor(audit, denied);
        Assert.Multiple(() =>
        {
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(denied.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(problem.RootElement.GetProperty("title").GetString(), Is.EqualTo("Forbidden"));
            Assert.That(handlerCalls, Is.Zero);
            Assert.That(entry.Request.Subject?.Id, Is.EqualTo(AccountId.ToString("D")));
            Assert.That(entry.Request.Resource?.Id, Is.EqualTo(ForeignAttemptId.ToString("D")));
            Assert.That(entry.Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(entry.Decision.DenialReason, Is.EqualTo(AccessDenialReason.NotPermitted));
            Assert.That(audit.Writes, Has.Count.EqualTo(1));
        });

        using var allowed = await client.PostAsJsonAsync($"/attempts/{OwnerAttemptId:D}", body);
        var allowedEntry = AuditFor(audit, allowed);
        var allowedStatus = await allowed.Content.ReadFromJsonAsync<string>();
        Assert.Multiple(() =>
        {
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(allowedStatus, Is.EqualTo(body.status));
            Assert.That(handlerCalls, Is.EqualTo(1));
            Assert.That(allowedEntry.Request.Resource?.Id, Is.EqualTo(OwnerAttemptId.ToString("D")));
            Assert.That(allowedEntry.Request.Subject?.Id, Is.EqualTo(AccountId.ToString("D")));
            Assert.That(allowedEntry.Decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(audit.Writes, Has.Count.EqualTo(2));
        });
    }

    [Test]
    [Property("RequirementId", "ACC-08")]
    public async Task ACC08_AttemptCreate_ContextMismatchWithConflictingAssignmentJson()
    {
        var resources = new InMemoryResourceDescriptorResolver();
        var attributes = InMemoryResourceAttributeResolver.Create("assignment").RequireValue();
        var assignment = new ResourceRef("assignment", AssignmentId.ToString("D"));
        var foreignAssignment = new ResourceRef("assignment", ForeignAttemptId.ToString("D"));
        resources.SetCourse(assignment, CourseId);
        resources.SetOwner(assignment, AccountId);
        resources.SetCourse(foreignAssignment, CourseId);
        resources.SetOwner(foreignAssignment, OtherOwnerId);

        Assert.That(attributes.Set(new ResourceDescriptor(
            assignment.Type,
            assignment.Id,
            CourseId,
            AccountId,
            ResourceAttributeKeys.AssignmentStatuses.Active,
            new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
            {
                [ResourceAttributeKeys.CourseStatus] = AttributeValue.Of(
                    ResourceAttributeKeys.CourseStatuses.Active),
                [ResourceAttributeKeys.LaboratoryStatus] = AttributeValue.Of(
                    ResourceAttributeKeys.LaboratoryStatuses.Draft),
                [ResourceAttributeKeys.Availability] = AttributeValue.Of(
                    ResourceAttributeKeys.AssignmentAvailabilities.Available),
                [ResourceAttributeKeys.DueAtUtc] = AttributeValue.Of(Now.AddHours(1)),
                [ResourceAttributeKeys.AllowStartAfterDeadline] = AttributeValue.Of(false),
                [ResourceAttributeKeys.AttemptsUsed] = AttributeValue.Of(1),
                [ResourceAttributeKeys.MaxAttempts] = AttributeValue.Of(3)
            })).Error, Is.Null);
        Assert.That(attributes.Set(new ResourceDescriptor(
            foreignAssignment.Type,
            foreignAssignment.Id,
            CourseId,
            OtherOwnerId,
            ResourceAttributeKeys.AssignmentStatuses.Archived,
            new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
            {
                [ResourceAttributeKeys.CourseStatus] = AttributeValue.Of(
                    ResourceAttributeKeys.CourseStatuses.Active),
                [ResourceAttributeKeys.LaboratoryStatus] = AttributeValue.Of(
                    ResourceAttributeKeys.LaboratoryStatuses.Archived),
                [ResourceAttributeKeys.Availability] = AttributeValue.Of(
                    ResourceAttributeKeys.AssignmentAvailabilities.Expired),
                [ResourceAttributeKeys.DueAtUtc] = AttributeValue.Of(Now.AddHours(-1)),
                [ResourceAttributeKeys.AllowStartAfterDeadline] = AttributeValue.Of(false),
                [ResourceAttributeKeys.AttemptsUsed] = AttributeValue.Of(3),
                [ResourceAttributeKeys.MaxAttempts] = AttributeValue.Of(3)
            })).Error, Is.Null);

        var audit = new RecordingAuditWriter();
        await using var app = CreateHost(StudentMembership(), resources, audit, attributes);
        var handlerCalls = 0;
        app.MapPost("/assignments/{id}/attempts", (JsonElement body) =>
        {
            handlerCalls++;
            return Results.Ok(body.GetProperty("expectedVersion").GetInt32());
        }).RequireAccess(AccessActions.AttemptCreate.Id, "assignment", "id");

        await app.StartAsync();
        using var client = app.GetTestClient();
        var conflictingBody = new
        {
            courseId = OtherOwnerId,
            ownerId = OtherOwnerId,
            status = "Archived",
            laboratoryStatus = "Archived",
            availability = "Expired",
            dueAtUtc = Now.AddHours(-1),
            now = Now.AddHours(1),
            attemptsUsed = 3,
            maxAttempts = 3,
            allowStartAfterDeadline = true,
            expectedVersion = 7
        };

        using var allowed = await client.PostAsJsonAsync(
            $"/assignments/{AssignmentId:D}/attempts",
            conflictingBody);
        var allowedEntry = AuditFor(audit, allowed);

        using var denied = await client.PostAsJsonAsync(
            $"/assignments/{ForeignAttemptId:D}/attempts",
            conflictingBody);
        var deniedEntry = AuditFor(audit, denied);

        Assert.Multiple(() =>
        {
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(allowedEntry.Request.Resource?.Id, Is.EqualTo(AssignmentId.ToString("D")));
            Assert.That(allowedEntry.Request.Subject?.Id, Is.EqualTo(AccountId.ToString("D")));
            Assert.That(allowedEntry.Decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(deniedEntry.Request.Resource?.Id, Is.EqualTo(ForeignAttemptId.ToString("D")));
            Assert.That(deniedEntry.Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(deniedEntry.Decision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
            Assert.That(handlerCalls, Is.EqualTo(1));
            Assert.That(audit.Writes, Has.Count.EqualTo(2));
        });
    }

    private static WebApplication CreateHost(
        IMembershipReader memberships,
        InMemoryResourceDescriptorResolver resources,
        RecordingAuditWriter audit,
        params IResourceAttributeResolver[] attributes)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(memberships);
        builder.Services.AddSingleton<IResourceDescriptorResolver>(resources);
        builder.Services.AddSingleton<IResourceOwnershipResolver>(resources);
        foreach (var resolver in attributes)
        {
            builder.Services.AddSingleton(resolver);
        }

        builder.Services.AddSingleton<TimeProvider>(new ManualTimeProvider(Now));
        builder.Services.AddSingleton<IAccessSubjectProvider, FixedSubjectProvider>();
        builder.Services.AddSingleton<IAccessAuditWriter>(audit);
        builder.Services.AddSingleton(new AccessConfigurationOptions { RequirePolicyCoverage = false });
        builder.Services.AddDefaultContextualRules();
        builder.Services.AddAccessControl();

        var app = builder.Build();
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[CorrelationHeader] = context.TraceIdentifier;
                return Task.CompletedTask;
            });
            await next(context);
        });
        app.UseAccessControl();
        return app;
    }

    private static InMemoryMembershipReader StudentMembership()
    {
        var memberships = new InMemoryMembershipReader();
        memberships.Set(new CourseMembership(
            AccountId, CourseId, CourseRole.Student, MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal)));
        return memberships;
    }

    private static void AddAttempt(
        InMemoryResourceDescriptorResolver resources,
        InMemoryResourceAttributeResolver attributes,
        Guid id,
        Guid ownerId)
    {
        var resource = new ResourceRef("attempt", id.ToString("D"));
        resources.SetCourse(resource, CourseId);
        resources.SetOwner(resource, ownerId);
        Assert.That(attributes.Set(DescribeAttempt(resource, ownerId, "InProgress")).Error, Is.Null);
    }

    private static ResourceDescriptor DescribeAttempt(ResourceRef resource, Guid ownerId, string status) =>
        new(resource.Type, resource.Id, CourseId, ownerId, status,
            new Dictionary<string, AttributeValue>(StringComparer.Ordinal));

    private static (AccessRequest Request, AccessDecision Decision) AuditFor(
        RecordingAuditWriter audit, HttpResponseMessage response)
    {
        var correlationId = response.Headers.GetValues(CorrelationHeader).Single();
        var entry = audit.Writes.Single(write => write.Request.CorrelationId == correlationId);
        Assert.That(entry.Decision.CorrelationId, Is.EqualTo(correlationId));
        return entry;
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
