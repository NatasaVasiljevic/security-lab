using Platform.Access.Middleware;
using Platform.Api.Contracts.Identity;
using Platform.Api.Modules.Identity.RateLimiting;
using Platform.Identity.Services.Access;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Enums.Accounts;

namespace Platform.Api.Endpoints.Identity;

public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/admin/accounts", CreateAccountAsync)
             .RequireAccess(CreateAccountPolicy.ActionId)
             .RequireRateLimiting(RateLimitPolicies.AccountCreate); // SEC-04: 429 with Retry-After
        return app;
    }

    private static async Task<IResult> CreateAccountAsync(
        CreateAccountRequest? body,
        HttpContext context,
        IAccountRegistration registration,
        IAccessSubjectProvider subjects,
        CancellationToken cancellationToken)
    {
        var correlationId = context.TraceIdentifier;

        // The administrator is the subject the Access middleware has just allowed for identity.account.create
        // (the server-side session). Never taken from the body or a header. It becomes the Audit actor.
        var subject = await subjects.GetSubjectAsync(context, cancellationToken);
        if (subject is null || !Guid.TryParse(subject.Id, out var administratorId) || administratorId == Guid.Empty)
            return Results.Json(new { error = "unauthenticated", correlationId }, statusCode: StatusCodes.Status401Unauthorized);

        if (body is null)
        {
            return Results.BadRequest(new
            {
                error = "invalid_input",
                errors = new[] { "Request body is required" },
                correlationId
            });
        }

        var result = await registration.RegisterAsync(
            new RegisterAccountCommand(body.Email ?? string.Empty, body.Password ?? string.Empty, administratorId),
            cancellationToken);

        return result.Outcome switch
        {
            RegistrationOutcome.Created => Results.Created(
                $"/api/admin/accounts/{result.AccountId}",
                new { id = result.AccountId, correlationId }),
            RegistrationOutcome.IdentifierTaken => Results.Conflict(
                new { error = "identifier_taken", correlationId }),
            RegistrationOutcome.InvalidInput => Results.BadRequest(
                new { error = "invalid_input", errors = result.Errors, correlationId }),
             // Database or Audit failure: success is not confirmed. If the commit itself failed the account may exist,
             // so the client checks before trying again. No internal detail is sent.
            _ => Results.Json(
                new { error = "unavailable", correlationId },
                statusCode: StatusCodes.Status503ServiceUnavailable)
        };
    }
}