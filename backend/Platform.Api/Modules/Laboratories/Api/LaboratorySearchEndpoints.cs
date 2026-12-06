using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Platform.Access.Middleware;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Modules.Laboratories.Api;

internal static class LaboratorySearchEndpoints
{
    private const string SearchQueryParameter = "q";

    public static void MapRoutes(RouteGroupBuilder group)
    {
        var search = group.MapGroup("").AddEndpointFilter(CompleteAsync);
        search.MapGet("/search", SearchAsync)
            .RequireAccess(LabActions.Search).RequireLabAccess(LabActions.Search);
        search.MapGet("/search/filters", GetOptionsAsync)
            .RequireAccess(LabActions.Search).RequireLabAccess(LabActions.Search);
    }

    private static async ValueTask<object?> CompleteAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var completed = await PersistenceOperation.RunAsync(() => next(invocation).AsTask(), http.RequestAborted);
        return completed switch
        {
            PersistenceResult<object?>.Success { Value: { } response } => response,
            PersistenceResult<object?>.Canceled when http.RequestAborted.IsCancellationRequested =>
                Results.StatusCode(StatusCodes.Status499ClientClosedRequest),
            _ => Unavailable(http)
        };
    }

    private static async Task<IResult> SearchAsync(HttpContext http,
        [FromServices] LaboratorySearchService service, [FromServices] IIdentityContext caller)
    {
        http.Response.Headers.CacheControl = "no-store";

        IQueryCollection parameters = http.Request.Query;
        StringValues query = parameters[SearchQueryParameter];
        if (query.Count > 1)
            return InvalidQuery();

        LabSearchFilters filters = LabSearchFilters.Bind(parameters
            .Where(parameter => parameter.Key != SearchQueryParameter)
            .Select(parameter => (parameter.Key, (IReadOnlyList<string?>)parameter.Value.ToArray())));
        if (!filters.ParametersBound)
            return InvalidQuery();

        LabSearchResult result = await service.SearchAsync(
            query.Count == 0 ? null : query[0], caller, http.RequestAborted, filters);
        return result.Status switch
        {
            LabSearchStatus.Ok => Results.Ok(new LaboratorySearchResponse(
                result.Items.Select(hit => new LaboratorySearchItem(hit.Id, hit.Title, hit.Status, hit.CreatedAt)).ToList(),
                result.Truncated)),
            LabSearchStatus.InvalidQuery => InvalidQuery(),
            LabSearchStatus.FiltersUnavailable => Results.Json(
                new ApiErrorResponse(LabErrorCodes.FiltersUnavailable, "Laboratory filters are currently unavailable."),
                statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => AccessOrUnexpectedFailure(result.Status, http),
        };
    }

    private static async Task<IResult> GetOptionsAsync(HttpContext http,
        [FromServices] LaboratorySearchOptionsService service, [FromServices] IIdentityContext caller)
    {
        http.Response.Headers.CacheControl = "no-store";
        LabSearchFilterOptions options = await service.GetAsync(caller, http.RequestAborted);
        if (options.Status != LabSearchStatus.Ok)
            return AccessOrUnexpectedFailure(options.Status, http);

        var response = options.Values.ToDictionary(option => option.Key, option => (object)option.Value);
        response.Add("metadataAvailable", options.MetadataAvailable);
        return Results.Ok(response);
    }

    private static IResult AccessOrUnexpectedFailure(LabSearchStatus status, HttpContext http) => status switch
    {
        LabSearchStatus.Unauthenticated => Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthenticated"),
        LabSearchStatus.Forbidden => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Access denied"),
        LabSearchStatus.Canceled => Results.StatusCode(StatusCodes.Status499ClientClosedRequest),
        _ => Unavailable(http),
    };

    private static IResult Unavailable(HttpContext http)
    {
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Laboratories.Api")
            .LogError("Laboratory search operation failed, traceId={TraceId}", http.TraceIdentifier);
        return LaboratoriesEndpoints.UnexpectedError(http);
    }

    private static IResult InvalidQuery() =>
        Results.BadRequest(new ApiErrorResponse(
            LabErrorCodes.InvalidQuery,
            $"Search text (q) must not exceed {LabTitleSearch.MaxQueryLength} characters or contain control characters; filter values must be valid."));
}
