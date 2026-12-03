using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.AspNet;

namespace Platform.Audit.Tests.CourseViewQueries;

[TestFixture]
public sealed class HttpCourseAuditViewContextProviderTests
{
    private static readonly Guid Account = Guid.Parse("15000000-0000-4000-8000-000000000001");

    [Test]
    public async Task NoHttpContext_ReturnsNoViewer_WithoutCallingTheSubjectProvider()
    {
        var subjects = new SubjectProvider();
        var adapter = new HttpCourseAuditViewContextProvider(new HttpContextAccessor(), subjects, new Correlation());

        Assert.That(await adapter.GetCurrentAsync(), Is.Null);
        Assert.That(subjects.Calls, Is.Zero);
    }

    [Test]
    public async Task UsesTheServerProviderAndCorrelation_NotClaimsHeadersOrQueryValues()
    {
        var trusted = new SubjectRef(Account.ToString("D"), AccountState.Active);
        var http = new DefaultHttpContext();
        http.Request.Headers["X-Stub-User"] = "attacker";
        http.Request.Headers["X-Correlation-Id"] = "client-correlation";
        http.Request.QueryString = new QueryString("?actorId=attacker&correlationId=client-filter");
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "attacker")], "test"));
        var subjects = new SubjectProvider { Subject = trusted };
        var correlation = new Correlation { CorrelationId = "server-correlation" };
        var adapter = new HttpCourseAuditViewContextProvider(new HttpContextAccessor { HttpContext = http }, subjects, correlation);
        using var cancellation = new CancellationTokenSource();

        var result = await adapter.GetCurrentAsync(cancellation.Token);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result!.Subject, Is.SameAs(trusted));
            Assert.That(result.CorrelationId, Is.EqualTo("server-correlation"));
            Assert.That(result.SourceFailed, Is.False);
            Assert.That(subjects.LastContext, Is.SameAs(http));
            Assert.That(subjects.LastToken, Is.EqualTo(cancellation.Token));
        }
    }

    [Test]
    public async Task AnonymousServerResult_StaysAnonymous()
    {
        var subjects = new SubjectProvider();
        var adapter = new HttpCourseAuditViewContextProvider(
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, subjects, new Correlation());

        var result = await adapter.GetCurrentAsync();

        Assert.That(result!.Subject, Is.Null);
        Assert.That(result.SourceFailed, Is.False);
    }

    [Test]
    public async Task TypedProviderFailure_IsNotTreatedAsAValidSubject()
    {
        var subjects = new SubjectProvider { Failure = true };
        var adapter = new HttpCourseAuditViewContextProvider(
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, subjects, new Correlation());

        var result = await adapter.GetCurrentAsync();

        Assert.That(result!.Subject, Is.Null);
        Assert.That(result.SourceFailed, Is.True);
    }

    [Test]
    public async Task ReadsTheCurrentHttpContextAndSubjectAgain_OnTheNextCall()
    {
        var first = new DefaultHttpContext();
        var second = new DefaultHttpContext();
        var accessor = new HttpContextAccessor { HttpContext = first };
        var subjects = new SubjectProvider { Subject = new SubjectRef(Account.ToString("D"), AccountState.Active) };
        var adapter = new HttpCourseAuditViewContextProvider(accessor, subjects, new Correlation());

        var allowedViewer = await adapter.GetCurrentAsync();
        accessor.HttpContext = second;
        subjects.Subject = null;
        var anonymousViewer = await adapter.GetCurrentAsync();

        Assert.That(allowedViewer!.Subject, Is.Not.Null);
        Assert.That(anonymousViewer!.Subject, Is.Null);
        Assert.That(subjects.Calls, Is.EqualTo(2));
        Assert.That(subjects.LastContext, Is.SameAs(second));
    }

    private sealed class Correlation : ICorrelationContext
    {
        public string? CorrelationId { get; set; } = "server-test";
    }

    private sealed class SubjectProvider : IAccessSubjectProvider
    {
        public SubjectRef? Subject { get; set; }
        public bool Failure { get; init; }
        public int Calls { get; private set; }
        public HttpContext? LastContext { get; private set; }
        public CancellationToken LastToken { get; private set; }

        public ValueTask<SubjectRef?> GetSubjectAsync(HttpContext httpContext, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Subject);

        public ValueTask<AccessResult<SubjectRef>> GetSubjectResultAsync(
            HttpContext httpContext, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastContext = httpContext;
            LastToken = cancellationToken;
            return ValueTask.FromResult(Failure
                ? AccessResult<SubjectRef>.Failure(new AccessError(AccessErrorCode.DuplicatePolicy, "synthetic-source-error"))
                : AccessResult<SubjectRef>.Success(Subject));
        }
    }
}
