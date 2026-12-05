
using System.Text.Json;
using Platform.Access.Middleware;
using Platform.Access.Domain.Constants;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.LabMetadata;

namespace Platform.Api.Modules.Laboratories.Api;

public static class LaboratoryMetadataEndpoints
{
    public const string BasePath = "/api/laboratories";
    public const int MaxBodyBytes = 32 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapLaboratoryMetadataEndpoints(
        this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Do not expose handlers with an unresolved storage dependency.
        // The in-memory adapter is Development-only; other environments need
        // an explicitly registered adapter before these routes are available.
        if (!app.ServiceProvider.GetRequiredService<IServiceProviderIsService>()
            .IsService(typeof(ILaboratoryMetadataRepository)))
            return app;

        app.MapGet(
            $"{BasePath}/{{id:guid}}/metadata",
            async (
                Guid id,
                ILaboratoryRepository laboratoryRepository,
                ILaboratoryMetadataRepository metadataRepository,
                CancellationToken cancellationToken) =>
            {
                var laboratory = await laboratoryRepository.GetByIdAsync(id, cancellationToken);
                if (laboratory is null)
                    return Results.NotFound();

                var readResult = await metadataRepository
                    .ReadMetadataAsync(id, cancellationToken);

                if (readResult.Status == MetadataReadStatus.InvalidStoredData)
                    return Results.Problem(
                        statusCode: StatusCodes.Status500InternalServerError,
                        title: "Laboratory metadata could not be read.");

                if (readResult.Status == MetadataReadStatus.NotFound)
                    return Results.NotFound();

                if (readResult.Metadata is not { } metadata)
                    return Results.StatusCode(
                        StatusCodes.Status500InternalServerError);

                return Results.Ok(new LaboratoryMetadataDetailResponse(
                    metadata.LaboratoryId,
                    laboratory.Title,
                    metadata.Objective,
                    metadata.Difficulty,
                    metadata.Type,
                    metadata.Tags));
            })
            .RequireAccess(AccessActions.LabDraftManage.Id, "laboratory", "id");

        app.MapPost(
            $"{BasePath}/{{id:guid}}/metadata",
            async (
                Guid id,
                HttpContext httpContext,
                ILaboratoryRepository laboratoryRepository,
                ILaboratoryMetadataRepository metadataRepository,
                CancellationToken cancellationToken) =>
            {
                // Provera postojanja laboratorije
                var laboratory = await laboratoryRepository.GetByIdAsync(
                    id,
                    cancellationToken);

                if (laboratory is null)
                    return Results.NotFound();

                if (laboratory.Status == LabStatus.Archived)
                    return Results.Conflict(new { error = "laboratory_archived" });

                var (request, error) = await ReadRequestAsync(
                    httpContext, cancellationToken);
                if (error is not null)
                    return error;

                if (request is null)
                    return Results.BadRequest(new
                    {
                        error = "Request body is required."
                    });

                var creationResult = LaboratoryMetadata.Create(
                    id,
                    request.Objective,
                    request.Difficulty,
                    request.Type,
                    request.Tags);

                if (!creationResult.IsSuccess)
                    return Results.ValidationProblem(
                        creationResult.Validation.Errors);

                if (creationResult.Value is not { } metadata)
                    return Results.StatusCode(
                        StatusCodes.Status500InternalServerError);

                var writeResult = await metadataRepository.TryAddAsync(
                    metadata, cancellationToken);

                if (writeResult.Status == MetadataWriteStatus.AlreadyExists)
                {
                    var readResult = await metadataRepository
                        .ReadMetadataAsync(id, cancellationToken);

                    if (readResult.Status == MetadataReadStatus.InvalidStoredData)
                        return Results.Problem(
                            statusCode: StatusCodes.Status500InternalServerError,
                            title: "Laboratory metadata could not be read.");

                    return Results.Conflict(new
                    {
                        error = "Laboratory metadata already exists."
                    });
                }

                if (!writeResult.IsSuccess)
                    return MapWriteFailure(writeResult);

                // Uspesan odgovor
                var response = new LaboratoryMetadataResponse(
                    metadata.LaboratoryId,
                    metadata.Objective,
                    metadata.Difficulty,
                    metadata.Type,
                    metadata.Tags);

                return Results.Created(
                    $"{BasePath}/{id}/metadata",
                    response);
            })
            .RequireAccess(AccessActions.LabDraftManage.Id, "laboratory", "id");


        app.MapPatch(
            $"{BasePath}/{{id:guid}}/metadata",
            async (
                Guid id,
                HttpContext httpContext,
                ILaboratoryRepository laboratoryRepository,
                ILaboratoryMetadataRepository metadataRepository,
                CancellationToken cancellationToken) =>
            {
                var laboratory = await laboratoryRepository.GetByIdAsync(
                    id,
                    cancellationToken);

                if (laboratory is null)
                    return Results.NotFound();

                if (laboratory.Status == LabStatus.Archived)
                    return Results.Conflict(new { error = "laboratory_archived" });

                var readResult = await metadataRepository
                    .ReadMetadataAsync(id, cancellationToken);

                if (readResult.Status == MetadataReadStatus.InvalidStoredData)
                    return Results.Problem(
                        statusCode: StatusCodes.Status500InternalServerError,
                        title: "Laboratory metadata could not be read.");

                if (readResult.Status == MetadataReadStatus.NotFound)
                    return Results.NotFound(new
                    {
                        error = "Laboratory metadata was not found."
                    });

                if (readResult.Metadata is null)
                    return Results.StatusCode(
                        StatusCodes.Status500InternalServerError);

                var (request, error) = await ReadRequestAsync(
                    httpContext, cancellationToken);

                if (error is not null)
                    return error;

                if (request is null)
                    return Results.BadRequest(new
                    {
                        error = "Request body is required."
                    });

                var creationResult = LaboratoryMetadata.Create(
                    id,
                    request.Objective,
                    request.Difficulty,
                    request.Type,
                    request.Tags);

                if (!creationResult.IsSuccess)
                    return Results.ValidationProblem(
                        creationResult.Validation.Errors);

                if (creationResult.Value is not { } updated)
                    return Results.StatusCode(
                        StatusCodes.Status500InternalServerError);

                var writeResult = await metadataRepository.SaveAsync(
                    updated,
                    cancellationToken);

                if (!writeResult.IsSuccess)
                    return MapWriteFailure(writeResult);

                return Results.Ok(new LaboratoryMetadataResponse(
                    updated.LaboratoryId,
                    updated.Objective,
                    updated.Difficulty,
                    updated.Type,
                    updated.Tags));
            })
            .RequireAccess(AccessActions.LabDraftManage.Id, "laboratory", "id");


        return app;
    }

    private static IResult MapWriteFailure(
    MetadataWriteResult result)
    {
        return result.Status switch
        {
            MetadataWriteStatus.AlreadyExists =>
                Results.Conflict(new
                {
                    error = "Laboratory metadata already exists."
                }),

            MetadataWriteStatus.InvalidMetadata =>
                Results.BadRequest(new
                {
                    error = "Invalid laboratory metadata."
                }),

            MetadataWriteStatus.LaboratoryNotFound =>
                Results.NotFound(),

            MetadataWriteStatus.Cancelled =>
                Results.StatusCode(499),

            MetadataWriteStatus.StorageUnavailable =>
                Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Laboratory metadata storage is unavailable."),

            _ => Results.StatusCode(
                StatusCodes.Status500InternalServerError)
        };
    }
    // Bound bytes before deserializing, including requests without Content-Length.
    private static async Task<(LaboratoryMetadataRequest? Request, IResult? Error)> ReadRequestAsync(
        HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxBodyBytes)
            return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));

        if (!context.Request.HasJsonContentType())
            return (null, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));

        var buffer = new byte[MaxBodyBytes + 1];
        var length = await context.Request.Body.ReadAtLeastAsync(
            buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: cancellationToken);
        if (length > MaxBodyBytes)
            return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));

        try
        {
            var request = JsonSerializer.Deserialize<LaboratoryMetadataRequest>(
                buffer.AsSpan(0, length), JsonOptions);
            return request is null
                ? (null, Results.BadRequest(new { error = "Request body is required." }))
                : (request, null);
        }
        catch (JsonException)
        {
            return (null, Results.BadRequest(new { error = "Invalid JSON request." }));
        }
    }
}
