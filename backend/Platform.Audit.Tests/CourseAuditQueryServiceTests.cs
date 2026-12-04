using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.Persistence;

namespace Platform.Audit.Tests;

// S-07: the query service without a database (fake reader).
[TestFixture]
public sealed class CourseAuditQueryServiceTests
{
    private static readonly Guid CourseK = Guid.Parse("44444444-4444-4444-4444-444444444444");

    [Test]
    public async Task Query_WithInvalidFilter_DoesNotReadStorage()
    {
        var reader = new FakeReader(0);

        var result = await Service(reader).QueryAsync(new CourseAuditQuery(CourseK, PageSize: "0"));

        Assert.That(result.Status, Is.EqualTo(CourseAuditQueryStatus.Invalid));
        Assert.That(result.Page, Is.Null);
        Assert.That(reader.Calls, Is.Empty);
    }

    [Test]
    public async Task Query_WithEmptyCourse_IsRefusedWithoutStorageCall()
    {
        var reader = new FakeReader(0);

        var result = await Service(reader).QueryAsync(new CourseAuditQuery(Guid.Empty));

        Assert.That(result.Errors, Is.EqualTo(new[]
        {
            new CourseAuditQueryError(CourseAuditQueryField.CourseId, CourseAuditQueryErrorCode.Required)
        }));
        Assert.That(reader.Calls, Is.Empty);
    }

    [Test]
    public async Task Query_PassesCourseAndNormalizedFiltersToReader()
    {
        var reader = new FakeReader(0);

        await Service(reader).QueryAsync(new CourseAuditQuery(CourseK, Outcome: "denied", Page: "2", PageSize: "10"));

        var call = reader.Calls.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(call.CourseId, Is.EqualTo(CourseK));
            Assert.That(call.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(call.Offset, Is.EqualTo(10));
            Assert.That(call.PageSize, Is.EqualTo(10));
        }
    }

    [Test]
    public async Task Query_WhenReaderReturnsExtraRow_TrimsItAndReportsNextPage()
    {
        var result = await Service(new FakeReader(11)).QueryAsync(new CourseAuditQuery(CourseK, PageSize: "10"));

        Assert.That(result.Status, Is.EqualTo(CourseAuditQueryStatus.Ok));
        Assert.That(result.Page!.Items, Has.Count.EqualTo(10));
        Assert.That(result.Page.HasNextPage, Is.True);
    }

    [Test]
    public async Task Query_OnLastAllowedPage_TrimsExtraRowButReportsNoNextPage()
    {
        // page=101, pageSize=100: offset 10 000 is allowed; page 102 (offset 10 100) is refused.
        var result = await Service(new FakeReader(101)).QueryAsync(
            new CourseAuditQuery(CourseK, Page: "101", PageSize: "100"));

        Assert.That(result.Status, Is.EqualTo(CourseAuditQueryStatus.Ok));
        Assert.That(result.Page!.Items, Has.Count.EqualTo(100));
        Assert.That(result.Page.HasNextPage, Is.False);

        var next = await Service(new FakeReader(0)).QueryAsync(
            new CourseAuditQuery(CourseK, Page: "102", PageSize: "100"));
        Assert.That(next.Status, Is.EqualTo(CourseAuditQueryStatus.Invalid));
    }

    [TestCase("100", "100")]  // next page 101 has offset 10 000: allowed
    [TestCase("200", "50")]   // next page 201 has offset 10 000: allowed
    public async Task Query_WhenNextPageIsWithinOffsetLimit_ReportsNextPage(string page, string pageSize)
    {
        var size = int.Parse(pageSize);
        var result = await Service(new FakeReader(size + 1)).QueryAsync(
            new CourseAuditQuery(CourseK, Page: page, PageSize: pageSize));

        Assert.That(result.Page!.Items, Has.Count.EqualTo(size));
        Assert.That(result.Page.HasNextPage, Is.True);

        var nextPage = (int.Parse(page) + 1).ToString();
        var next = await Service(new FakeReader(0)).QueryAsync(
            new CourseAuditQuery(CourseK, Page: nextPage, PageSize: pageSize));
        Assert.That(next.Status, Is.EqualTo(CourseAuditQueryStatus.Ok));
    }

    [TestCase(0)]
    [TestCase(10)]
    public async Task Query_WhenReaderReturnsAtMostPageSize_HasNoNextPage(int rows)
    {
        var result = await Service(new FakeReader(rows)).QueryAsync(new CourseAuditQuery(CourseK, PageSize: "10"));

        Assert.That(result.Page!.Items, Has.Count.EqualTo(rows));
        Assert.That(result.Page.HasNextPage, Is.False);
        Assert.That(result.Page.CourseId, Is.EqualTo(CourseK));
    }

    [Test]
    public async Task Query_WhenStorageFails_ReturnsUnavailableWithoutDetails()
    {
        var reader = new FakeReader(0) { Failure = new InvalidOperationException("Host=db;Password=synthetic-marker") };

        var result = await Service(reader).QueryAsync(new CourseAuditQuery(CourseK));

        Assert.That(result.Status, Is.EqualTo(CourseAuditQueryStatus.Unavailable));
        Assert.That(result.Page, Is.Null);
        Assert.That(result.Errors, Is.Empty);
        Assert.That(result.ToString(), Does.Not.Contain("synthetic-marker"));
    }

    [Test]
    public async Task Query_WithoutQuery_IsRefusedAsCourseRequired_WithoutStorageCall()
    {
        var reader = new FakeReader(0);

        var result = await Service(reader).QueryAsync(null!);

        Assert.That(result.Status, Is.EqualTo(CourseAuditQueryStatus.Invalid));
        Assert.That(result.Errors, Is.EqualTo(new[]
        {
            new CourseAuditQueryError(CourseAuditQueryField.CourseId, CourseAuditQueryErrorCode.Required)
        }));
        Assert.That(reader.Calls, Is.Empty);
    }

    [Test]
    public async Task Query_WhenReaderAnswersWithoutAList_ReturnsUnavailable()
    {
        var result = await Service(new FakeReader(0) { AnswersWithoutList = true })
            .QueryAsync(new CourseAuditQuery(CourseK));

        Assert.That(result.Status, Is.EqualTo(CourseAuditQueryStatus.Unavailable));
        Assert.That(result.Page, Is.Null);
    }

    [Test]
    public void Result_WithoutPage_FailsClosedAsUnavailable()
    {
        Assert.That(CourseAuditQueryResult.Ok(null!), Is.SameAs(CourseAuditQueryResult.Unavailable));
    }

    [Test]
    public void Result_InvalidWithoutErrors_FailsClosedAsUnavailable()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(CourseAuditQueryResult.Invalid([]), Is.SameAs(CourseAuditQueryResult.Unavailable));
            Assert.That(CourseAuditQueryResult.Invalid(null!), Is.SameAs(CourseAuditQueryResult.Unavailable));
        }
    }

    [Test]
    public async Task Reader_WithoutCourse_SendsNoSqlAndReturnsNoRows()
    {
        // A closed local port: any SQL fails, so an empty answer shows that nothing was sent (T07).
        await using var context = new AuditDbContext(new DbContextOptionsBuilder<AuditDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=audit_unreachable;Username=audit_unreachable;Timeout=1;Pooling=false")
            .Options);
        var reader = new PostgresCourseAuditEventReader(context);
        var now = DateTimeOffset.UtcNow;
        var withoutCourse = new NormalizedCourseAuditQuery(
            Guid.Empty, null, null, null, now.AddDays(-1), now, null, 1, 10);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await reader.ReadPageAsync(withoutCourse), Is.Empty);
            Assert.That(await reader.ReadPageAsync(null!), Is.Empty);
            // Control: with a course the same reader does send SQL, and the closed port refuses it.
            Assert.That(async () => await reader.ReadPageAsync(withoutCourse with { CourseId = CourseK }),
                Throws.Exception);
        }
    }

    [Test]
    public void Query_WhenCancelled_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var reader = new FakeReader(0) { Failure = new OperationCanceledException(cancellation.Token) };

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await Service(reader).QueryAsync(new CourseAuditQuery(CourseK), cancellation.Token));
    }

    private static CourseAuditQueryService Service(FakeReader reader) =>
        new(CourseAuditQueryNormalizerTests.Normalizer(), reader);

    private sealed class FakeReader(int rows) : ICourseAuditEventReader
    {
        public List<NormalizedCourseAuditQuery> Calls { get; } = [];

        public Exception? Failure { get; init; }

        public bool AnswersWithoutList { get; init; }

        public Task<IReadOnlyList<CourseAuditEventDto>> ReadPageAsync(
            NormalizedCourseAuditQuery query, CancellationToken cancellationToken = default)
        {
            Calls.Add(query);
            if (Failure is not null)
                throw Failure;
            if (AnswersWithoutList)
                return Task.FromResult<IReadOnlyList<CourseAuditEventDto>>(null!);

            IReadOnlyList<CourseAuditEventDto> result = Enumerable.Range(0, rows)
                .Select(index => new CourseAuditEventDto(Guid.NewGuid(), query.To.AddSeconds(-index - 1),
                    AuditEventTypes.CourseMemberRoleChanged, AuditOutcome.Success, AuditActorKind.User,
                    Guid.NewGuid(), AuditResourceTypes.Account, "acc", "corr-0001"))
                .ToArray();
            return Task.FromResult(result);
        }
    }
}
