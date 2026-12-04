using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.Audit.Application;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.Persistence;
using Platform.Audit.Tests.Authorization;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Audit.Tests.CourseView;

/// <summary>
/// AUD-06 (S-14): the real Platform.Api host (Program.cs composition, Testing environment) around the
/// route on main, <c>MapCourseAuditEvents()</c> over S-15. Real: routing, correlation, Access middleware
/// and S-08 policy, session check, S-15, S-07 normalizer and page core, SEC-04 limiter. Replaced, test only:
/// <list type="bullet">
/// <item>session: the synthetic Testing session from the S-10 correlation tests,</item>
/// <item>subject: <see cref="HeaderTestSubjectProvider"/> (the real session subject is covered by
/// <see cref="CourseAuditSessionReuseTests"/>),</item>
/// <item>memberships: <see cref="StubCourseAuditMemberships"/> instead of ACC-02/ACC-03/ACC-07,</item>
/// <item>optionally the S-07 page reader and the trusted writer, to force a result.</item>
/// </list>
/// Without a reader the audit store is unreachable, so storage errors end in 503.
/// </summary>
internal sealed class CourseAuditRouteHostFactory : WebApplicationFactory<Program>
{
    /// <summary>A closed local port without a password: every database call fails fast.</summary>
    internal const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=audit_unreachable;Username=audit_unreachable;Timeout=1;Pooling=false";

    public StubCourseAuditMemberships Memberships { get; } = new();
    public CourseViewCapturingLoggerProvider Logs { get; } = new();
    public string ConnectionString { get; init; } = UnreachableDatabase;
    public ScriptedCourseAuditEventReader? Reader { get; init; }
    public ValidatingTrustedAuditWriter? Writer { get; init; }

    /// <summary>SEC-04 limit per account for this host; the production default when null.</summary>
    public int? RateLimitPermits { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddProvider(Logs);
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AuditDbContext>>();
            services.AddDbContext<AuditDbContext>(options => options.UseNpgsql(ConnectionString));

            services.RemoveAll<ISessionManager>();
            services.AddSingleton<ISessionManager, CorrelationTestSessionManager>();
            services.RemoveAll<IAccessSubjectProvider>();
            services.AddScoped<IAccessSubjectProvider, HeaderTestSubjectProvider>();
            services.RemoveAll<IMembershipReader>();
            services.AddSingleton<IMembershipReader>(Memberships);

            if (Reader is not null)
            {
                services.RemoveAll<ICourseAuditEventReader>();
                services.AddSingleton<ICourseAuditEventReader>(Reader);
            }

            if (Writer is not null)
            {
                services.RemoveAll<ITrustedAuditWriter>();
                services.AddSingleton<ITrustedAuditWriter>(Writer);
            }

            if (RateLimitPermits is { } permits)
            {
                // A long window, so no permit comes back while the test runs.
                services.Configure<CourseAuditRateLimitOptions>(options =>
                {
                    options.PermitLimit = permits;
                    options.WindowSeconds = CourseAuditRateLimitOptions.MaxWindowSeconds;
                });
            }
        });
    }

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={CorrelationTestSessionManager.Token}");
    }
}

/// <summary>S-07 page reader with a scripted answer; records each normalized query it receives.</summary>
internal sealed class ScriptedCourseAuditEventReader : ICourseAuditEventReader
{
    public static readonly Guid EventId = Guid.Parse("e0e0e0e0-0000-4000-8000-000000000001");

    private readonly ConcurrentQueue<NormalizedCourseAuditQuery> queries = new();
    public IReadOnlyList<NormalizedCourseAuditQuery> Queries => queries.ToArray();

    public Func<NormalizedCourseAuditQuery, IReadOnlyList<CourseAuditEventDto>> Handler { get; set; } = query =>
    [
        new CourseAuditEventDto(EventId, query.To.AddMinutes(-1), AuditEventTypes.AccessDenied, AuditOutcome.Denied,
            AuditActorKind.Anonymous, null, AuditResourceTypes.Course, query.CourseId.ToString("D"), "corr-seed-0001")
    ];

    public Task<IReadOnlyList<CourseAuditEventDto>> ReadPageAsync(
        NormalizedCourseAuditQuery query, CancellationToken cancellationToken = default)
    {
        queries.Enqueue(query);
        return Task.FromResult(Handler(query));
    }
}

/// <summary>
/// Trusted writer that runs the real <see cref="AuditDraftValidator"/>, then answers as scripted.
/// A draft the real writer would reject is answered as Rejected, as in production.
/// </summary>
internal sealed class ValidatingTrustedAuditWriter : ITrustedAuditWriter
{
    private readonly AuditDraftValidator validator = new();
    private readonly ConcurrentQueue<(AuditEventDraft Draft, AuditContext Context)> written = new();
    public IReadOnlyList<(AuditEventDraft Draft, AuditContext Context)> Written => written.ToArray();

    public Func<AuditEventDraft, AuditContext, CancellationToken, ValueTask<AuditWriteResult>>? Handler { get; set; }

    public IReadOnlyList<AuditEventDraft> Views => Written
        .Where(entry => entry.Draft.EventType == AuditEventTypes.AuditEventsViewed)
        .Select(entry => entry.Draft)
        .ToArray();

    public ValueTask<AuditWriteResult> WriteAsync(
        AuditEventDraft draft, AuditContext context, CancellationToken cancellationToken = default)
    {
        var rejection = validator.Validate(draft, context);
        if (rejection != AuditRejectionCode.None)
            return ValueTask.FromResult(AuditWriteResult.Rejected(rejection));

        if (Handler is not null)
            return Handler(draft, context, cancellationToken);

        written.Enqueue((draft, context));
        return ValueTask.FromResult(AuditWriteResult.Recorded(Guid.NewGuid()));
    }
}

/// <summary>
/// Test-only subject source: <c>X-Test-Subject: {guid}</c> is an active account,
/// <c>blocked:{guid}</c> a blocked one. No header is anonymous.
/// </summary>
internal sealed class HeaderTestSubjectProvider : IAccessSubjectProvider
{
    public const string HeaderName = "X-Test-Subject";

    public ValueTask<SubjectRef?> GetSubjectAsync(HttpContext httpContext, CancellationToken cancellationToken = default)
    {
        string? value = httpContext.Request.Headers[HeaderName];
        if (string.IsNullOrEmpty(value))
            return ValueTask.FromResult<SubjectRef?>(null);

        return ValueTask.FromResult<SubjectRef?>(value.StartsWith("blocked:", StringComparison.Ordinal)
            ? new SubjectRef(value["blocked:".Length..], AccountState.Blocked)
            : new SubjectRef(value, AccountState.Active));
    }
}

/// <summary>No ambient context: seeding writes pass their context explicitly.</summary>
internal sealed class NoAmbientAuditContext : IAuditContextProvider
{
    public AuditContext GetCurrentContext() => new(AuditActor.Anonymous, "no-ambient-context");
}

internal sealed class CourseViewCapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<(string Category, EventId EventId, string Text)> entries = new();
    public IReadOnlyList<(string Category, EventId EventId, string Text)> Entries => entries.ToArray();
    public string AllText => string.Join("\n", entries.Select(entry => entry.Text));

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, entries);
    public void Dispose() { }

    private sealed class Logger(string category, ConcurrentQueue<(string, EventId, string)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            entries.Enqueue((category, eventId, formatter(state, exception) + (exception is null ? "" : " " + exception)));
    }
}
