using System.Data.Common;
using Microsoft.Extensions.Logging;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// M2-04-FINAL review. How ACC-06 visibility treats a failing dependency, unit level.
/// <para>
/// Kept apart:
/// an expected business failure is a denial (NotFound, audited; covered in MaterialVisibilityServiceTests);
/// a supported technical failure of a reader (database, timeout, HTTP, a dependency's own cancellation,
/// or a wrapper of one of these) is an Internal error with a fixed message, never an allow, never an
/// empty list, and only the exception type is logged;
/// a technical failure of the denial audit sink keeps the denial (NotFound) and logs the lost record;
/// any other exception (a programming defect) and the caller's own cancellation propagate unchanged.
/// </para>
/// </summary>
public class MaterialVisibilityDependencyFailureTests
{
    private const string Unavailable = "Material visibility is temporarily unavailable.";
    private const string SecretDetail = "Host=db.internal;Password=synthetic";

    private Guid _student;
    private Guid _course;
    private Guid _group;
    private MaterialRef _material = null!;
    private Inputs _inputs = null!;
    private RecordingLogger _log = null!;

    public enum Dependency
    {
        AccountStatus,
        CourseMembership,
        CourseState,
        AccessRules,
        GroupMembership,
        AuditSink
    }

    public enum Failure
    {
        Database,
        Timeout,
        Http,
        DependencyCancellation,
        WrappedDatabase,
        Defect
    }

    [SetUp]
    public void SetUp()
    {
        _student = Guid.NewGuid();
        _course = Guid.NewGuid();
        _group = Guid.NewGuid();
        // Restricted to a group the student is not in, so every reader is used and the audit sink is reached
        _material = new MaterialRef(MaterialType.Attachment, Guid.NewGuid());
        _inputs = new Inputs(_student, _course, _group, _material);
        _log = new RecordingLogger();
    }

    // D01. Direct access: a database failure of any reader is Internal; nothing is allowed or audited.
    [TestCase(Dependency.AccountStatus)]
    [TestCase(Dependency.CourseMembership)]
    [TestCase(Dependency.CourseState)]
    [TestCase(Dependency.AccessRules)]
    [TestCase(Dependency.GroupMembership)]
    public async Task CanAccess_ReaderFailure_ReturnsInternalWithFixedMessage(Dependency failing)
    {
        _inputs.Fail(failing, Failure.Database);

        var result = await Service().CanAccessAsync(_material, MaterialAction.Read);

        AssertUnavailable(result.IsSuccess, result.Error);
        Assert.That(_inputs.RecordedDenials, Is.Zero);
        AssertLoggedTypeOnly(LogLevel.Warning, typeof(SyntheticDbException));
    }

    // D02. List filtering: a reader failure never turns into an empty or partial list.
    [TestCase(Dependency.AccountStatus)]
    [TestCase(Dependency.CourseMembership)]
    [TestCase(Dependency.CourseState)]
    [TestCase(Dependency.AccessRules)]
    [TestCase(Dependency.GroupMembership)]
    public async Task FilterVisible_ReaderFailure_ReturnsInternalNotEmptyList(Dependency failing)
    {
        _inputs.Fail(failing, Failure.Database);

        var result = await Service().FilterVisibleAsync(_course);

        AssertUnavailable(result.IsSuccess, result.Error);
        Assert.That(result.Value, Is.Null, "no list at all, not an empty one");
        AssertLoggedTypeOnly(LogLevel.Warning, typeof(SyntheticDbException));
    }

    // D03. Every supported kind of technical failure is handled, on both paths.
    [TestCase(Failure.Timeout, typeof(TimeoutException))]
    [TestCase(Failure.Http, typeof(HttpRequestException))]
    [TestCase(Failure.DependencyCancellation, typeof(TaskCanceledException))]
    [TestCase(Failure.WrappedDatabase, typeof(InvalidOperationException))]
    public async Task SupportedTechnicalFailure_ReturnsInternal(Failure failure, Type loggedType)
    {
        _inputs.Fail(Dependency.CourseMembership, failure);

        var access = await Service().CanAccessAsync(_material, MaterialAction.Read, CancellationToken.None);
        var list = await Service().FilterVisibleAsync(_course, CancellationToken.None);

        AssertUnavailable(access.IsSuccess, access.Error);
        AssertUnavailable(list.IsSuccess, list.Error);
        Assert.That(_log.Entries.Select(e => e.Message), Has.All.Contain(loggedType.FullName!));
    }

    // D04. A programming defect is not a dependency failure: it propagates on both paths and is not
    // logged as an outage, so it is not masked.
    [TestCase(Dependency.CourseMembership)]
    [TestCase(Dependency.AccessRules)]
    public void ProgrammingDefect_Propagates(Dependency failing)
    {
        _inputs.Fail(failing, Failure.Defect);

        Assert.ThrowsAsync<InvalidOperationException>(() => Service().CanAccessAsync(_material, MaterialAction.Read));
        Assert.ThrowsAsync<InvalidOperationException>(() => Service().FilterVisibleAsync(_course));
        Assert.That(_log.Entries, Is.Empty);
    }

    // D05. The caller's cancellation is not a dependency failure: it propagates on both paths.
    [Test]
    public void CallerCancellation_Propagates()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        _inputs.Fail(Dependency.CourseMembership, Failure.DependencyCancellation);

        Assert.CatchAsync<OperationCanceledException>(() => Service().CanAccessAsync(_material, MaterialAction.Read, cancelled.Token));
        Assert.CatchAsync<OperationCanceledException>(() => Service().FilterVisibleAsync(_course, cancelled.Token));
        Assert.That(_log.Entries, Is.Empty);
    }

    // D06. A technical failure of the denial audit sink keeps the established denial: NotFound with
    // the usual message, and the lost audit record is logged without the exception text.
    [TestCase(Failure.Database, typeof(SyntheticDbException))]
    [TestCase(Failure.Timeout, typeof(TimeoutException))]
    public async Task AuditSinkFailure_KeepsDenial(Failure failure, Type loggedType)
    {
        _inputs.Fail(Dependency.AuditSink, failure);

        var result = await Service().CanAccessAsync(_material, MaterialAction.Read);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(result.Error.Message, Is.EqualTo("Material not found."));
        AssertLoggedTypeOnly(LogLevel.Error, loggedType);
        Assert.That(_log.Entries[0].Message, Does.Contain(nameof(DenialReason.NotInGroup)));
    }

    // D07. A defect in the audit sink is not hidden either.
    [Test]
    public void AuditSinkDefect_Propagates()
    {
        _inputs.Fail(Dependency.AuditSink, Failure.Defect);

        Assert.ThrowsAsync<InvalidOperationException>(() => Service().CanAccessAsync(_material, MaterialAction.Read));
    }

    // D08. Control: with healthy dependencies the same setup is an ordinary audited denial (NotFound).
    [Test]
    public async Task HealthyDependencies_GiveOrdinaryDenial()
    {
        var result = await Service().CanAccessAsync(_material, MaterialAction.Read);

        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(_inputs.RecordedDenials, Is.EqualTo(1));
        Assert.That(_log.Entries, Is.Empty);
    }

    private static void AssertUnavailable(bool isSuccess, Error? error)
    {
        Assert.That(isSuccess, Is.False);
        Assert.That(error!.Type, Is.EqualTo(ErrorType.Internal));
        Assert.That(error.Message, Is.EqualTo(Unavailable));
    }

    private void AssertLoggedTypeOnly(LogLevel expectedLevel, Type exceptionType)
    {
        Assert.That(_log.Entries, Has.Count.EqualTo(1));
        var (level, message, exception) = _log.Entries[0];
        Assert.Multiple(() =>
        {
            Assert.That(level, Is.EqualTo(expectedLevel));
            Assert.That(message, Does.Contain(exceptionType.FullName!).And.Contain("m2-04-dependency"));
            Assert.That(message, Does.Not.Contain(SecretDetail), "the exception text stays out of the log");
            Assert.That(exception, Is.Null, "the exception object is not logged");
        });
    }

    private MaterialVisibilityService Service() =>
        new(new FixedActor(_student), new FixedCorrelation(), _inputs, _inputs, _inputs, _inputs, _inputs, _inputs,
            TimeProvider.System, _log);

    private sealed class SyntheticDbException(string message) : DbException(message);

    private sealed class FixedActor(Guid userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => true;
    }

    private sealed class FixedCorrelation : ICorrelationContext
    {
        public string CorrelationId => "m2-04-dependency";
    }

    private sealed class RecordingLogger : ILogger<MaterialVisibilityService>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }

    /// <summary>
    /// One active student in one active course, not in the material's group. The selected dependency
    /// fails in the selected way; every exception message holds a fake secret.
    /// </summary>
    private sealed class Inputs(Guid student, Guid course, Guid group, MaterialRef material)
        : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader,
          IMaterialAccessRuleReader, IGroupMembershipReader, IVisibilityAuditWriter
    {
        private Dependency? _failing;
        private Failure _failure;

        public int RecordedDenials { get; private set; }

        public void Fail(Dependency dependency, Failure failure) => (_failing, _failure) = (dependency, failure);

        private MaterialAccessRule Rule => new(material, course, MaterialVisibility.RestrictedToGroups, [group]);

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Answer(Dependency.AccountStatus, AccountStatus.Active, ct);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Answer<CourseMembership?>(Dependency.CourseMembership,
                accountId == student && courseId == course ? new CourseMembership(course, CourseRole.Student, true, false) : null, ct);

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Answer<CourseState?>(Dependency.CourseState, courseId == course ? CourseState.Active : null, ct);

        public Task<MaterialAccessRule?> FindAsync(MaterialRef materialRef, CancellationToken ct = default) =>
            Answer<MaterialAccessRule?>(Dependency.AccessRules, materialRef == material ? Rule : null, ct);

        public Task<IReadOnlyList<MaterialAccessRule>> ListByCourseAsync(Guid courseId, CancellationToken ct = default) =>
            Answer<IReadOnlyList<MaterialAccessRule>>(Dependency.AccessRules, courseId == course ? [Rule] : [], ct);

        public Task<IReadOnlyList<GroupMembership>> GroupsOfAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Answer<IReadOnlyList<GroupMembership>>(Dependency.GroupMembership, [], ct);

        public async Task WriteDenialAsync(VisibilityDenial denial, CancellationToken ct = default)
        {
            await Answer(Dependency.AuditSink, 0, ct);
            RecordedDenials++;
        }

        private Task<T> Answer<T>(Dependency dependency, T value, CancellationToken ct)
        {
            if (_failing != dependency)
                return Task.FromResult(value);
            if (ct.IsCancellationRequested)
                return Task.FromCanceled<T>(ct);

            Exception exception = _failure switch
            {
                Failure.Database => new SyntheticDbException(SecretDetail),
                Failure.Timeout => new TimeoutException(SecretDetail),
                Failure.Http => new HttpRequestException(SecretDetail),
                Failure.DependencyCancellation => new TaskCanceledException(SecretDetail),
                Failure.WrappedDatabase => new InvalidOperationException(SecretDetail, new SyntheticDbException(SecretDetail)),
                _ => new InvalidOperationException(SecretDetail)
            };
            return Task.FromException<T>(exception);
        }
    }
}
