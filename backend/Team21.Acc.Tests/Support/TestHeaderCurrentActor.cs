using Microsoft.AspNetCore.Http;
using Team21.Acc.Core.Interfaces;

namespace Team21.Acc.Tests.Support;

/// <summary>
/// Supplies an actor for isolated endpoint tests.
/// </summary>
internal sealed class TestHeaderCurrentActor : ICurrentActor
{
    public const string HeaderName = "X-Test-User";

    public TestHeaderCurrentActor(IHttpContextAccessor accessor)
    {
        var headers = accessor.HttpContext?.Request.Headers;
        if (headers is null || !headers.TryGetValue(HeaderName, out var values) || values.Count != 1)
            return;

        if (Guid.TryParse(values[0], out var userId) && userId != Guid.Empty)
            UserId = userId;
    }

    public Guid? UserId { get; }

    public bool IsAuthenticated => UserId is not null;
}
