using NUnit.Framework;
using Platform.Audit.Contracts;
using static Platform.Audit.Tests.CourseViewQueries.S15UnitQueryScenario;

namespace Platform.Audit.Tests.CourseViewQueries;

[TestFixture]
public sealed class CourseAuditViewConcurrencyTests
{
    [Test]
    public async Task InterleavedViewers_KeepTheirAuthorizedActorCourseAndCorrelationSeparate()
    {
        var first = new S15UnitQueryScenario();
        var second = new S15UnitQueryScenario();
        var otherCourse = Guid.Parse("44444444-4444-4444-4444-444444444445");
        var readingFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Reader.Handler = async (query, _) =>
        {
            readingFirst.TrySetResult();
            await releaseFirst.Task;
            return S15UnitReader.Rows(query, 1);
        };
        second.Reader.RowCount = 1;
        second.Contexts.Handler = _ => ValueTask.FromResult<Platform.Audit.Application.CourseView.CourseAuditViewContext?>(
            Context(FilterActorId, "other-server-correlation"));

        var firstQuery = first.CreateService().QueryAsync(Query());
        await readingFirst.Task.WaitAsync(TimeSpan.FromSeconds(10));
        CourseAuditViewQueryResult secondResult;
        try
        {
            secondResult = await second.CreateService().QueryAsync(new CourseAuditQuery(otherCourse));
        }
        finally
        {
            releaseFirst.TrySetResult();
        }
        var firstResult = await firstQuery.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(firstResult.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(secondResult.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(firstResult.Page!.CourseId, Is.EqualTo(CourseId));
            Assert.That(secondResult.Page!.CourseId, Is.EqualTo(otherCourse));
            Assert.That(first.Writer.Calls.Single().Context.Actor.Id, Is.EqualTo(ViewerId));
            Assert.That(second.Writer.Calls.Single().Context.Actor.Id, Is.EqualTo(FilterActorId));
            Assert.That(first.Writer.Calls.Single().Context.CorrelationId, Is.EqualTo(TrustedCorrelation));
            Assert.That(second.Writer.Calls.Single().Context.CorrelationId, Is.EqualTo("other-server-correlation"));
            Assert.That(first.Writer.Calls.Single().Draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(second.Writer.Calls.Single().Draft.CourseId, Is.EqualTo(otherCourse));
        });
    }
}
