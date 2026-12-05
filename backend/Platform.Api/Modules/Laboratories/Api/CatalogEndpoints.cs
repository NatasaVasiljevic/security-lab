
using Platform.Access.Middleware;
using Platform.Api.Middleware;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.LabVisibility.Contracts;
using Platform.Identity.Models.Sessions;

namespace Platform.Api.Modules.Laboratories.Api;

public static class CatalogEndpoints
{
    public static IEndpointRouteBuilder MapCatalogEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/catalog")
            .WithTags("Laboratory catalog");

        group.MapGet("/", ListSafelyAsync).RequireAccess(CatalogReadPolicy.ActionId);
        group.MapGet("/{id:guid}", DetailSafelyAsync).RequireAccess(CatalogReadPolicy.ActionId);

        return app;
    }

    private static Task<IResult> ListSafelyAsync(
        string? search, string? difficulty, string? type, string? tag,
        HttpContext http, CatalogService catalog, ILabPublicContentReader contentReader,
        ICourseMembership membership, IAccountStatusReader accounts, CancellationToken ct)
        => ExecuteReadAsync(() => ListAsync(search, difficulty, type, tag,
            http, catalog, contentReader, membership, accounts, ct), ct);

    private static Task<IResult> DetailSafelyAsync(
        Guid id, HttpContext http, CatalogService catalog, ILabPublicContentReader contentReader,
        ICourseMembership membership, IAccountStatusReader accounts, CancellationToken ct)
        => ExecuteReadAsync(() => DetailAsync(id, http, catalog, contentReader, membership, accounts, ct), ct);

    private static async Task<IResult> ExecuteReadAsync(Func<Task<IResult>> read, CancellationToken ct)
    {
        var result = await CatalogReadOperation.RunAsync(async () =>
            CatalogReadResult<IResult>.Success(await read()), ct);
        return result.IsSuccess ? result.Value : MapFailure(result.Status);
    }

    private static IResult MapFailure(CatalogReadStatus status) => status switch
    {
        CatalogReadStatus.NotFound => Results.NotFound(),
        CatalogReadStatus.InvalidInput => Results.BadRequest(),
        CatalogReadStatus.Cancelled => Results.StatusCode(499),
        _ => Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Laboratory catalog is temporarily unavailable.")
    };

    private static async Task<IResult> ListAsync(
        string? search,
        string? difficulty,
        string? type,
        string? tag,
        HttpContext http,
        CatalogService catalog,
        ILabPublicContentReader contentReader,
        ICourseMembership membership,
        IAccountStatusReader accounts,
        CancellationToken ct)
    {
        var session = http.Items[SessionCheckMiddleware.SessionItemKey]
            as ValidateSession;

        if (session is not { Level: AuthLevel.Active } ||
            session.UserId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var userId = session.UserId;

        var account = await accounts.FindAsync(userId, ct);

        if (account is not { Status: AccountStatus.Active })
        {
            return Results.Unauthorized();
        }

        var filter = new CatalogLaboratoryFilter(
            search, difficulty, type, tag);

        var result = await catalog.GetCatalogAsync(filter, ct);
        if (!result.IsSuccess)
            return MapFailure(result.Status);

        var laboratories = result.Value;
        var visible = new List<CatalogLaboratoryResponse>();

        foreach (var lab in laboratories)
        {
            var content = await contentReader.GetAsync(lab.Id, ct);

            if (content is null)
                continue;

            var role = await membership.GetRoleAsync(
                content.CourseId, userId, ct);

            if (CatalogVisibilityPolicy.CanView(content, role))
            {
                visible.Add(lab);
            }
        }

        return Results.Ok(visible);
    }

    private static async Task<IResult> DetailAsync(
        Guid id,
        HttpContext http,
        CatalogService catalog,
        ILabPublicContentReader contentReader,
        ICourseMembership membership,
        IAccountStatusReader accounts,
        CancellationToken ct)
    {
        var session = http.Items[SessionCheckMiddleware.SessionItemKey]
            as ValidateSession;

        if (session is not { Level: AuthLevel.Active } ||
            session.UserId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var userId = session.UserId;

        var account = await accounts.FindAsync(userId, ct);

        if (account is not { Status: AccountStatus.Active })
        {
            return Results.Unauthorized();
        }

        var content = await contentReader.GetAsync(id, ct);

        if (content is null)
        {
            return Results.NotFound();
        }

        var role = await membership.GetRoleAsync(
            content.CourseId, userId, ct);

        if (!CatalogVisibilityPolicy.CanView(content, role))
        {
            return Results.NotFound();
        }

        var result = await catalog.GetLaboratoryAsync(id, ct);
        return result.IsSuccess ? Results.Ok(result.Value) : MapFailure(result.Status);
    }
}
