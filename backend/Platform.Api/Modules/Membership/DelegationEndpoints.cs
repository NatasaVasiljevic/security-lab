using Platform.Access.Middleware;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Domain;
namespace Platform.Api.Modules.Membership;
/// <summary>
/// Telo zahteva za dodelu. Ko dodeljuje i od kada važi određuje server, ne klijent.
/// </summary>
public sealed record GrantDelegationRequest(Guid? GranteeId, string? Action, DateTimeOffset? ExpiresAt);
/// <summary>
/// ACC-07-6: API za delegacije u kursu. Pravo proverava Access middleware (RequireAccess)
/// pre handler-a, a servis proveru ponavlja (spec. 2.1). Odgovori nemaju detalje iz baze.
/// Pozivalac je iz iste potvrđene sesije koju je proverio Access (IIdentityContext, kao ACC-02),
/// u svim okruženjima, pa middleware i handler ne mogu da vide različite identitete.
/// </summary>
public static class DelegationEndpoints
{
    public static IEndpointRouteBuilder MapDelegationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/courses/{courseId:guid}/delegations", GrantAsync)
        .RequireAccess(DelegationActions.Grant, DelegationActions.CourseResourceType, "courseId");
        app.MapPost("/api/courses/{courseId:guid}/delegations/{delegationId:guid}/revoke", RevokeAsync)
        .RequireAccess(DelegationActions.Revoke, DelegationActions.CourseResourceType, "courseId");
        app.MapGet("/api/courses/{courseId:guid}/delegations", ListAsync)
        .RequireAccess(DelegationActions.Read, DelegationActions.CourseResourceType, "courseId");
        return app;
    }


    private static async Task<IResult> GrantAsync(
    Guid courseId,
    GrantDelegationRequest? body,
    IIdentityContext identity,
    GrantDelegationService service,
    ICorrelationContext correlation,
    TimeProvider clock,
    CancellationToken cancellationToken)
    {
        var correlationId = correlation.CorrelationId ?? Guid.NewGuid().ToString("N");
        var result = await service.GrantAsync(
        Caller(identity),
        courseId,
        body?.GranteeId ?? Guid.Empty,
        body?.Action,
        body?.ExpiresAt,
        correlationId,
        cancellationToken);
        return result.Outcome == DelegationOutcome.Granted && result.Delegation is { } delegation
        ? Results.Created(
        $"/api/courses/{delegation.CourseId}/delegations/{delegation.Id}",
        View(delegation, clock.GetUtcNow(), correlationId))
        : Failure(result.Outcome, correlationId);
    }


    private static async Task<IResult> RevokeAsync(
    Guid courseId,
    Guid delegationId,
    IIdentityContext identity,
    RevokeDelegationService service,
    ICorrelationContext correlation,
    CancellationToken cancellationToken)
    {
        var correlationId = correlation.CorrelationId ?? Guid.NewGuid().ToString("N");
        var result = await service.RevokeAsync(
        Caller(identity),
        courseId,
        delegationId,
        correlationId,
        cancellationToken);
        return result.Outcome == DelegationOutcome.Revoked
        ? Results.NoContent()
        : Failure(result.Outcome, correlationId);
    }


    private static async Task<IResult> ListAsync(
    Guid courseId,
    IIdentityContext identity,
    ListDelegationsService service,
    ICorrelationContext correlation,
    TimeProvider clock,
    CancellationToken cancellationToken)
    {
        var correlationId = correlation.CorrelationId ?? Guid.NewGuid().ToString("N");
        var result = await service.ListAsync(
        Caller(identity),
        courseId,
        correlationId,
        cancellationToken);
        if (result.Outcome != DelegationOutcome.Listed || result.Delegations is null)
        {
            return Failure(result.Outcome, correlationId);
        }
        var now = clock.GetUtcNow();
        return Results.Ok(new
        {
            delegations = result.Delegations.Select(d => View(d, now, null)),
            correlationId
        });
    }


    // Ista pravila kao MembershipEndpoints (ACC-02): samo potpuno prijavljena sesija (bez MFA na čekanju) daje pozivaoca.
    private static SubjectRef? Caller(IIdentityContext identity) =>
        identity.Current is { IsAuthenticated: true, Level: AuthLevel.Active, UserId: { } userId }
            && userId != Guid.Empty
                ? new SubjectRef(userId.ToString("D"), AccountState.Active)
                : null;


    private static object View(CourseDelegation delegation, DateTimeOffset now, string? correlationId) => new
    {
        id = delegation.Id,
        courseId = delegation.CourseId,
        granteeId = delegation.GranteeId,
        action = delegation.Action,
        grantedBy = delegation.GrantedBy,
        grantedAt = delegation.GrantedAt,
        expiresAt = delegation.ExpiresAt,
        revokedAt = delegation.RevokedAt,
        state = delegation.StateAt(now).ToString(),
        correlationId
    };


    private static IResult Failure(DelegationOutcome outcome, string correlationId) => outcome switch
    {
        DelegationOutcome.Unauthenticated =>
        Error(StatusCodes.Status401Unauthorized, "unauthenticated", correlationId),
        DelegationOutcome.Forbidden => Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),
        DelegationOutcome.InvalidInput => Error(StatusCodes.Status400BadRequest, "invalid_input", correlationId),
        DelegationOutcome.CourseNotFound or DelegationOutcome.NotFound =>
        Error(StatusCodes.Status404NotFound, "not_found", correlationId),
        DelegationOutcome.CourseArchived => Error(StatusCodes.Status409Conflict, "course_archived", correlationId),
        DelegationOutcome.NotActive => Error(StatusCodes.Status409Conflict, "delegation_not_active", correlationId),
        DelegationOutcome.AlreadyActive =>
        Error(StatusCodes.Status409Conflict, "delegation_already_active", correlationId),
        DelegationOutcome.GranteeNotEligible =>
        Error(StatusCodes.Status422UnprocessableEntity, "grantee_not_eligible", correlationId),
        DelegationOutcome.Unavailable =>
        Error(StatusCodes.Status503ServiceUnavailable, "unavailable", correlationId),
        // Greška izvora koja nije nedostupnost (npr. 42703): 500 bez detalja; trag je u log-u (kao ACC-02).
        DelegationOutcome.Failed =>
        Error(StatusCodes.Status500InternalServerError, "unexpected", correlationId),
        _ => Error(StatusCodes.Status500InternalServerError, "unexpected", correlationId)
    };

    private static IResult Error(int statusCode, string error, string correlationId) =>
    Results.Json(new { error, correlationId }, statusCode: statusCode);
}