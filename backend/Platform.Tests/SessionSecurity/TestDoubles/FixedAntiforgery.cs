using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Hand-written <see cref="IAntiforgery"/> that always issues the same synthetic token pair and
/// counts how often a pair was requested (US-15). Validation always succeeds; it is not used by
/// the callers this double supports.
/// </summary>
internal sealed class FixedAntiforgery : IAntiforgery
{
    public const string CookieToken = "synthetic-csrf-cookie-token";
    public const string RequestToken = "synthetic-csrf-request-token";

    public int IssuedCount { get; private set; }

    public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => GetTokens(httpContext);

    public AntiforgeryTokenSet GetTokens(HttpContext httpContext)
    {
        IssuedCount++;
        return new AntiforgeryTokenSet(RequestToken, CookieToken, "RequestVerificationToken", "X-CSRF-TOKEN");
    }

    public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);

    public void SetCookieTokenAndHeader(HttpContext httpContext)
    {
    }

    public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
}
