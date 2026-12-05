using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Application;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Contracts;

namespace Platform.Audit.Tests.CourseViewQueries;

// These fakes replace infrastructure only. The protected service always runs the real S-07
// query service and normalizer, including validation, UTC conversion and look-ahead trimming.
internal sealed class S15UnitQueryScenario
{
    internal static readonly Guid CourseId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    internal static readonly Guid ViewerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static readonly Guid FilterActorId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    internal static readonly Guid RecordedEventId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    internal static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    internal const string TrustedCorrelation = "s15-server-correlation";
    internal const string Secret = "synthetic-password-do-not-expose";

    internal List<string> Order { get; } = [];
    internal S15UnitContextProvider Contexts { get; }
    internal S15UnitAccessDecision Access { get; }
    internal S15UnitReader Reader { get; }
    internal S15UnitWriter Writer { get; }

    internal S15UnitQueryScenario()
    {
        Contexts = new(Order);
        Access = new(Order);
        Reader = new(Order);
        Writer = new(Order);
    }

    internal CourseAuditViewQueryService CreateService(ILogger<CourseAuditViewQueryService>? logger = null) =>
        new(Contexts, Access,
            new CourseAuditQueryService(new CourseAuditQueryNormalizer(new S15UnitClock()), Reader),
            Writer, logger ?? NullLogger<CourseAuditViewQueryService>.Instance);

    internal static CourseAuditQuery Query() => new(CourseId);

    internal static CourseAuditViewContext Context(Guid? actorId = null, string? correlation = TrustedCorrelation) =>
        new(new SubjectRef((actorId ?? ViewerId).ToString("D"), AccountState.Active), correlation);

    private sealed class S15UnitClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

internal sealed class S15UnitContextProvider(List<string> order) : ICourseAuditViewContextProvider
{
    internal List<CancellationToken> Calls { get; } = [];
    internal Func<CancellationToken, ValueTask<CourseAuditViewContext?>> Handler { get; set; } =
        _ => ValueTask.FromResult<CourseAuditViewContext?>(S15UnitQueryScenario.Context());

    public ValueTask<CourseAuditViewContext?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        order.Add("context");
        Calls.Add(cancellationToken);
        return Handler(cancellationToken);
    }
}

internal sealed class S15UnitAccessDecision(List<string> order) : IAccessDecision
{
    internal List<(AccessRequest Request, CancellationToken Token)> Calls { get; } = [];
    internal Func<AccessRequest, CancellationToken, ValueTask<AccessDecision>> Handler { get; set; } =
        (request, _) => ValueTask.FromResult(AccessDecision.Allow("s08-delegation-policy", request.CorrelationId));

    public ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default)
    {
        order.Add("access");
        Calls.Add((request, cancellationToken));
        return Handler(request, cancellationToken);
    }
}

internal sealed class S15UnitReader(List<string> order) : ICourseAuditEventReader
{
    internal List<(NormalizedCourseAuditQuery Query, CancellationToken Token)> Calls { get; } = [];
    internal int RowCount { get; set; }
    internal Func<NormalizedCourseAuditQuery, CancellationToken, Task<IReadOnlyList<CourseAuditEventDto>>>?
        Handler { get; set; }

    public Task<IReadOnlyList<CourseAuditEventDto>> ReadPageAsync(
        NormalizedCourseAuditQuery query, CancellationToken cancellationToken = default)
    {
        order.Add("read");
        Calls.Add((query, cancellationToken));
        return Handler is not null ? Handler(query, cancellationToken) : Task.FromResult(Rows(query, RowCount));
    }

    internal static IReadOnlyList<CourseAuditEventDto> Rows(NormalizedCourseAuditQuery query, int count) =>
        Enumerable.Range(0, count)
            .Select(index => new CourseAuditEventDto(
                Guid.Parse($"aaaaaaaa-aaaa-aaaa-aaaa-{index + 1:000000000000}"),
                query.To.AddSeconds(-index - 1), AuditEventTypes.CourseMemberRoleChanged,
                AuditOutcome.Success, AuditActorKind.User, S15UnitQueryScenario.FilterActorId,
                AuditResourceTypes.Account, "filtered-account", "stored-event-correlation"))
            .ToArray();
}

internal sealed class S15UnitWriter(List<string> order) : ITrustedAuditWriter
{
    internal List<(AuditEventDraft Draft, AuditContext Context, CancellationToken Token)> Calls { get; } = [];
    internal Func<AuditEventDraft, AuditContext, CancellationToken, ValueTask<AuditWriteResult>> Handler { get; set; } =
        (_, _, _) => ValueTask.FromResult(AuditWriteResult.Recorded(S15UnitQueryScenario.RecordedEventId));

    public ValueTask<AuditWriteResult> WriteAsync(
        AuditEventDraft draft, AuditContext context, CancellationToken cancellationToken = default)
    {
        order.Add("write");
        Calls.Add((draft, context, cancellationToken));
        return Handler(draft, context, cancellationToken);
    }
}

internal sealed class S15UnitLogSink : ILogger<CourseAuditViewQueryService>
{
    internal List<(string Message, Exception? Exception)> Entries { get; } = [];
    internal bool ThrowOnLog { get; set; }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (ThrowOnLog)
            throw new InvalidOperationException(S15UnitQueryScenario.Secret);
        Entries.Add((formatter(state, exception), exception));
    }
}
