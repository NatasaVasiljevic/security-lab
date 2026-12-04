// ASN-05 TIM 13
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
using Platform.Assignments.Infrastructure;
using Platform.Identity.Interfaces.Sessions;
using Team21.Acc.Api.Groups;

namespace Platform.Api.Modules.Assignments;

// ASN-05: the list of assignments a student may see (GET /api/assignments).
//
// Order for every request:
//   1. RequireAccess(assignment.list.visible)  - central ACC-05 middleware: 401 without a valid session subject
//   2. query validation                        - 400 for anything but 1..MaxCourses GUID courseId values
//   3. VisibleAssignmentsService               - per assignment: enrollment, group membership, AssignmentGroupPolicy
// The student ID always comes from the server-side session. courseId values come from the client and are not
// trusted: every assignment is checked against enrollment in its own stored CourseId, and a hidden
// assignment is left out completely (no placeholder, no count).
public static class AssignmentsModule
{
    public const string BasePath = "/api/assignments";

    public const string CourseIdParameter = "courseId";

    public const int MaxCourses = 20;

    // Must run before AddAccessControl(): the catalog of actions and policies is frozen after it.
    public static IServiceCollection AddAssignments(this IServiceCollection services, IHostEnvironment environment)
    {
        services.AddAccessAction<AssignmentListPolicy>(
            new ActionDefinition(AssignmentActions.ListVisible, ActionScope.Authenticated, null, false));

        services.AddAccessAction<AssignmentReadPolicy>(
            new ActionDefinition(AssignmentActions.ReadVisible, ActionScope.Authenticated, null, false));

        // Decorator around the currently registered subject provider (anonymous if there is none yet).
        var original = services.LastOrDefault(d => d.ServiceType == typeof(IAccessSubjectProvider));
        if (original is not null)
        {
            services.Remove(original);
        }

        services.AddScoped<IAccessSubjectProvider>(sp =>
            new AssignmentSubjectProvider(
                CreateInner(sp, original),
                sp.GetRequiredService<ISessionManager>()));

        services.AddScoped<VisibleAssignmentsService>();
        services.AddScoped<AssignmentLookupService>();
        services.AddScoped<ICourseEnrollmentCheck, CourseMembershipEnrollmentCheck>();
        services.TryAddSingleton<LoggingAssignmentVisibilityLog>();
        // Server log plus central audit (access.denied); IAuditWriter is registered by AddAudit in Program.cs.
        services.TryAddScoped<IAssignmentVisibilityLog>(sp => new AuditAssignmentVisibilityLog(
            sp.GetRequiredService<LoggingAssignmentVisibilityLog>(),
            sp.GetRequiredService<IAssignmentRepository>(),
            sp.GetRequiredService<Platform.Audit.Contracts.IAuditWriter>(),
            sp.GetRequiredService<ILogger<AuditAssignmentVisibilityLog>>()));

        if (environment.IsDevelopment())
        {
            // In-memory stores for local development and tests; data is lost on restart.
            services.TryAddSingleton<IAssignmentRepository, InMemoryAssignmentRepository>();
            services.TryAddSingleton<InMemoryGroupMembership>();
            services.TryAddSingleton<IGroupMembership>(sp => sp.GetRequiredService<InMemoryGroupMembership>());
        }
        else
        {
            // No persistent assignment source yet: nothing is read from or kept in memory.
            services.TryAddSingleton<IAssignmentRepository, UnavailableAssignmentRepository>();
            // Group membership comes from ACC-06. Scoped, because its reader (registered by AddTeam21Acc)
            // uses a database context; a failed read hides the group assignment.
            services.TryAddScoped<IGroupMembership, AssignmentGroupMembershipAdapter>();
        }

        return services;
    }

    public static IEndpointRouteBuilder MapAssignments(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(BasePath).WithTags("Assignments");

        group.MapGet("/", ListVisibleAsync).RequireAccess(AssignmentActions.ListVisible);
        group.MapGet("/{id}", GetVisibleAsync).RequireAccess(AssignmentActions.ReadVisible);

        return app;
    }

    // One assignment by ID. A malformed ID, a missing assignment and a hidden one (another group, not enrolled)
    // all answer the same 404, so a guessed ID reveals nothing (ASN-05, SEC-01).
    private static async Task<IResult> GetVisibleAsync(
        string id,
        HttpContext http,
        IAccessSubjectProvider subjects,
        AssignmentLookupService service,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";

        var subject = await subjects.GetSubjectAsync(http, cancellationToken);
        if (subject is not { State: AccountState.Active } || !Guid.TryParse(subject.Id, out var studentGuid) ||
            studentGuid == Guid.Empty)
        {
            return Results.Json(new AssignmentError("unauthenticated"), statusCode: StatusCodes.Status401Unauthorized);
        }

        var notFound = Results.Json(new AssignmentError("not_found"), statusCode: StatusCodes.Status404NotFound);

        if (!Guid.TryParse(id, out var assignmentId) || assignmentId == Guid.Empty)
        {
            return notFound;
        }

        try
        {
            var assignment = await service.GetVisibleByIdAsync(
                assignmentId, studentGuid.ToString("D"), cancellationToken);

            return assignment is null ? notFound : Results.Ok(AssignmentResponse.From(assignment));
        }
        catch (AssignmentStorageUnavailableException)
        {
            return Results.Json(
                new AssignmentError("assignments_unavailable"),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> ListVisibleAsync(
        HttpContext http,
        IAccessSubjectProvider subjects,
        VisibleAssignmentsService service,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";

        // The same subject the central middleware has already accepted; never a value from the request.
        var subject = await subjects.GetSubjectAsync(http, cancellationToken);
        if (subject is not { State: AccountState.Active } || !Guid.TryParse(subject.Id, out var studentGuid) ||
            studentGuid == Guid.Empty)
        {
            return Results.Json(new AssignmentError("unauthenticated"), statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!TryReadCourseIds(http.Request.Query, out var courseIds))
        {
            return Results.Json(new AssignmentError("invalid_input"), statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var visible = await service.GetVisibleForStudentAsync(
                studentGuid.ToString("D"), courseIds, cancellationToken);

            return Results.Ok(visible.Select(AssignmentResponse.From).ToList());
        }
        catch (AssignmentStorageUnavailableException)
        {
            return Results.Json(
                new AssignmentError("assignments_unavailable"),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    // Only courseId is accepted, 1..MaxCourses values, each a non-empty GUID. Anything else is rejected,
    // so malformed input never reaches the repository. Duplicates are dropped; values are normalised to "D".
    private static bool TryReadCourseIds(IQueryCollection query, out IReadOnlyCollection<string> courseIds)
    {
        courseIds = Array.Empty<string>();

        if (query.Keys.Any(key => !string.Equals(key, CourseIdParameter, StringComparison.Ordinal)))
        {
            return false;
        }

        var raw = query[CourseIdParameter];
        if (raw.Count == 0 || raw.Count > MaxCourses)
        {
            return false;
        }

        var result = new List<string>(raw.Count);
        foreach (var value in raw)
        {
            if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
            {
                return false;
            }

            var normalised = id.ToString("D");
            if (!result.Contains(normalised, StringComparer.Ordinal))
            {
                result.Add(normalised);
            }
        }

        courseIds = result;
        return true;
    }

    private static IAccessSubjectProvider CreateInner(IServiceProvider sp, ServiceDescriptor? original) =>
        original switch
        {
            null => new AnonymousAccessSubjectProvider(),
            { ImplementationInstance: IAccessSubjectProvider instance } => instance,
            { ImplementationFactory: { } factory } => (IAccessSubjectProvider)factory(sp),
            _ => (IAccessSubjectProvider)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!),
        };
}
