using Microsoft.AspNetCore.Http;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Hand-written <see cref="IAccessSubjectProvider"/> that gives no subject and counts its calls, to prove that a
/// session-bound route never falls through to the provider used for other routes.
/// </summary>
internal sealed class RecordingAccessSubjectProvider : IAccessSubjectProvider
{
    public int CallCount { get; private set; }

    public ValueTask<SubjectRef?> GetSubjectAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        return ValueTask.FromResult<SubjectRef?>(null);
    }
}
