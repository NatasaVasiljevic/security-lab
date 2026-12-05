using NUnit.Framework;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Contracts;
using static Platform.Audit.Tests.CourseViewQueries.S15UnitQueryScenario;

namespace Platform.Audit.Tests.CourseViewQueries;

[TestFixture]
public sealed class CourseAuditViewQueryServiceTests
{
    [Test]
    public async Task Query_WithoutServerSubject_IsUnauthenticatedBeforeAccessOrValidation()
    {
        foreach (var context in new CourseAuditViewContext?[] { null, new(null, TrustedCorrelation) })
        {
            var scenario = new S15UnitQueryScenario();
            scenario.Contexts.Handler = _ => ValueTask.FromResult(context);

            var result = await scenario.CreateService().QueryAsync(Query() with { PageSize = "invalid" });

            AssertClosed(result, CourseAuditViewQueryStatus.Unauthenticated);
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
        }
    }

    [Test]
    public async Task Query_WithBlockedServerSubject_IsForbiddenBeforeAccessOrStorage()
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Contexts.Handler = _ => ValueTask.FromResult<CourseAuditViewContext?>(
            new(new SubjectRef(ViewerId.ToString("D"), AccountState.Blocked), TrustedCorrelation));

        var result = await scenario.CreateService().QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Forbidden);
        Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
    }

    [Test]
    public async Task Query_WithMalformedOrEmptyServerActor_IsForbiddenBeforeAccess()
    {
        foreach (var actor in new[] { "not-a-guid", Guid.Empty.ToString("D") })
        {
            var scenario = new S15UnitQueryScenario();
            scenario.Contexts.Handler = _ => ValueTask.FromResult<CourseAuditViewContext?>(
                new(new SubjectRef(actor, AccountState.Active), TrustedCorrelation));

            var result = await scenario.CreateService().QueryAsync(Query());

            AssertClosed(result, CourseAuditViewQueryStatus.Forbidden);
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
        }
    }

    [Test]
    public async Task Query_WhenTrustedContextSourceFailed_DoesNotTreatItsSubjectAsPermission()
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Contexts.Handler = _ => ValueTask.FromResult<CourseAuditViewContext?>(
            Context() with { SourceFailed = true });

        var result = await scenario.CreateService().QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Forbidden);
        Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
    }

    [Test]
    public async Task Query_WhenTrustedContextThrows_WithholdsDetailsAndDoesNotAuthorize()
    {
        var scenario = new S15UnitQueryScenario();
        var logs = new S15UnitLogSink();
        scenario.Contexts.Handler = _ => throw new InvalidOperationException("identity-store " + Secret);

        var result = await scenario.CreateService(logs).QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Forbidden);
        Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
        AssertNoSecret(result, logs);
    }

    [Test]
    public async Task Query_WithoutCourseQueryOrCourseId_IsForbiddenBeforeAccess()
    {
        foreach (var query in new CourseAuditQuery?[] { null, new(Guid.Empty) })
        {
            var scenario = new S15UnitQueryScenario();

            var result = await scenario.CreateService().QueryAsync(query!);

            AssertClosed(result, CourseAuditViewQueryStatus.Forbidden);
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
        }
    }

    [Test]
    public async Task Query_WithoutValidTrustedCorrelation_CannotReleasePage()
    {
        foreach (var correlation in new string?[] { null, "server-correlation\r\nforged-log-line" })
        {
            var scenario = new S15UnitQueryScenario();
            scenario.Contexts.Handler = _ => ValueTask.FromResult<CourseAuditViewContext?>(
                Context(correlation: correlation));

            var result = await scenario.CreateService().QueryAsync(Query());

            AssertClosed(result, CourseAuditViewQueryStatus.Unavailable);
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
        }
    }

    [Test]
    public async Task Query_WhenAccessDenies_DoesNotValidateFiltersReadOrWriteView()
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Access.Handler = (request, _) => ValueTask.FromResult(
            AccessDecision.Deny(AccessDenialReason.PolicyDenied, request.CorrelationId));

        var result = await scenario.CreateService().QueryAsync(
            Query() with { Type = Secret, ActorId = "invalid", PageSize = "0" });

        AssertClosed(result, CourseAuditViewQueryStatus.Forbidden);
        Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access" }));
        Assert.That(scenario.Access.Calls, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Query_WhenAccessReportsUnauthenticated_ReturnsUnauthenticatedWithoutRead()
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Access.Handler = (request, _) => ValueTask.FromResult(
            AccessDecision.Deny(AccessDenialReason.Unauthenticated, request.CorrelationId));

        var result = await scenario.CreateService().QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Unauthenticated);
        Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access" }));
    }

    [Test]
    public async Task Query_WhenAccessThrowsOrReturnsNull_FailsClosedWithoutRead()
    {
        foreach (var throws in new[] { false, true })
        {
            var scenario = new S15UnitQueryScenario();
            var logs = new S15UnitLogSink();
            scenario.Access.Handler = (_, _) => throws
                ? throw new InvalidOperationException("access-store " + Secret)
                : ValueTask.FromResult<AccessDecision>(null!);

            var result = await scenario.CreateService(logs).QueryAsync(Query());

            AssertClosed(result, CourseAuditViewQueryStatus.Forbidden);
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access" }));
            AssertNoSecret(result, logs);
        }
    }

    [Test]
    public async Task Query_WhenAccessAllowsDelegatedReader_UsesItsDecisionAndTheExactCourseAction()
    {
        var scenario = new S15UnitQueryScenario();
        using var cancellation = new CancellationTokenSource();

        var result = await scenario.CreateService().QueryAsync(
            Query() with { Outcome = "denied", Page = "2", PageSize = "10" }, cancellation.Token);

        var request = scenario.Access.Calls.Single().Request;
        var normalized = scenario.Reader.Calls.Single().Query;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(request.Subject, Is.EqualTo(Context().Subject));
            Assert.That(request.Action, Is.EqualTo(AccessActions.AuditEventsRead.Id));
            Assert.That(request.Resource, Is.EqualTo(new ResourceRef("course", CourseId.ToString("D"))));
            Assert.That(request.CorrelationId, Is.EqualTo(TrustedCorrelation));
            Assert.That(normalized.CourseId, Is.EqualTo(CourseId));
            Assert.That(normalized.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(normalized.Offset, Is.EqualTo(10));
            Assert.That(normalized.PageSize, Is.EqualTo(10));
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access", "read", "write" }));
            Assert.That(scenario.Contexts.Calls.Single(), Is.EqualTo(cancellation.Token));
            Assert.That(scenario.Access.Calls.Single().Token, Is.EqualTo(cancellation.Token));
            Assert.That(scenario.Reader.Calls.Single().Token, Is.EqualTo(cancellation.Token));
            Assert.That(scenario.Writer.Calls.Single().Token, Is.EqualTo(cancellation.Token));
        }
    }

    [Test]
    public async Task Query_WithLookAheadRow_RecordsOnlyTheCountActuallyReturned()
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Reader.RowCount = 3;

        var result = await scenario.CreateService().QueryAsync(Query() with { PageSize = "2" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(result.Page!.Items, Has.Count.EqualTo(2));
            Assert.That(result.Page.HasNextPage, Is.True);
            Assert.That(result.Page.Items.Select(item => item.Id), Is.EqualTo(
                S15UnitReader.Rows(scenario.Reader.Calls.Single().Query, 3).Take(2).Select(item => item.Id)));
            Assert.That(scenario.Writer.Calls.Single().Draft.Details!["resultCount"], Is.EqualTo("2"));
        }
    }

    [Test]
    public async Task Query_WithActorAndCorrelationFilters_KeepsTheAuthorizedViewerAndServerCorrelation()
    {
        var scenario = new S15UnitQueryScenario();
        const string filteredCorrelation = "record-filter-correlation";

        var result = await scenario.CreateService().QueryAsync(Query() with
        {
            ActorId = FilterActorId.ToString("D"), CorrelationId = filteredCorrelation
        });

        var normalized = scenario.Reader.Calls.Single().Query;
        var access = scenario.Access.Calls.Single().Request;
        var write = scenario.Writer.Calls.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(normalized.ActorId, Is.EqualTo(FilterActorId));
            Assert.That(normalized.CorrelationId, Is.EqualTo(filteredCorrelation));
            Assert.That(access.Subject!.Id, Is.EqualTo(ViewerId.ToString("D")));
            Assert.That(access.CorrelationId, Is.EqualTo(TrustedCorrelation));
            Assert.That(write.Context.Actor, Is.EqualTo(AuditActor.ForUser(ViewerId)));
            Assert.That(write.Context.CorrelationId, Is.EqualTo(TrustedCorrelation));
            Assert.That(write.Draft.Details!.Keys, Is.EquivalentTo(new[] { "filterFrom", "filterTo", "resultCount" }));
            Assert.That(write.Draft.Details.Values, Does.Not.Contain(FilterActorId.ToString("D")));
            Assert.That(write.Draft.Details.Values, Does.Not.Contain(filteredCorrelation));
        }
    }

    [Test]
    public async Task Query_WithValidFilters_RecordsExactlyTheSafeNormalizedUtcViewDetails()
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Reader.RowCount = 1;

        var result = await scenario.CreateService().QueryAsync(Query() with
        {
            Type = AuditEventTypes.CourseMemberRoleChanged,
            Outcome = "failure",
            From = "2026-11-01T01:00:00+01:00",
            To = "2026-11-02T00:00:00.5-02:00",
            ActorId = FilterActorId.ToString("D"),
            CorrelationId = "raw-filter-correlation",
            Page = "2", PageSize = "10"
        });

        var draft = scenario.Writer.Calls.Single().Draft;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(result.Page!.From.Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(result.Page.To.Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AuditEventsViewed));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Course, CourseId.ToString("D"))));
            Assert.That(draft.EventId, Is.Null);
            Assert.That(draft.Details, Is.EquivalentTo(new Dictionary<string, string>
            {
                ["filterFrom"] = "2026-11-01T00:00:00.0000000Z",
                ["filterTo"] = "2026-11-02T02:00:00.5000000Z",
                ["filterType"] = AuditEventTypes.CourseMemberRoleChanged,
                ["filterOutcome"] = "failure",
                ["resultCount"] = "1"
            }));
        }
    }

    [Test]
    public async Task Query_WithoutOptionalFilters_UsesRealSevenDayDefaultsAndRecordsView()
    {
        var scenario = new S15UnitQueryScenario();

        var result = await scenario.CreateService().QueryAsync(Query());

        var normalized = scenario.Reader.Calls.Single().Query;
        var details = scenario.Writer.Calls.Single().Draft.Details!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(normalized.From, Is.EqualTo(Now.AddDays(-7)));
            Assert.That(normalized.To, Is.EqualTo(Now));
            Assert.That(normalized.Page, Is.EqualTo(CourseAuditQueryLimits.DefaultPage));
            Assert.That(normalized.PageSize, Is.EqualTo(CourseAuditQueryLimits.DefaultPageSize));
            Assert.That(details["filterFrom"], Is.EqualTo("2026-11-26T12:00:00.0000000Z"));
            Assert.That(details["filterTo"], Is.EqualTo("2026-12-03T12:00:00.0000000Z"));
            Assert.That(details.Keys, Is.EquivalentTo(new[] { "filterFrom", "filterTo", "resultCount" }));
        }
    }

    [Test]
    public async Task Query_WhenNoEventsMatch_StillRequiresAndRecordsAViewWithZeroResults()
    {
        var scenario = new S15UnitQueryScenario();

        var result = await scenario.CreateService().QueryAsync(Query() with { Type = AuditEventTypes.AuditEventsViewed });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(result.Page!.Items, Is.Empty);
            Assert.That(result.Page.HasNextPage, Is.False);
            Assert.That(scenario.Writer.Calls, Has.Count.EqualTo(1));
            Assert.That(scenario.Writer.Calls.Single().Draft.Details!["resultCount"], Is.EqualTo("0"));
        }
    }

    [Test]
    public async Task Query_AfterAllowWithInvalidFilters_ReturnsOnlyValidationCodesWithoutStorageOrView()
    {
        var scenario = new S15UnitQueryScenario();
        var logs = new S15UnitLogSink();

        var result = await scenario.CreateService(logs).QueryAsync(Query() with
        {
            Type = Secret, ActorId = Secret, CorrelationId = Secret + "\nforged", PageSize = "0"
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Invalid));
            Assert.That(result.Page, Is.Null);
            Assert.That(result.Errors, Is.EquivalentTo(new[]
            {
                new CourseAuditQueryError(CourseAuditQueryField.Type, CourseAuditQueryErrorCode.UnknownValue),
                new CourseAuditQueryError(CourseAuditQueryField.ActorId, CourseAuditQueryErrorCode.InvalidFormat),
                new CourseAuditQueryError(CourseAuditQueryField.CorrelationId, CourseAuditQueryErrorCode.InvalidFormat),
                new CourseAuditQueryError(CourseAuditQueryField.PageSize, CourseAuditQueryErrorCode.OutOfRange)
            }));
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access" }));
            Assert.That(scenario.Reader.Calls, Is.Empty);
            Assert.That(scenario.Writer.Calls, Is.Empty);
            Assert.That(logs.Entries, Is.Empty);
        }
        AssertNoSecret(result, logs);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Query_WhenReaderFailsOrReturnsNull_WithholdsPageAndTechnicalText(bool returnsNull)
    {
        var scenario = new S15UnitQueryScenario();
        var logs = new S15UnitLogSink();
        scenario.Reader.Handler = (_, _) => returnsNull
            ? Task.FromResult<IReadOnlyList<CourseAuditEventDto>>(null!)
            : throw new InvalidOperationException("SQL Host=private;Password=" + Secret);

        var result = await scenario.CreateService(logs).QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Unavailable);
        Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access", "read" }));
        Assert.That(scenario.Writer.Calls, Is.Empty);
        Assert.That(logs.Entries, Has.Count.EqualTo(1));
        AssertNoSecret(result, logs);
    }

    [Test]
    public async Task Query_WhenViewWriterThrows_WithholdsAlreadyReadPageAndTechnicalText()
    {
        var scenario = new S15UnitQueryScenario();
        var logs = new S15UnitLogSink();
        scenario.Reader.RowCount = 1;
        scenario.Writer.Handler = (_, _, _) => throw new InvalidOperationException("writer Password=" + Secret);

        var result = await scenario.CreateService(logs).QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Unavailable);
        Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access", "read", "write" }));
        Assert.That(logs.Entries, Has.Count.EqualTo(1));
        AssertNoSecret(result, logs);
    }

    [TestCaseSource(nameof(UnconfirmedWrites))]
    public async Task Query_WithoutConfirmedRecordedEvent_WithholdsThePage(AuditWriteResult? writeResult)
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Reader.RowCount = 1;
        scenario.Writer.Handler = (_, _, _) => ValueTask.FromResult(writeResult!);

        var result = await scenario.CreateService().QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Unavailable);
        Assert.That(scenario.Reader.Calls, Has.Count.EqualTo(1));
        Assert.That(scenario.Writer.Calls, Has.Count.EqualTo(1));
    }

    [Test]
    public void Query_WhenCancelledAtEntry_DoesNotCallAnyDependency()
    {
        var scenario = new S15UnitQueryScenario();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await scenario.CreateService().QueryAsync(Query(), cancellation.Token));

        Assert.That(scenario.Order, Is.Empty);
    }

    [Test]
    public void Query_WhenContextReturnsNormallyAfterCancellation_DoesNotAuthorize()
    {
        var scenario = new S15UnitQueryScenario();
        using var cancellation = new CancellationTokenSource();
        scenario.Contexts.Handler = _ =>
        {
            cancellation.Cancel();
            return ValueTask.FromResult<CourseAuditViewContext?>(Context());
        };

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await scenario.CreateService().QueryAsync(Query(), cancellation.Token));

        Assert.That(scenario.Order, Is.EqualTo(new[] { "context" }));
    }

    [Test]
    public void Query_WhenAccessSwallowsCancellationIntoDeny_PropagatesCancellationBeforeValidation()
    {
        var scenario = new S15UnitQueryScenario();
        using var cancellation = new CancellationTokenSource();
        scenario.Access.Handler = (request, _) =>
        {
            cancellation.Cancel();
            return ValueTask.FromResult(AccessDecision.Deny(AccessDenialReason.PolicyError, request.CorrelationId));
        };

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await scenario.CreateService().QueryAsync(Query() with { PageSize = "invalid" }, cancellation.Token));

        Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access" }));
    }

    [Test]
    public void Query_WhenReaderReturnsRowsAfterCancellation_DoesNotWriteOrReleasePage()
    {
        var scenario = new S15UnitQueryScenario();
        using var cancellation = new CancellationTokenSource();
        scenario.Reader.Handler = (query, _) =>
        {
            cancellation.Cancel();
            return Task.FromResult(S15UnitReader.Rows(query, 1));
        };

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await scenario.CreateService().QueryAsync(Query(), cancellation.Token));

        Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access", "read" }));
        Assert.That(scenario.Writer.Calls, Is.Empty);
    }

    [Test]
    public void Query_WhenWriterReturnsRecordedAfterCancellation_DoesNotReleasePage()
    {
        var scenario = new S15UnitQueryScenario();
        using var cancellation = new CancellationTokenSource();
        scenario.Writer.Handler = (_, _, _) =>
        {
            cancellation.Cancel();
            return ValueTask.FromResult(AuditWriteResult.Recorded(RecordedEventId));
        };

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await scenario.CreateService().QueryAsync(Query(), cancellation.Token));

        Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access", "read", "write" }));
    }

    [Test]
    public async Task Query_WhileViewWriterIsPending_CannotCompleteWithTheReadPage()
    {
        var scenario = new S15UnitQueryScenario();
        scenario.Reader.RowCount = 1;
        var enteredWriter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWriter = new TaskCompletionSource<AuditWriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Writer.Handler = (_, _, _) =>
        {
            enteredWriter.TrySetResult(true);
            return new ValueTask<AuditWriteResult>(releaseWriter.Task);
        };

        var pending = scenario.CreateService().QueryAsync(Query());
        try
        {
            await enteredWriter.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(scenario.Reader.Calls, Has.Count.EqualTo(1));
            Assert.That(pending.IsCompleted, Is.False, "The page must wait for the durable view result.");
        }
        finally
        {
            releaseWriter.TrySetResult(AuditWriteResult.Recorded(RecordedEventId));
        }

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
        Assert.That(result.Page!.Items, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Query_OnSameServiceInstance_ResolvesFreshSubjectAndAccessForEveryCall()
    {
        var scenario = new S15UnitQueryScenario();
        var contextCalls = 0;
        scenario.Contexts.Handler = _ => ValueTask.FromResult<CourseAuditViewContext?>(
            ++contextCalls == 1 ? Context() : Context(FilterActorId, "second-server-correlation"));
        scenario.Access.Handler = (request, _) => ValueTask.FromResult(
            request.Subject!.Id == ViewerId.ToString("D")
                ? AccessDecision.Allow("first-call-policy", request.CorrelationId)
                : AccessDecision.Deny(AccessDenialReason.PolicyDenied, request.CorrelationId));
        var service = scenario.CreateService();

        var first = await service.QueryAsync(Query());
        var second = await service.QueryAsync(Query());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(second.Status, Is.EqualTo(CourseAuditViewQueryStatus.Forbidden));
            Assert.That(second.Page, Is.Null);
            Assert.That(scenario.Contexts.Calls, Has.Count.EqualTo(2));
            Assert.That(scenario.Access.Calls.Select(call => call.Request.Subject!.Id),
                Is.EqualTo(new[] { ViewerId.ToString("D"), FilterActorId.ToString("D") }));
            Assert.That(scenario.Access.Calls.Last().Request.CorrelationId, Is.EqualTo("second-server-correlation"));
            Assert.That(scenario.Reader.Calls, Has.Count.EqualTo(1));
            Assert.That(scenario.Writer.Calls, Has.Count.EqualTo(1));
            Assert.That(scenario.Order, Is.EqualTo(new[] { "context", "access", "read", "write", "context", "access" }));
        }
    }

    [Test]
    public async Task Query_WithLogInjectionInTrustedContext_LogsOnlyFixedInternalInformation()
    {
        var scenario = new S15UnitQueryScenario();
        var logs = new S15UnitLogSink();
        scenario.Contexts.Handler = _ => ValueTask.FromResult<CourseAuditViewContext?>(
            Context(correlation: Secret + "\r\nforged error message"));

        var result = await scenario.CreateService(logs).QueryAsync(Query() with { Type = "raw-filter-marker" });

        AssertClosed(result, CourseAuditViewQueryStatus.Unavailable);
        Assert.That(logs.Entries, Has.Count.EqualTo(1));
        var log = logs.Entries.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.Message, Does.Not.Contain("\r").And.Not.Contain("\n"));
            Assert.That(log.Message, Does.Not.Contain("forged").And.Not.Contain("raw-filter-marker"));
            Assert.That(log.Message, Does.Not.Contain(ViewerId.ToString("D")).And.Not.Contain(CourseId.ToString("D")));
            Assert.That(log.Exception, Is.Null);
        }
        AssertNoSecret(result, logs);
    }

    [Test]
    public async Task Query_WhenFailureLoggerAlsoThrows_StillWithholdsThePage()
    {
        var scenario = new S15UnitQueryScenario();
        var logs = new S15UnitLogSink { ThrowOnLog = true };
        scenario.Reader.RowCount = 1;
        scenario.Writer.Handler = (_, _, _) => ValueTask.FromResult(AuditWriteResult.Unavailable());

        var result = await scenario.CreateService(logs).QueryAsync(Query());

        AssertClosed(result, CourseAuditViewQueryStatus.Unavailable);
        Assert.That(result.ToString(), Does.Not.Contain(Secret));
        Assert.That(scenario.Writer.Calls, Has.Count.EqualTo(1));
    }

    private static IEnumerable<TestCaseData> UnconfirmedWrites()
    {
        yield return new TestCaseData(AuditWriteResult.Rejected(AuditRejectionCode.InvalidContext))
            .SetName("Query_WhenWriterRejects_WithholdsPage");
        yield return new TestCaseData(new AuditWriteResult(AuditWriteStatus.Unavailable, AuditRejectionCode.None, RecordedEventId))
            .SetName("Query_WhenWriterIsUnavailableEvenWithEventId_WithholdsPage");
        yield return new TestCaseData(AuditWriteResult.Recorded(Guid.Empty))
            .SetName("Query_WhenWriterReportsRecordedWithEmptyEventId_WithholdsPage");
        yield return new TestCaseData(new AuditWriteResult(AuditWriteStatus.Recorded, AuditRejectionCode.None, null))
            .SetName("Query_WhenWriterReportsRecordedWithoutEventId_WithholdsPage");
        yield return new TestCaseData(new object?[] { null })
            .SetName("Query_WhenWriterReturnsNull_WithholdsPage");
    }

    private static void AssertClosed(CourseAuditViewQueryResult result, CourseAuditViewQueryStatus expected)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(expected));
            Assert.That(result.Page, Is.Null);
            Assert.That(result.Errors, Is.Empty);
        }
    }

    private static void AssertNoSecret(CourseAuditViewQueryResult result, S15UnitLogSink logs)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.ToString(), Does.Not.Contain(Secret));
            Assert.That(string.Join(";", result.Errors), Does.Not.Contain(Secret));
            Assert.That(string.Join(";", logs.Entries.Select(entry => entry.Message)), Does.Not.Contain(Secret));
            Assert.That(logs.Entries.All(entry => entry.Exception is null), Is.True);
        }
    }
}
