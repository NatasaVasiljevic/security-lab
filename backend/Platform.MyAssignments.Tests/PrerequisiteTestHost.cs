using System.Net.Http.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.AssignmentOverview.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.MyAssignments.Tests;

// ASN-07: zajednički host za HTTP testove preduslova. Zamenjeni su samo sesija (kolačić = ID korisnika),
// status naloga i CSRF (header X-CSRF-TOKEN); Access, endpointi, katalog i skladište su pravi.
internal sealed class PrerequisiteTestHost(
    string environment,
    bool teacherOfEveryCourse = false,
    Action<IServiceCollection>? configure = null) : WebApplicationFactory<Program>
{
    public const string Teacher = DevelopmentAssignmentData.TeacherId;
    public const string Student = DevelopmentAssignmentData.StudentId;
    public const string CsrfValue = "test-csrf-token";

    private static readonly HashSet<string> KnownUsers = [Teacher, Student];

    public static string PrerequisitesPath(string courseId) => $"/api/courses/{courseId}/assignment-prerequisites";

    public static HttpRequestMessage Request(HttpMethod method, string? user, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (user is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");
        }

        request.Headers.Add("X-CSRF-TOKEN", CsrfValue);
        return request;
    }

    public static HttpRequestMessage AddPrerequisite(
        string? user,
        string courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["assignmentId"] = assignmentId,
            ["requiredAssignmentId"] = requiredAssignmentId
        };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        var request = Request(HttpMethod.Post, user, PrerequisitesPath(courseId));
        request.Content = JsonContent.Create(body);
        return request;
    }

    public static HttpRequestMessage RemovePrerequisite(
        string? user,
        string courseId,
        Guid assignmentId,
        Guid requiredAssignmentId) =>
        Request(HttpMethod.Delete, user, $"{PrerequisitesPath(courseId)}/{assignmentId:D}/{requiredAssignmentId:D}");

    public static HttpRequestMessage StartAttempt(string? user, Guid assignmentId)
    {
        var request = Request(HttpMethod.Post, user, $"/api/assignments/{assignmentId:D}/attempts");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        return request;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISessionManager>();
            services.AddSingleton<ISessionManager, TestSessionManager>();

            services.RemoveAll<IAccountStatusReader>();
            services.AddSingleton<IAccountStatusReader, TestAccounts>();

            services.RemoveAll<IAntiforgery>();
            services.AddSingleton<IAntiforgery, HeaderAntiforgery>();

            if (teacherOfEveryCourse)
            {
                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<IMembershipReader, TeacherEverywhere>();
            }

            configure?.Invoke(services);
        });
    }

    private sealed class TestSessionManager : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
            Task.FromResult(KnownUsers.Contains(token)
                ? new ValidateSession(Guid.NewGuid(), Guid.Parse(token), AuthLevel.Active)
                : null);

        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }

    private sealed class TestAccounts : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AccountSnapshot?>(KnownUsers.Contains(accountId.ToString("D"))
                ? new AccountSnapshot(accountId, AccountStatus.Active)
                : null);
    }

    private sealed class TeacherEverywhere : IMembershipReader
    {
        public ValueTask<CourseMembership?> GetAsync(Guid accountId, Guid courseId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<CourseMembership?>(new CourseMembership(
                accountId, courseId, CourseRole.Teacher, MembershipStatus.Active, new HashSet<string>()));
    }

    private sealed class HeaderAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => GetTokens(httpContext);

        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) =>
            new(CsrfValue, "cookie-token", "RequestVerificationToken", "X-CSRF-TOKEN");

        public Task<bool> IsRequestValidAsync(HttpContext httpContext) =>
            Task.FromResult(httpContext.Request.Headers["X-CSRF-TOKEN"] == CsrfValue);

        public void SetCookieTokenAndHeader(HttpContext httpContext)
        {
        }

        public Task ValidateRequestAsync(HttpContext httpContext) =>
            httpContext.Request.Headers["X-CSRF-TOKEN"] == CsrfValue
                ? Task.CompletedTask
                : Task.FromException(new AntiforgeryValidationException("CSRF token missing."));
    }
}
