using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Platform.Access.Contracts;
using Platform.Access.Middleware;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Identity.Interfaces.Access;
using Platform.Api.Middleware;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Models;
using Platform.Identity.Services.Sessions;

namespace Platform.Tests.RevisionAuthorization;

public sealed class RevisionRequestIdentityTests
{
    private static readonly Guid User = Guid.NewGuid();

    [Test]
    public async Task RevisionIdentity_UsesValidatedCookie_AndSameSessionInUseCase()
    {
        var http = Request("/api/revisions/mine", "valid");
        http.Request.Headers["X-Actor-ID"] = Guid.NewGuid().ToString();
        var source = new Fallback();
        var provider = new RevisionSessionSubjectProvider(source, Sessions(), new Accounts());
        Assert.That(await provider.GetSubjectAsync(http), Is.EqualTo(new SubjectRef(User.ToString(), AccountState.Active)));
        Assert.That(source.Calls, Is.Zero);

        // The existing Identity middleware revalidates and stores its own session.
        http.Items[SessionCheckMiddleware.SessionItemKey] = http.Items[RevisionRequestIdentity.SessionItemKey];
        Assert.That(new RevisionSubjectResolver(source).Resolve(http)?.Id, Is.EqualTo(User.ToString()));
    }

    [TestCase(null)]
    [TestCase("revoked")]
    [TestCase("pending")]
    public async Task MissingRevokedOrMfaPendingCookie_CannotFallBackToDevelopmentIdentity(string? token)
    {
        var http = Request("/api/revisions/mine", token);
        var source = new Fallback();
        var provider = new RevisionSessionSubjectProvider(source, Sessions(), new Accounts());
        Assert.That(await provider.GetSubjectAsync(http), Is.Null);
        Assert.That(new RevisionSubjectResolver(source).Resolve(http), Is.Null);
        Assert.That(source.Calls, Is.Zero);
    }

    [Test]
    public async Task OtherRoutes_KeepOriginalIdentityProvider()
    {
        var http = Request("/api/other", null);
        var source = new Fallback();
        var provider = new RevisionSessionSubjectProvider(source, Sessions(), new Accounts());
        Assert.That((await provider.GetSubjectAsync(http))?.Id, Is.EqualTo("existing-provider"));
        Assert.That(new RevisionSubjectResolver(source).Resolve(http)?.Id, Is.EqualTo("existing-provider"));
        Assert.That(source.Calls, Is.EqualTo(2));
    }

    private static DefaultHttpContext Request(string path, string? token)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        if (token is not null) http.Request.Headers.Cookie = $"{SessionCookie.Name}={token}";
        return http;
    }

    private sealed class Fallback : IAccessSubjectProvider, IRequestSubjectResolver
    {
        public int Calls { get; private set; }
        public SubjectRef? Resolve(HttpContext context)
        {
            Calls++;
            return new SubjectRef("existing-provider", AccountState.Active);
        }
        public ValueTask<SubjectRef?> GetSubjectAsync(HttpContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Resolve(context));
    }

    private static ISessionManager Sessions()
    {
        var sessions = new Mock<ISessionManager>(MockBehavior.Strict);
        sessions.Setup(x => x.ValidateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string token, CancellationToken _) => token switch
            {
                "valid" => new ValidateSession(Guid.NewGuid(), User, AuthLevel.Active),
                "pending" => new ValidateSession(Guid.NewGuid(), User, AuthLevel.MfaPending),
                _ => null
            });
        return sessions.Object;
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void Registration_MissingPrerequisite_ReturnsFailureWithoutPartialDecoration(bool subject, bool resolver)
    {
        // Arrange
        var services = new ServiceCollection();
        if (subject) services.AddSingleton(Mock.Of<IAccessSubjectProvider>());
        if (resolver) services.AddSingleton(Mock.Of<IRequestSubjectResolver>());
        var before = services.ToArray();

        // Act
        var result = services.AddRevisionRequestIdentity();

        // Assert
        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(services, Is.EqualTo(before));
    }

    [Test]
    public void Registration_ValidPrerequisites_ReturnsSuccessAndIsIdempotent()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IAccessSubjectProvider>());
        services.AddScoped(_ => Mock.Of<IRequestSubjectResolver>());

        // Act
        var first = services.AddRevisionRequestIdentity();
        var count = services.Count;
        var second = services.AddRevisionRequestIdentity();

        // Assert
        Assert.That(first.Error, Is.Null);
        Assert.That(second.Error, Is.Null);
        Assert.That(services.Count, Is.EqualTo(count));
    }

    private sealed class Accounts : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<AccountSnapshot?>(new AccountSnapshot(id, AccountStatus.Active));
    }
}
