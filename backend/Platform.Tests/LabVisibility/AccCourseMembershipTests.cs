using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.LabVisibility.Application.EvaluatorKeys;
using Platform.LabVisibility.Composition;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.TestSupport;

using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using LabCourseRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.Tests.LabVisibility;

// #299: van Development-a i Testing-a članstvo dolazi samo iz ACC-02 (IMembershipReader).
public class AccCourseMembershipTests
{
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid LabId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid TeacherId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private const string SecretAnswer = "SECRET-ANSWER-ACC-02";

    [TestCase(AccessCourseRole.Student, MembershipStatus.Active, LabCourseRole.Student)]
    [TestCase(AccessCourseRole.Teacher, MembershipStatus.Active, LabCourseRole.Teacher)]
    [TestCase(AccessCourseRole.Assistant, MembershipStatus.Active, LabCourseRole.None)]
    [TestCase(AccessCourseRole.Unknown, MembershipStatus.Active, LabCourseRole.None)]
    [TestCase(AccessCourseRole.Student, MembershipStatus.Left, LabCourseRole.None)]
    [TestCase(AccessCourseRole.Teacher, MembershipStatus.Left, LabCourseRole.None)]
    [TestCase(AccessCourseRole.Student, MembershipStatus.Suspended, LabCourseRole.None)]
    [TestCase(AccessCourseRole.Teacher, MembershipStatus.Suspended, LabCourseRole.None)]
    [TestCase(AccessCourseRole.Teacher, MembershipStatus.Unknown, LabCourseRole.None)]
    public async Task Membership_MapsToLabRole(AccessCourseRole role, MembershipStatus status, LabCourseRole expected)
    {
        var reader = new FakeMembershipReader();
        reader.Set(TeacherId, CourseId, role, status);

        var adapter = new AccCourseMembership(reader, new CapturingLogger<AccCourseMembership>());

        Assert.That(await adapter.GetRoleAsync(CourseId, TeacherId), Is.EqualTo(expected));
    }

    [Test]
    public async Task MembershipReturnedForWrongUser_IsDenied()
    {
        var reader = new FakeMembershipReader
        {
            ForcedMembership = new CourseMembership(
                Guid.NewGuid(), CourseId, AccessCourseRole.Teacher,
                MembershipStatus.Active, new HashSet<string>())
        };

        var adapter = new AccCourseMembership(
            reader, new CapturingLogger<AccCourseMembership>());

        Assert.That(
            await adapter.GetRoleAsync(CourseId, TeacherId),
            Is.EqualTo(LabCourseRole.None));
    }

    [Test]
    public async Task MembershipReturnedForWrongCourse_IsDenied()
    {
        var reader = new FakeMembershipReader
        {
            ForcedMembership = new CourseMembership(
                TeacherId, Guid.NewGuid(), AccessCourseRole.Teacher,
                MembershipStatus.Active, new HashSet<string>())
        };

        var adapter = new AccCourseMembership(
            reader, new CapturingLogger<AccCourseMembership>());

        Assert.That(
            await adapter.GetRoleAsync(CourseId, TeacherId),
            Is.EqualTo(LabCourseRole.None));
    }

    [Test]
    public async Task MissingMembership_IsNone()
    {
        var adapter = new AccCourseMembership(new FakeMembershipReader(), new CapturingLogger<AccCourseMembership>());

        Assert.That(await adapter.GetRoleAsync(CourseId, TeacherId), Is.EqualTo(LabCourseRole.None));
    }

    // Uloga se ne vezuje za pogrešan kurs ni korisnika: reader dobija (nalog, kurs) tim redom.
    [Test]
    public async Task TeacherOfAnotherCourse_IsNone()
    {
        var reader = new FakeMembershipReader();
        reader.Set(TeacherId, Guid.NewGuid(), AccessCourseRole.Teacher, MembershipStatus.Active);
        reader.Set(CourseId, TeacherId, AccessCourseRole.Teacher, MembershipStatus.Active);

        var adapter = new AccCourseMembership(reader, new CapturingLogger<AccCourseMembership>());

        Assert.That(await adapter.GetRoleAsync(CourseId, TeacherId), Is.EqualTo(LabCourseRole.None));
    }

    // Negativni test: nedostupan ACC-02 nikad ne daje ulogu; log nema ID-jeve ni tekst izuzetka.
    [Test]
    public async Task UnavailableSource_IsNone_AndLogHasNoDetails()
    {
        var reader = new FakeMembershipReader { Failure = new InvalidOperationException($"db down for {TeacherId}") };
        var logger = new CapturingLogger<AccCourseMembership>();

        var role = await new AccCourseMembership(reader, logger).GetRoleAsync(CourseId, TeacherId);

        var entry = logger.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(role, Is.EqualTo(LabCourseRole.None));
            Assert.That(entry.EventId, Is.EqualTo(AccCourseMembership.MembershipUnavailable.Id));
            Assert.That(entry.Message, Does.Not.Contain(TeacherId.ToString()));
            Assert.That(entry.Message, Does.Not.Contain("db down"));
        });
    }

    // #323: „nije član“ i „izvor nedostupan“ su različiti ishodi; GetRoleAsync oba vraća kao None.
    [Test]
    public async Task GetMembershipAsync_UnavailableSource_IsFailure()
    {
        var reader = new FakeMembershipReader { Failure = new InvalidOperationException("db down") };

        var result = await new AccCourseMembership(reader, new CapturingLogger<AccCourseMembership>())
            .GetMembershipAsync(CourseId, TeacherId);

        Assert.That(result, Is.EqualTo(new LabVisibilityResult<LabCourseRole>.Failure(LabVisibilityErrorCodes.MembershipUnavailable)));
    }

    [Test]
    public async Task GetMembershipAsync_NotMember_IsSuccessNone()
    {
        var result = await new AccCourseMembership(new FakeMembershipReader(), new CapturingLogger<AccCourseMembership>())
            .GetMembershipAsync(CourseId, TeacherId);

        Assert.That(result, Is.EqualTo(new LabVisibilityResult<LabCourseRole>.Success(LabCourseRole.None)));
    }

    [Test]
    public void CancelledCaller_IsNotTurnedIntoNone()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var reader = new FakeMembershipReader { Failure = new OperationCanceledException(cancelled.Token) };

        var adapter = new AccCourseMembership(reader, new CapturingLogger<AccCourseMembership>());

        Assert.That(
            async () => await adapter.GetRoleAsync(CourseId, TeacherId, cancelled.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    [TestCase("Production", typeof(AccCourseMembership))]
    [TestCase("Staging", typeof(AccCourseMembership))]
    [TestCase("Development", typeof(InMemoryCourseMembership))]
    [TestCase("Testing", typeof(InMemoryCourseMembership))]
    [TestCase(null, typeof(InMemoryCourseMembership))]
    public async Task Environment_ChoosesMembershipSource(string? environment, Type expected)
    {
        await using var provider = BuildProvider(environment, new FakeMembershipReader());

        Assert.That(provider.GetRequiredService<ICourseMembership>(), Is.InstanceOf(expected));
    }

    // Ceo tok van Development-a: politika ključa čita ulogu iz ACC-02 pri svakom zahtevu.
    [Test]
    public async Task Production_KeyAccessFollowsAcc02Membership()
    {
        var reader = new FakeMembershipReader();
        await using var provider = BuildProvider("Production", reader);
        await SeedLabAsync(provider);
        var keys = provider.GetRequiredService<EvaluatorKeyReader>();
        var teacher = new SubjectRef(TeacherId.ToString(), AccountState.Active);

        reader.Set(TeacherId, CourseId, AccessCourseRole.Teacher, MembershipStatus.Active);
        var whileActive = await keys.ReadAsync(teacher, LabId, "corr-1");

        reader.Set(TeacherId, CourseId, AccessCourseRole.Teacher, MembershipStatus.Suspended);
        var afterSuspension = await keys.ReadAsync(teacher, LabId, "corr-2");

        reader.Set(TeacherId, CourseId, AccessCourseRole.Assistant, MembershipStatus.Active);
        var asAssistant = await keys.ReadAsync(teacher, LabId, "corr-3");

        reader.Failure = new InvalidOperationException("db down");
        var whileUnavailable = await keys.ReadAsync(teacher, LabId, "corr-4");

        Assert.Multiple(() =>
        {
            Assert.That(whileActive, Is.Not.Null);
            Assert.That(afterSuspension, Is.Null);
            Assert.That(asAssistant, Is.Null);
            Assert.That(whileUnavailable, Is.Null);
        });
    }

    // In-memory članstvo se van Development-a i Testing-a ne koristi, ni kad je popunjeno.
    [Test]
    public async Task Production_IgnoresInMemoryMembership()
    {
        await using var provider = BuildProvider("Production", new FakeMembershipReader());
        await SeedLabAsync(provider);
        provider.GetRequiredService<InMemoryCourseMembership>().Set(CourseId, TeacherId, LabCourseRole.Teacher);

        var key = await provider.GetRequiredService<EvaluatorKeyReader>()
            .ReadAsync(new SubjectRef(TeacherId.ToString(), AccountState.Active), LabId, "corr-1");

        Assert.That(key, Is.Null);
    }

    private static ServiceProvider BuildProvider(string? environment, FakeMembershipReader reader)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (environment is not null)
        {
            services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment(environment));
        }

        services.AddLabVisibility();
        services.AddLabVisibilityAccess();
        services.AddAccessControl();
        services.AddSingleton<IMembershipReader>(reader);

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static async Task SeedLabAsync(IServiceProvider provider)
    {
        var content = TestLabs.NewLab(
            LabId,
            CourseId,
            TeacherId,
            LabVisibilityState.Draft,
            "Analiza dnevnika",
            "Pronađi povezane događaje",
            [TestLabs.NewTask("t1", 1, "Koji događaj je prvi?", ["A", "B"])]);
        provider.GetRequiredService<InMemoryLabPublicContentReader>().Save(content);
        await provider.GetRequiredService<IEvaluatorKeyStore>().SaveAsync(
            TestLabs.NewKey(content, [TestLabs.NewAnswer("t1", SecretAnswer)]));
    }

    private sealed class FakeMembershipReader : IMembershipReader
    {
        private readonly ConcurrentDictionary<(Guid AccountId, Guid CourseId), CourseMembership> memberships = new();

        public CourseMembership? ForcedMembership { get; set; }

        public Exception? Failure { get; set; }

        public void Set(Guid accountId, Guid courseId, AccessCourseRole role, MembershipStatus status) =>
            memberships[(accountId, courseId)] =
                new CourseMembership(accountId, courseId, role, status, new HashSet<string>());

        public ValueTask<CourseMembership?> GetAsync(
            Guid accountId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            if (ForcedMembership is not null)
                return ValueTask.FromResult<CourseMembership?>(ForcedMembership);

            return ValueTask.FromResult(memberships.TryGetValue((accountId, courseId), out var membership)
                ? membership
                : null);
        }
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Platform.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(int EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((eventId.Id, formatter(state, exception) + (exception?.ToString() ?? string.Empty)));
    }
}
