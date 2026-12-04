using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Access.Contracts;
using Platform.Access.Middleware;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Development;
using Platform.Api.Interfaces.Identity;

namespace Platform.Api.Modules.Access.Development;

public sealed record Acc08DevelopmentEndpointMetadata;

public sealed class Acc08DevelopmentSubjectProvider(IAccessSubjectProvider inner) : IAccessSubjectProvider
{
    public static readonly IReadOnlyDictionary<string, Guid> Personas =
        new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
        {
            ["administrator"] = AccessDevelopmentSeed.Administrator,
            ["student-a"] = AccessDevelopmentSeed.StudentA,
            ["student-b"] = AccessDevelopmentSeed.StudentB,
            ["blocked-student-a"] = AccessDevelopmentSeed.BlockedStudentA,
            ["teacher-a"] = AccessDevelopmentSeed.TeacherA,
            ["teacher-b"] = AccessDevelopmentSeed.TeacherB,
            ["assistant-a"] = AccessDevelopmentSeed.AssistantA,
            ["former-student-a"] = AccessDevelopmentSeed.FormerStudentA
        };

    public async ValueTask<SubjectRef?> GetSubjectAsync( HttpContext httpContext,CancellationToken cancellationToken = default)
    {
        if (httpContext.GetEndpoint()?.Metadata.GetMetadata<Acc08DevelopmentEndpointMetadata>() is null)
        {
            return await inner.GetSubjectAsync(httpContext, cancellationToken);
        }

        var persona = httpContext.Request.RouteValues.TryGetValue("persona", out var rawPersona) ? Convert.ToString(rawPersona) : null;

        if (persona is null || !Personas.TryGetValue(persona, out var accountId))
        {
            return null;
        }

        var state = string.Equals(persona, "blocked-student-a", StringComparison.OrdinalIgnoreCase)
            ? AccountState.Blocked
            : AccountState.Active;
        return new SubjectRef(accountId.ToString("D"), state);
    }
}

public static class Acc08DevelopmentEndpoints
{
    public const string DevelopmentSourcesKey = "Access:DevelopmentSources";

    public static bool Enabled(IHostEnvironment environment, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);

        return environment.IsDevelopment() && string.Equals(configuration[DevelopmentSourcesKey],"true", StringComparison.OrdinalIgnoreCase);
    }

    public static AccessResult AddAcc08DevelopmentEndpoints(this IServiceCollection services)
    {
        var original = services.LastOrDefault(
            descriptor => descriptor.ServiceType == typeof(IAccessSubjectProvider) &&
                          !descriptor.IsKeyedService);
        if (original is null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                "Register the final IAccessSubjectProvider before adding ACC-08 Development identity.");
        }

        services.Remove(original);
        services.AddScoped<IAccessSubjectProvider>(provider =>
        {
            IAccessSubjectProvider inner = original switch
            {
                { ImplementationInstance: IAccessSubjectProvider instance } => instance,
                { ImplementationFactory: { } factory } =>
                    (IAccessSubjectProvider)factory(provider),
                _ => (IAccessSubjectProvider)ActivatorUtilities.CreateInstance(
                    provider,
                    original.ImplementationType!)
            };

            return new Acc08DevelopmentSubjectProvider(inner);
        });

        return AccessResult.Success;
    }

    public static WebApplication MapAcc08DevelopmentEndpoints(this WebApplication app, IHostEnvironment environment, IConfiguration configuration)
    {
        if (!Enabled(environment, configuration))
        {
            return app;
        }

        var group = app.MapGroup("/api/acc08-demo/{persona}")
            .WithTags("ACC-08 Development demo")
            .WithMetadata(new Acc08DevelopmentEndpointMetadata())
            // These synthetic personas have no Identity session. Every route still requires an Access decision.
            .AllowAnonymous();

        group.MapGet("/attempts/{id:guid}", static (string persona, Guid id) =>
                DemoResult(persona, "attempt.read", "attempt", id))
            .RequireAccess("attempt.read", "attempt", "id");

        group.MapPost("/attempts/{id:guid}/submit", static (string persona, Guid id) =>
                DemoResult(persona, "attempt.submit", "attempt", id))
            .RequireAccess("attempt.submit", "attempt", "id");

        group.MapGet("/attempts/{id:guid}/review", static (string persona, Guid id) =>
                DemoResult(persona, "attempt.review", "attempt", id))
            .RequireAccess("attempt.review", "attempt", "id");

        group.MapGet("/attempts/{id:guid}/course", static (string persona, Guid id) =>
                DemoResult(persona, "attempt.read.course", "attempt", id))
            .RequireAccess("attempt.read.course", "attempt", "id");

        group.MapPost("/attempts/create/{id:guid}", static (string persona, Guid id) =>
                DemoResult(persona, "attempt.create", "assignment", id))
            .RequireAccess("attempt.create", "assignment", "id");

        group.MapGet("/assignments/{id:guid}/own", static (string persona, Guid id) =>
                DemoResult(persona, "assignment.read.own", "assignment", id))
            .RequireAccess("assignment.read.own", "assignment", "id");

        group.MapPut("/assignments/{id:guid}/manage", static (string persona, Guid id) =>
                DemoResult(persona, "assignment.manage", "assignment", id))
            .RequireAccess("assignment.manage", "assignment", "id");

        group.MapGet("/labs/{id:guid}", static (string persona, Guid id) =>
                DemoResult(persona, "lab.read", "laboratory", id))
            .RequireAccess("lab.read", "laboratory", "id");

        group.MapPut("/labs/{id:guid}/draft", static (string persona, Guid id) =>
                DemoResult(persona, "lab.draft.manage", "laboratory", id))
            .RequireAccess("lab.draft.manage", "laboratory", "id");

        group.MapPost("/labs/{id:guid}/publish", static (string persona, Guid id) =>
                DemoResult(persona, "lab.revision.publish", "laboratory", id))
            .RequireAccess("lab.revision.publish", "laboratory", "id");

        group.MapGet("/labs/{id:guid}/criteria", static (string persona, Guid id) =>
                DemoResult(persona, "lab.criteria.hidden.read", "laboratory", id))
            .RequireAccess("lab.criteria.hidden.read", "laboratory", "id");

        return app;
    }

    private static IResult DemoResult(
        string persona,
        string action,
        string resourceType,
        Guid resourceId) =>
        Results.Ok(new
        {
            outcome = "Allow",
            persona,
            action,
            resource = new
            {
                type = resourceType,
                id = resourceId.ToString("D")
            }
        });
}
