using Microsoft.AspNetCore.Mvc;
using Platform.Access.Middleware;
using Platform.Api.Modules.Assignments;
using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Domain;
using Platform.Assignments.Domain.Enums;
using Platform.Audit.Contracts;
using Platform.Identity.Interfaces.Sessions;

namespace Platform.Api.Endpoints;

public sealed record MyAssignmentResponse(
    Guid AssignmentId,
    string CourseId,
    string PublishedLabRevisionId,
    DateTimeOffset? AvailableFromUtc,
    DateTimeOffset DueAtUtc,
    int MaxAttempts,
    bool IsLocked,
    IReadOnlyList<Guid> MissingAssignmentIds,
    string Availability,
    // Samo za prikaz; null kada naziv kursa nije dostupan.
    string? CourseName,
    // ASN-07: naziv laboratorije, da student zna koju vežbu prvo treba da uradi; null kada nije dostupan.
    string? LabTitle);

/// <summary>
/// ASN-10: osnovni razlog (ne)dostupnosti koji student sme da vidi. Frontend prikazuje samo ove vrednosti;
/// nepoznatu vrednost tretira kao nedostupno, pa se nova vrednost može dodati bez lomljenja prikaza.
/// </summary>
public static class MyAssignmentAvailability
{
    public const string Available = "available";
    public const string NotYetAvailable = "notYetAvailable";
    public const string DeadlinePassed = "deadlinePassed";
    public const string Locked = "locked";
    public const string Archived = "archived";
    public const string Unavailable = "unavailable";

    // Redosled: vremenska pravila tima 15 imaju prednost, preduslovi (ASN-07) važe samo za inače dostupnu dodelu.
    // Nepoznata vrednost je zatvorena (unavailable), nikad otvorena.
    public static string From(AssignmentAvailability availability, bool isLocked) => availability switch
    {
        AssignmentAvailability.Available => isLocked ? Locked : Available,
        AssignmentAvailability.NotStarted => NotYetAvailable,
        AssignmentAvailability.Expired => DeadlinePassed,
        AssignmentAvailability.Archived => Archived,
        _ => Unavailable
    };
}

public sealed record MyAssignmentsResponse(
    IReadOnlyList<MyAssignmentResponse> Assignments,
    string CorrelationId);

public sealed record MyAssignmentsErrorResponse(string Error, string CorrelationId);

/// <summary>
/// ASN-02: dodele prijavljenog studenta. Student se uzima samo iz sesije, nikad iz zahteva.
/// </summary>
public static class MyAssignmentsEndpoints
{
    public const string Route = "/api/me/assignments";

    public static IEndpointRouteBuilder MapMyAssignmentsEndpoints(this IEndpointRouteBuilder app)
    {
        // ACC-05: ista radnja kao za /api/assignments, pa Access uzima subjekat iz sesije.
        // Bez AllowAnonymous: SessionCheckMiddleware mora da upise sesiju, inace IIdentityContext ne vidi pozivaoca.
        app.MapGet(Route, GetAsync)
            .RequireAccess(AssignmentActions.ListVisible);
        return app;
    }

    private static async Task<IResult> GetAsync(
        HttpContext context,
        IIdentityContext identity,
        [FromServices] IMyAssignmentsService service,
        [FromServices] IAssignmentLockService locks,
        [FromServices] ICorrelationContext correlation,
        [FromServices] ICourseNameReader courseNames,
        [FromServices] ILabTitleReader labTitles,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        // Isti ID kao u X-Correlation-ID headeru, da se odgovor i log mogu povezati.
        var correlationId = correlation.CorrelationId ?? context.TraceIdentifier;
        context.Response.Headers.CacheControl = "no-store";

        var caller = identity.Current;
        if (caller is null || !caller.IsAuthenticated || caller.UserId is null)
        {
            return Unauthenticated(correlationId);
        }

        var studentId = caller.UserId.Value.ToString();
        var logger = loggerFactory.CreateLogger("MyAssignments");

        try
        {
            var assignmentsResult = await service.GetForStudentAsync(studentId, cancellationToken);
            if (!assignmentsResult.IsSuccess)
            {
                return Failure(assignmentsResult.Status, assignmentsResult.UnavailableContract, correlationId, logger);
            }

            var assignments = assignmentsResult.Value!;

            // ASN-07: zaključanost računa server; klijent je samo prikazuje.
            var locksResult = await locks.GetLockStatusesAsync(studentId, assignments, cancellationToken);
            if (!locksResult.IsSuccess)
            {
                return Failure(locksResult.Status, locksResult.UnavailableContract, correlationId, logger);
            }

            var lockStatuses = locksResult.Value!;

            // Samo kursevi iz već filtrirane liste; nazivi drugih kurseva se ne traže.
            var names = await courseNames.GetNamesAsync(
                assignments.Select(a => a.CourseId).Distinct(StringComparer.Ordinal).ToList(),
                cancellationToken);

            var titles = await labTitles.GetTitlesAsync(
                assignments.Select(a => a.PublishedLabRevisionId).Distinct(StringComparer.Ordinal).ToList(),
                cancellationToken);

            return Results.Ok(new MyAssignmentsResponse(
                assignments
                    .Select(a => new MyAssignmentResponse(
                        a.AssignmentId,
                        a.CourseId,
                        a.PublishedLabRevisionId,
                        a.AvailableFromUtc,
                        a.DueAtUtc,
                        a.MaxAttempts,
                        lockStatuses[a.AssignmentId].IsLocked,
                        lockStatuses[a.AssignmentId].MissingAssignmentIds,
                        MyAssignmentAvailability.From(a.Availability, lockStatuses[a.AssignmentId].IsLocked),
                        names.GetValueOrDefault(a.CourseId),
                        titles.GetValueOrDefault(a.PublishedLabRevisionId)))
                    .ToList(),
                correlationId));
        }
        catch (OperationCanceledException)
        {
            // Prekid zahteva nije kvar servisa i ne sme biti maskiran u 503.
            throw;
        }
        catch (Exception exception)
        {
            // Fail-closed i za neočekivan izuzetak čitača: isti kontrolisani 503 kao za
            // nepovezan servis, bez delimičnih podataka; detalj ostaje samo u logu.
            logger.LogError(
                exception,
                "My assignments failed unexpectedly. CorrelationId {CorrelationId}",
                correlationId);

            return Results.Json(
                new MyAssignmentsErrorResponse("service_unavailable", correlationId),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static IResult Unauthenticated(string correlationId) =>
        Results.Json(
            new MyAssignmentsErrorResponse("unauthenticated", correlationId),
            statusCode: StatusCodes.Status401Unauthorized);

    // Fail-closed: bez podataka i bez detalja greške; detalj ide samo u log, uz isti correlationId.
    private static IResult Failure(OverviewStatus status, string? contract, string correlationId, ILogger logger)
    {
        if (status == OverviewStatus.InvalidStudent)
        {
            return Unauthenticated(correlationId);
        }

        logger.LogWarning(
            "My assignments unavailable: {Contract} is not connected. CorrelationId {CorrelationId}",
            contract,
            correlationId);

        return Results.Json(
            new MyAssignmentsErrorResponse("service_unavailable", correlationId),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}