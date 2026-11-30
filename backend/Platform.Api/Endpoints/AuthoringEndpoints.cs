using Platform.Access.Middleware;
using Microsoft.AspNetCore.Mvc;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Interfaces.Identity;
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

//the server assigns the identifiers, owner, status and initial version
public sealed record CreateDraftRequest(string? Title, string? Goal, string? Type);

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

    public static async Task<IResult> CreateDraftAsync([FromBody] CreateDraftRequest? request, HttpContext context, [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
                                                        AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts, CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        //resolve the author from the validated session and check access
        var(denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision, AuthoringActions.DraftCreate, null, correlationId, cancellationToken);

        if(denied is not null) return denied;

        //reject missing body or an unsupported laboratory type
        if(request is null || !Enum.TryParse<LabType>(request.Type, out var type) || !Enum.IsDefined(type))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request", correlationId);
        }

        try
        {
            //existing domain rules validate the title and goal
            var content = LabContent.Create(request.Title, request.Goal, type);

            //the service assigns the draft ID and stores the authenticated owner
            var draft = await drafts.CreateDraftAsync(actorId, content, cancellationToken);

            return Results.Json(ToResponse(draft, correlationId), statusCode: StatusCodes.Status201Created);
        }
        catch(DomainRuleException ex)
        {
            return MapError(ex, correlationId);
        }
    }

    public static async Task<IResult> GetDraftAsync(Guid draftId, HttpContext context, [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
                                                        AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts, CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        //check authoring access for the requested draft
        var(denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision, AuthoringActions.DraftRead, new ResourceRef(AuthoringActions.DraftResourceType, draftId.ToString("D")), correlationId, cancellationToken);

        if(denied is not null) return denied;

        try
        {
            //the service checks ownership before returning the draft
            var draft = await drafts.GetDraftAsync(actorId, draftId, cancellationToken);

            return Results.Ok(ToResponse(draft, correlationId));
        }
        catch(DomainRuleException ex)
        {
            //foreign and missing drafts have the same public response
            if(ex.Code == AuthoringErrorCodes.NotFound)
            {
                return Error(StatusCodes.Status404NotFound, "draft_not_found", correlationId);
            }

            return MapError(ex, correlationId);
        }
    }

    public static async Task<IResult> UpdateDraftAsync(Guid draftId, [FromBody] UpdateDraftRequest? request, HttpContext context, [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
                                                        AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts, CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        var(denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision, AuthoringActions.DraftEdit, new ResourceRef(AuthoringActions.DraftResourceType, draftId.ToString("D")), correlationId, cancellationToken);

        if(denied is not null) return denied;

        //a valid update includes content and the version the author last loaded
        if(request is null || request.ExpectedVersion < 1 || !Enum.TryParse<LabType>(request.Type, out var type) || !Enum.IsDefined(type))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request", correlationId);
        }

        try
        {
            var content = LabContent.Create(request.Title, request.Goal, type);

            //the service checks ownership, draft status and version
            var draft = await drafts.EditDraftAsync(actorId, draftId, request.ExpectedVersion, content, cancellationToken);
            return Results.Ok(ToResponse(draft, correlationId));
        }
        catch(DomainRuleException ex)
        {
            if(ex.Code == AuthoringErrorCodes.NotFound)
            {
                return Error(StatusCodes.Status404NotFound, "draft_not_found", correlationId);
            }

            if(ex.Code == AuthoringErrorCodes.DraftNotEditable)
            {
                return Error(StatusCodes.Status409Conflict, "draft_not_editable", correlationId);
            }

            return MapError(ex, correlationId);
        }
    }

    public static async Task<IResult> ListDraftAsync(HttpContext context, [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
                                                        AuthoringAccessDecision accessDecision, [FromServices] DraftService drafts, CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        var(denied, actorId) = await AuthorizeAsync(context, subjectResolver, accessDecision, AuthoringActions.DraftList, null, correlationId, cancellationToken);

        if(denied is not null) return denied;

        try
        {
            //the service selects drafts using the authenticated author's ID
            var items = await drafts.ListDraftAsync(actorId, cancellationToken);
            return Results.Ok(new DraftListResponse(items.Select(draft => ToResponse(draft, correlationId)).ToList(), correlationId));
        }
        catch(DomainRuleException ex)
        {
            return MapError(ex, correlationId);
        }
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

        try
        {
            var templates = await catalog.ListAsync(actorId, cancellationToken);
            return Results.Ok(new TemplateListResponse(
                templates.Select(ToResponse).ToList(),
                correlationId));
        }
        catch (DomainRuleException ex)
        {
            return MapError(ex, correlationId);
        }
    }

    public static async Task<IResult> CopyTemplateAsync(
        Guid templateId,
        HttpContext context,
        //IRequestSubjectResolver subjectResolver,
        [FromKeyedServices("AuthoringSession")] IRequestSubjectResolver subjectResolver,
        AuthoringAccessDecision accessDecision,
        [FromServices] DraftService drafts,
        CancellationToken cancellationToken)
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

        try
        {
            var draft = await drafts.CreateDraftFromTemplateAsync(actorId, templateId, cancellationToken);
            return Results.Json(ToResponse(draft, correlationId), statusCode: StatusCodes.Status201Created);
        }
        catch (DomainRuleException ex)
        {
            return MapError(ex, correlationId);
        }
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

    private static IResult MapError(DomainRuleException ex, string correlationId) => ex.Code switch
    {
        AuthoringErrorCodes.Forbidden => Error(StatusCodes.Status403Forbidden, "forbidden", correlationId),
        AuthoringErrorCodes.NotFound => Error(StatusCodes.Status404NotFound, "template_not_found", correlationId),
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
