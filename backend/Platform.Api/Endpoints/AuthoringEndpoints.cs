using Platform.Access.Middleware;
using Microsoft.AspNetCore.Mvc;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Identity.Interfaces.Access;
using AuthoringAccessDecision = Platform.Access.Contracts.IAccessDecision;
using Platform.Authoring.Application;
using Platform.Authoring.Domain;

namespace Platform.Api.Endpoints;

public sealed record TemplateResponse(Guid Id, string Name, string Title, string Goal, string Type);

public sealed record TemplateListResponse(IReadOnlyList<TemplateResponse> Templates, string CorrelationId);

public sealed record DraftResponse(
    Guid Id,
    Guid LabId,
    Guid? SourceTemplateId,
    Guid OwnerId,
    string Status,
    int Version,
    string Title,
    string Goal,
    string Type,
    string CorrelationId);

public sealed record AuthoringErrorResponse(string Error, string CorrelationId);

//the server assigns the draft id, owner, status and initial version; LabId is the id of an existing laboratory (LAB)
public sealed record CreateDraftRequest(Guid? LabId, string? Title, string? Goal, string? Type);

//copying a template needs the laboratory the new draft belongs to
public sealed record CopyTemplateRequest(Guid? LabId);

//ExpectedVersion identifies the draft version the author last loaded
public sealed record UpdateDraftRequest(string? Title, string? Goal, string? Type, int ExpectedVersion);

//each item uses the existing draft response shared with AUT-06
public sealed record DraftListResponse(IReadOnlyList<DraftResponse> Drafts, string CorrelationId);

/// <summary>
/// AUT-06 endpoints: list the laboratory templates and create a draft from one.
/// Every request is decided by the platform access module first (the caller comes from the server-side
/// subject resolver, never from the request), and the use case checks authorization again.
/// </summary>
public static class AuthoringEndpoints
{
    public static IEndpointRouteBuilder MapAuthoringEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/authoring/templates", ListTemplatesAsync).RequireAccess(AuthoringActions.TemplateList);
        app.MapPost("/api/authoring/templates/{templateId:guid}/drafts", CopyTemplateAsync).RequireAccess(AuthoringActions.TemplateCopy, AuthoringActions.TemplateResourceType, "templateId");
        app.MapPost("/api/authoring/drafts", CreateDraftAsync).RequireAccess(AuthoringActions.DraftCreate);
        app.MapGet("/api/authoring/drafts/{draftId:guid}", GetDraftAsync).RequireAccess(AuthoringActions.DraftRead, AuthoringActions.DraftResourceType, "draftId");
        app.MapGet("/api/authoring/drafts", ListDraftAsync).RequireAccess(AuthoringActions.DraftList);
        app.MapPut("/api/authoring/drafts/{draftId:guid}", UpdateDraftAsync).RequireAccess(AuthoringActions.DraftEdit, AuthoringActions.DraftResourceType, "draftId");
        return app;
    }

    public static async Task<IResult> CreateDraftAsync([FromBody] CreateDraftRequest? request, HttpContext context, [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver, AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts, CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        var(denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision,
            AuthoringActions.DraftCreate, null, correlationId, cancellationToken);

        if(denied is not null) return denied;

        if (request is null || !Enum.TryParse<LabType>(request.Type, out var type) || !Enum.IsDefined(type))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request", correlationId);
        }

        //invalid content is an expected failure of the request, not an exception
        var created = LabContent.Create(request.Title, request.Goal, type);
        if (created is not AuthoringResult<LabContent>.Success { value: var content })
        {
            return MapError(CodeOf(created), correlationId);
        }

        var result = await drafts.CreateDraftAsync(actorId, request.LabId ?? Guid.Empty, content, cancellationToken);

        //translate the service result into the existing HTTP response
        return result switch
        {
            AuthoringResult<LabDraft>.Success success =>
                Results.Json(ToResponse(success.value, correlationId),
                    statusCode: StatusCodes.Status201Created),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.Forbidden } =>
                Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.LaboratoryNotFound } =>
                Error(StatusCodes.Status404NotFound, "laboratory_not_found", correlationId),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.InvalidId } =>
                Error(StatusCodes.Status400BadRequest, "invalid_request", correlationId),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.Conflict } =>
                Error(StatusCodes.Status409Conflict, "conflict", correlationId),

            _ => Error(StatusCodes.Status500InternalServerError, "internal_error", correlationId)
        };
    }

    public static async Task<IResult> GetDraftAsync(Guid draftId, HttpContext context, [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
                                                        AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts, CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        //check authoring access for the requested draft
        var(denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision, AuthoringActions.DraftRead, new ResourceRef(AuthoringActions.DraftResourceType, draftId.ToString("D")), correlationId, cancellationToken);

        if(denied is not null) return denied;

        var result = await drafts.GetDraftAsync(actorId, draftId, cancellationToken);

        //translate the service result into the existing HTTP contract
        return result switch
        {
            AuthoringResult<LabDraft>.Success success => Results.Ok(ToResponse(success.value, correlationId)),
            AuthoringResult<LabDraft>.Failure{ code: AuthoringErrorCodes.NotFound } => Error(StatusCodes.Status404NotFound, "draft_not_found", correlationId),
            AuthoringResult<LabDraft>.Failure{ code: AuthoringErrorCodes.Forbidden } => Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),
            _ => Error(StatusCodes.Status500InternalServerError, "internal_error", correlationId)
        }        ;
    }


        public static async Task<IResult> UpdateDraftAsync(
        Guid draftId, [FromBody] UpdateDraftRequest? request, HttpContext context,
        [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
        AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts,
        CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        var (denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision,
            AuthoringActions.DraftEdit,
            new ResourceRef(AuthoringActions.DraftResourceType, draftId.ToString("D")),
            correlationId, cancellationToken);

        if (denied is not null) return denied;

        if (request is null || request.ExpectedVersion < 1 ||
            !Enum.TryParse<LabType>(request.Type, out var type) || !Enum.IsDefined(type))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request", correlationId);
        }

        var created = LabContent.Create(request.Title, request.Goal, type);
        if (created is not AuthoringResult<LabContent>.Success { value: var content })
        {
            return MapError(CodeOf(created), correlationId);
        }

        var result = await drafts.EditDraftAsync(
            actorId, draftId, request.ExpectedVersion, content, cancellationToken);

        return result switch
        {
            AuthoringResult<LabDraft>.Success success =>
                Results.Ok(ToResponse(success.value, correlationId)),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.Forbidden } =>
                Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.NotFound } =>
                Error(StatusCodes.Status404NotFound, "draft_not_found", correlationId),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.Conflict } =>
                Error(StatusCodes.Status409Conflict, "conflict", correlationId),

            AuthoringResult<LabDraft>.Failure { code: AuthoringErrorCodes.DraftNotEditable } =>
                Error(StatusCodes.Status409Conflict, "draft_not_editable", correlationId),

            _ => Error(StatusCodes.Status500InternalServerError, "internal_error", correlationId)
        };
    }

    public static async Task<IResult> ListDraftAsync(HttpContext context, [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver, AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts, CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        var (denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision,
            AuthoringActions.DraftList, null, correlationId, cancellationToken);

        if (denied is not null) return denied;

        var result = await drafts.ListDraftAsync(actorId, cancellationToken);

        //keep the existing response shape while handling explicit results
        return result switch
        {
            AuthoringResult<IReadOnlyList<LabDraft>>.Success success =>
                Results.Ok(new DraftListResponse(
                    success.value.Select(draft => ToResponse(draft, correlationId)).ToList(),
                    correlationId)),

            AuthoringResult<IReadOnlyList<LabDraft>>.Failure { code: AuthoringErrorCodes.Forbidden } =>
                Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),

            _ => Error(StatusCodes.Status500InternalServerError, "internal_error", correlationId)
        };
    }
    public static async Task<IResult> ListTemplatesAsync(
        HttpContext context,
        //IRequestSubjectResolver subjectResolver,
        [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
        AuthoringAccessDecision accessDecision,
        [FromServices] TemplateCatalogService catalog,
        CancellationToken cancellationToken)
    {
        var correlationId = Guid.NewGuid().ToString("N");

        var (denied, actorId) = await AuthorizeAsync(
            context, subjectResolver, accessDecision, AuthoringActions.TemplateList, null, correlationId, cancellationToken);
        if (denied is not null) return denied;

        var result = await catalog.ListAsync(actorId, cancellationToken);
        return result switch
        {
            AuthoringResult<IReadOnlyList<LabTemplate>>.Success success =>
                Results.Ok(new TemplateListResponse(
                    success.value.Select(ToResponse).ToList(),
                    correlationId)),

            _ => MapError(CodeOf(result), correlationId)
        };
    }

    public static async Task<IResult> CopyTemplateAsync(
        Guid templateId,
        HttpContext context,
        //IRequestSubjectResolver subjectResolver,
        [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
        AuthoringAccessDecision accessDecision,
        [FromServices] DraftService drafts,
        CancellationToken cancellationToken,
        [FromBody] CopyTemplateRequest? request = null)
    {
        var correlationId = Guid.NewGuid().ToString("N");

        var (denied, actorId) = await AuthorizeAsync(
            context,
            subjectResolver,
            accessDecision,
            AuthoringActions.TemplateCopy,
            new ResourceRef(AuthoringActions.TemplateResourceType, templateId.ToString("D")),
            correlationId,
            cancellationToken);
        if (denied is not null) return denied;

        var result = await drafts.CreateDraftFromTemplateAsync(actorId, templateId, request?.LabId ?? Guid.Empty, cancellationToken);
        return result switch
        {
            AuthoringResult<LabDraft>.Success success =>
                Results.Json(ToResponse(success.value, correlationId), statusCode: StatusCodes.Status201Created),

            _ => MapError(CodeOf(result), correlationId)
        };
    }

    private static async Task<(IResult? Denied, Guid ActorId)> AuthorizeAsync(
        HttpContext context,
        IRequestSubjectResolver subjectResolver,
        AuthoringAccessDecision accessDecision,
        string action,
        ResourceRef? resource,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var subject = subjectResolver.Resolve(context);

        var decision = await accessDecision.DecideAsync(
            new AccessRequest(subject, action, resource, correlationId),
            cancellationToken);

        if (decision.Outcome != AccessOutcome.Allow)
        {
            return (decision.DenialReason == AccessDenialReason.Unauthenticated
                ? Error(StatusCodes.Status401Unauthorized, "unauthenticated", correlationId)
                : Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),
                Guid.Empty);
        }

        // The owner of a new draft is always the authenticated account, never a value from the request.
        if (subject is null || !Guid.TryParse(subject.Id, out var actorId) || actorId == Guid.Empty)
            return (Error(StatusCodes.Status403Forbidden, "forbidden", correlationId), Guid.Empty);

        return (null, actorId);
    }

    //the error code of a failed result (empty for a success, which callers have already handled)
    private static string CodeOf<T>(AuthoringResult<T> result) =>
        result is AuthoringResult<T>.Failure failure ? failure.code : string.Empty;

    private static IResult MapError(string code, string correlationId) => code switch
    {
        AuthoringErrorCodes.Forbidden => Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),
        AuthoringErrorCodes.NotFound => Error(StatusCodes.Status404NotFound, "template_not_found", correlationId),
        AuthoringErrorCodes.LaboratoryNotFound => Error(StatusCodes.Status404NotFound, "laboratory_not_found", correlationId),
        AuthoringErrorCodes.Conflict => Error(StatusCodes.Status409Conflict, "conflict", correlationId),
        _ => Error(StatusCodes.Status400BadRequest, "invalid_request", correlationId),
    };

    private static IResult Error(int statusCode, string error, string correlationId) =>
        Results.Json(new AuthoringErrorResponse(error, correlationId), statusCode: statusCode);

    private static TemplateResponse ToResponse(LabTemplate t) =>
        new(t.Id, t.Name, t.Content.Title, t.Content.Goal, t.Content.Type.ToString());

    private static DraftResponse ToResponse(LabDraft d, string correlationId) =>
        new(d.Id, d.LabId, d.SourceTemplateId, d.OwnerId, d.Status.ToString(), d.Version,
            d.Content.Title, d.Content.Goal, d.Content.Type.ToString(), correlationId);
}
