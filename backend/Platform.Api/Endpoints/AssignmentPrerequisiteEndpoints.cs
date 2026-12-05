using Microsoft.AspNetCore.Mvc;
using Platform.Access.Middleware;
using Platform.Api.Modules.AssignmentPrerequisites;
using Platform.AssignmentPrerequisites.Domain;
using Platform.Audit.Contracts;
using Platform.Identity.Interfaces.Sessions;

namespace Platform.Api.Endpoints;

public sealed record AddPrerequisiteBody(
    Guid? AssignmentId,
    Guid? RequiredAssignmentId,
    string? CompletionRequirement);

public sealed record PrerequisiteResponse(
    Guid AssignmentId,
    Guid RequiredAssignmentId,
    string CompletionRequirement,
    DateTimeOffset CreatedAtUtc);

public sealed record PrerequisiteListResponse(
    IReadOnlyList<PrerequisiteResponse> Prerequisites,
    string CorrelationId);

public sealed record PrerequisiteCreatedResponse(
    Guid AssignmentId,
    Guid RequiredAssignmentId,
    string CompletionRequirement,
    string CorrelationId);

public sealed record PrerequisiteErrorResponse(string Error, string CorrelationId);

/// <summary>
/// ASN-07: nastavnik kursa postavlja preduslove dodela tog kursa. Pravo proverava Access (nastavnik kursa
/// iz rute), a nastavnik se uzima samo iz sesije. Obe dodele moraju biti sa istog kursa, dodela ne može
/// zavisiti od same sebe, a ciklus i duplikat se odbijaju.
/// </summary>
public static class AssignmentPrerequisiteEndpoints
{
    public const string Route = "/api/courses/{courseId:guid}/assignment-prerequisites";

    private const string Passed = "passed";
    private const string PassedOrPartial = "passedOrPartial";

    public static IEndpointRouteBuilder MapAssignmentPrerequisiteEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route);

        group.MapGet("", GetAsync)
            .RequireAccess(PrerequisiteManagementActions.Manage, PrerequisiteManagementActions.ResourceType, "courseId");
        group.MapPost("", AddAsync)
            .RequireAccess(PrerequisiteManagementActions.Manage, PrerequisiteManagementActions.ResourceType, "courseId");
        group.MapDelete("/{assignmentId:guid}/{requiredAssignmentId:guid}", RemoveAsync)
            .RequireAccess(PrerequisiteManagementActions.Manage, PrerequisiteManagementActions.ResourceType, "courseId");

        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid courseId,
        HttpContext context,
        [FromServices] IPrerequisiteManagement management,
        [FromServices] ICorrelationContext correlation,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var correlationId = Prepare(context, correlation);
        var result = await management.GetForCourseAsync(courseId, cancellationToken);

        if (result.Status != PrerequisiteManagementStatus.Success)
        {
            return Failure(result.Status, correlationId, loggerFactory);
        }

        return Results.Ok(new PrerequisiteListResponse(
            result.Prerequisites
                .Select(p => new PrerequisiteResponse(
                    p.AssignmentId,
                    p.RequiredAssignmentId,
                    ToText(p.CompletionRequirement),
                    p.CreatedAtUtc))
                .ToList(),
            correlationId));
    }

    private static async Task<IResult> AddAsync(
        Guid courseId,
        [FromBody] AddPrerequisiteBody? body,
        HttpContext context,
        IIdentityContext identity,
        [FromServices] IPrerequisiteManagement management,
        [FromServices] ICorrelationContext correlation,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var correlationId = Prepare(context, correlation);

        var caller = identity.Current;
        if (caller is null || !caller.IsAuthenticated || caller.UserId is null)
        {
            return Error(StatusCodes.Status401Unauthorized, "unauthenticated", correlationId);
        }

        if (body is not { AssignmentId: { } assignmentId, RequiredAssignmentId: { } requiredAssignmentId } ||
            !TryParseRequirement(body.CompletionRequirement, out var requirement))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_input", correlationId);
        }

        var status = await management.AddAsync(
            courseId, assignmentId, requiredAssignmentId, requirement, caller.UserId.Value, cancellationToken);

        if (status != PrerequisiteManagementStatus.Success)
        {
            return Failure(status, correlationId, loggerFactory);
        }

        loggerFactory.CreateLogger("AssignmentPrerequisites").LogInformation(
            "Prerequisite added: course {CourseId}, assignment {AssignmentId} requires {RequiredAssignmentId}, teacher {TeacherId}. CorrelationId {CorrelationId}",
            courseId, assignmentId, requiredAssignmentId, caller.UserId.Value, correlationId);

        return Results.Json(
            new PrerequisiteCreatedResponse(assignmentId, requiredAssignmentId, ToText(requirement), correlationId),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> RemoveAsync(
        Guid courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        HttpContext context,
        IIdentityContext identity,
        [FromServices] IPrerequisiteManagement management,
        [FromServices] ICorrelationContext correlation,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var correlationId = Prepare(context, correlation);

        var caller = identity.Current;
        if (caller is null || !caller.IsAuthenticated || caller.UserId is null)
        {
            return Error(StatusCodes.Status401Unauthorized, "unauthenticated", correlationId);
        }

        var status = await management.RemoveAsync(courseId, assignmentId, requiredAssignmentId, cancellationToken);
        if (status != PrerequisiteManagementStatus.Success)
        {
            return Failure(status, correlationId, loggerFactory);
        }

        loggerFactory.CreateLogger("AssignmentPrerequisites").LogInformation(
            "Prerequisite removed: course {CourseId}, assignment {AssignmentId} no longer requires {RequiredAssignmentId}, teacher {TeacherId}. CorrelationId {CorrelationId}",
            courseId, assignmentId, requiredAssignmentId, caller.UserId.Value, correlationId);

        return Results.NoContent();
    }

    private static string Prepare(HttpContext context, ICorrelationContext correlation)
    {
        context.Response.Headers.CacheControl = "no-store";
        return correlation.CorrelationId ?? context.TraceIdentifier;
    }

    // Nedostajući zahtev znači "položeno"; nepoznata vrednost je neispravan unos, nikad blaži uslov.
    private static bool TryParseRequirement(string? value, out CompletionRequirement requirement)
    {
        switch (value)
        {
            case null or Passed:
                requirement = CompletionRequirement.Passed;
                return true;
            case PassedOrPartial:
                requirement = CompletionRequirement.PassedOrPartial;
                return true;
            default:
                requirement = default;
                return false;
        }
    }

    private static string ToText(CompletionRequirement requirement) =>
        requirement == CompletionRequirement.PassedOrPartial ? PassedOrPartial : Passed;

    private static IResult Failure(PrerequisiteManagementStatus status, string correlationId, ILoggerFactory loggerFactory)
    {
        if (status == PrerequisiteManagementStatus.Unavailable)
        {
            loggerFactory.CreateLogger("AssignmentPrerequisites").LogWarning(
                "Assignment prerequisites unavailable: prerequisite store is not connected. CorrelationId {CorrelationId}",
                correlationId);
        }

        return status switch
        {
            PrerequisiteManagementStatus.AssignmentNotInCourse =>
                Error(StatusCodes.Status400BadRequest, "assignment_not_in_course", correlationId),
            PrerequisiteManagementStatus.Duplicate =>
                Error(StatusCodes.Status409Conflict, "prerequisite_duplicate", correlationId),
            PrerequisiteManagementStatus.WouldCreateCycle =>
                Error(StatusCodes.Status409Conflict, "prerequisite_cycle", correlationId),
            PrerequisiteManagementStatus.NotFound =>
                Error(StatusCodes.Status404NotFound, "not_found", correlationId),
            PrerequisiteManagementStatus.Unavailable =>
                Error(StatusCodes.Status503ServiceUnavailable, "service_unavailable", correlationId),
            _ => Error(StatusCodes.Status400BadRequest, "invalid_input", correlationId)
        };
    }

    private static IResult Error(int status, string error, string correlationId) =>
        Results.Json(new PrerequisiteErrorResponse(error, correlationId), statusCode: status);
}
