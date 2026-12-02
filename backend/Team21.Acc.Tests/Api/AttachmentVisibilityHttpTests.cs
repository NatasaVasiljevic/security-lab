using Team21.Acc.Core.Groups.Interfaces;
using Platform.Audit.Composition;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Api.Services.Identity;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Tests.Groups;
using AccountStatus = Team21.Acc.Core.Groups.Visibility.AccountStatus;
using CourseRole = Team21.Acc.Core.Groups.Visibility.CourseRole;

namespace Team21.Acc.Tests.Api;

/// <summary>
/// M2-04-FINAL. ACC-06 visibility of <b>attachment references</b> (<see cref="MaterialType.Attachment"/>)
/// through real HTTP requests.
/// <para>
/// Spec ACC-06: members of one group do not see the closed materials of another. Attachments are one
/// kind of such material. The attachment module itself (AUT-05, AUT-10) has no assigned team, so,
/// as the teaching assistant confirmed, that dependency stays a test double until its owner delivers it.
/// </para>
/// <para>
/// Real: Program host with session, CSRF and Access middleware, the ACC-06 endpoints,
/// GroupService, MaterialVisibilityService, MaterialAccessRuleReader and GroupMembershipReader over the
/// groups schema (SQLite in memory with an explicit IGroupMutationAudit double, since removals need a
/// real transaction; in the PostgreSql fixture a disposable database built by the real Groups and Audit
/// migrations, with the real central TransactionalGroupAudit from the host). Test doubles only for inputs owned by other teams: account status (IDN), course
/// membership (ACC-02), course state (ACC-01 store), the local audit sinks, and an ACC-02 outage switch.
/// </para>
/// <para>
/// These tests prove which attachment <b>references</b> ACC-06 exposes. They do not deliver or protect
/// file content: that is the job of the attachment owner, which must ask
/// <see cref="IMaterialVisibilityService.CanAccessAsync"/> first (see AttachmentContentBoundaryTests).
/// </para>
/// </summary>
[TestFixture(false)]
[TestFixture(true, Category = "PostgreSql")]
public class AttachmentVisibilityHttpTests(bool postgres)
{
    private AttachmentWorld _world = null!;
    private DisposableGroupsDatabases? _databases;
    private SqliteGroupsDatabase? _sqlite;
    private AttachmentHostFactory _factory = null!;
    private HttpClient _client = null!;

    [SetUp]
    public async Task SetUp()
    {
        DbContextOptions<GroupsDbContext> groupOptions;
        if (postgres)
        {
            if (DisposableGroupsDatabases.ServerConnectionString is not { } server)
            {
                Assert.Ignore($"Set {DisposableGroupsDatabases.ConnectionVariable} to a dedicated PostgreSQL test server.");
                return;
            }
            _databases = new DisposableGroupsDatabases(server);
            groupOptions = await _databases.CreateAsync();
        }
        else
        {
            _sqlite = new SqliteGroupsDatabase();
            groupOptions = _sqlite.Options;
        }

        try
        {
            if (postgres)
                await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(CentralGroupAudit.ConnectionStringOf(groupOptions));
            _world = new AttachmentWorld(groupOptions, postgres);
            await _world.SeedAsync();
            _factory = new AttachmentHostFactory(_world);
            _client = _factory.CreateCsrfClient(new WebApplicationFactoryClientOptions
            {
                HandleCookies = false,
                BaseAddress = new Uri("https://localhost")
            });
        }
        catch
        {
            // NUnit skips TearDown when SetUp fails, so the database created above is dropped here
            await TearDown();
            throw;
        }
    }

    [TearDown]
    public async Task TearDown()
    {
        _client?.Dispose();
        _factory?.Dispose();
        (_client, _factory) = (null!, null!);
        if (_databases is not null)
        {
            await _databases.DisposeAsync();
            _databases = null;
        }
        _sqlite?.Dispose();
        _sqlite = null;
    }

    // AT01. ACC-06 positive: a member of the allowed group opens the attachment reference.
    [Test]
    public async Task AllowedGroupMember_OpensRestrictedAttachment()
    {
        var response = await GetAsync(AttachmentPath(_world.AttachmentA), AttachmentWorld.StudentAToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Multiple(() =>
        {
            Assert.That(body.RootElement.GetProperty("type").GetString(), Is.EqualTo("Attachment"));
            Assert.That(body.RootElement.GetProperty("materialId").GetGuid(), Is.EqualTo(_world.AttachmentA));
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "type", "materialId" }),
                "only the reference, never file content or metadata");
        });
        Assert.That(_world.Denials.Snapshot(), Is.Empty);
    }

    // AT02. ACC-06: a student of another group, also with a spoofed identity header, gets 404.
    // AT03. ACC-06: a course student in no group gets 404.
    [TestCase(AttachmentWorld.StudentBToken, TestName = "StudentOfOtherGroup_CannotOpenRestrictedAttachment")]
    [TestCase(AttachmentWorld.StudentCToken, TestName = "StudentWithoutGroup_CannotOpenRestrictedAttachment")]
    public async Task CourseStudentOutsideAllowedGroup_CannotOpenRestrictedAttachment(string token)
    {
        var response = await GetAsync(AttachmentPath(_world.AttachmentA), token, spoofAs: _world.StudentA);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        await AssertSafeBodyAsync(response);
        Assert.That(_world.Denials.Reasons(), Is.EqualTo(new[] { DenialReason.NotInGroup }));
    }

    // AT04. ACC-06: a course-wide attachment is visible to every active course student, group or not.
    [TestCase(AttachmentWorld.StudentAToken)]
    [TestCase(AttachmentWorld.StudentBToken)]
    [TestCase(AttachmentWorld.StudentCToken)]
    public async Task CourseWideAttachment_IsVisibleToEveryCourseStudent(string token)
    {
        var response = await GetAsync(AttachmentPath(_world.CourseWideAttachment), token);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    // AT05. SEC-01 (IDOR, cross-course). The course always comes from the stored rule, never from the
    // request: a student and the teacher of course A cannot open course B's attachment, a course B
    // student cannot open course A's attachments, and nobody lists the other course.
    [Test]
    public async Task CrossCourseAttachment_IsNotReachable()
    {
        var responses = new[]
        {
            await GetAsync(AttachmentPath(_world.OtherCourseAttachment), AttachmentWorld.StudentAToken),
            await GetAsync(AttachmentPath(_world.OtherCourseAttachment), AttachmentWorld.TeacherToken),
            await GetAsync(AttachmentPath(_world.AttachmentA), AttachmentWorld.OtherStudentToken),
            await GetAsync(AttachmentPath(_world.CourseWideAttachment), AttachmentWorld.OtherStudentToken),
            await GetAsync(MaterialsPath(_world.CourseB), AttachmentWorld.StudentAToken),
            await GetAsync(MaterialsPath(_world.CourseA), AttachmentWorld.OtherStudentToken)
        };

        foreach (var response in responses)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            await AssertSafeBodyAsync(response);
        }
        Assert.That(_world.Denials.Reasons(), Is.All.EqualTo(DenialReason.NotCourseMember));
        Assert.That(_world.Denials.Reasons(), Has.Length.EqualTo(responses.Length));
    }

    // AT06. ACC-06 list filtering: the course list shows each caller exactly the attachments the
    // direct check allows (plus the course-wide assignment); the teacher sees all of the course and
    // nothing of another course.
    [Test]
    public async Task CourseList_ShowsOnlyVisibleAttachments()
    {
        var expected = new Dictionary<string, Guid[]>
        {
            [AttachmentWorld.StudentAToken] = [_world.AttachmentA, _world.CourseWideAttachment],
            [AttachmentWorld.StudentBToken] = [_world.AttachmentB, _world.CourseWideAttachment],
            [AttachmentWorld.StudentCToken] = [_world.CourseWideAttachment],
            [AttachmentWorld.TeacherToken] = [_world.AttachmentA, _world.AttachmentB, _world.CourseWideAttachment]
        };

        foreach (var (token, attachments) in expected)
        {
            var response = await GetAsync(MaterialsPath(_world.CourseA), token);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), token);
            Assert.That(await ReadReferencesAsync(response),
                Is.EquivalentTo(attachments.Select(id => ("Attachment", id)).Append(CourseWideAssignmentRef)), token);

            // The list and the direct check agree for every attachment of the course
            foreach (var attachment in new[] { _world.AttachmentA, _world.AttachmentB, _world.CourseWideAttachment })
            {
                var direct = await GetAsync(AttachmentPath(attachment), token);
                Assert.That(direct.StatusCode,
                    Is.EqualTo(attachments.Contains(attachment) ? HttpStatusCode.OK : HttpStatusCode.NotFound),
                    $"{token} {attachment}");
            }
        }
    }

    // AT07. ACC-06, 2.1. Removing the student from the group through the real endpoint revokes the
    // restricted attachment on the next request, both directly and in the list.
    [Test]
    public async Task RemovingGroupMembership_RevokesAttachmentOnNextRequest()
    {
        var before = await GetAsync(AttachmentPath(_world.AttachmentA), AttachmentWorld.StudentAToken);
        Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK), "precondition: the member sees the attachment");

        var removed = await SendAsync(HttpMethod.Delete,
            $"/api/courses/{_world.CourseA}/groups/{_world.GroupA}/members/{_world.StudentA}", AttachmentWorld.TeacherToken);
        Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var open = await GetAsync(AttachmentPath(_world.AttachmentA), AttachmentWorld.StudentAToken);
        var list = await GetAsync(MaterialsPath(_world.CourseA), AttachmentWorld.StudentAToken);

        Assert.That(open.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await ReadReferencesAsync(list),
            Is.EquivalentTo(new[] { ("Attachment", _world.CourseWideAttachment), CourseWideAssignmentRef }));
    }

    // AT08. ACC-05, IDN-03. A blocked account in the allowed group sees no attachment and no list.
    // The Access layer stops it first (403, the same answer for a known and an unknown attachment), so
    // ACC-06 is never reached; ACC-06's own account check is covered in AttachmentContentBoundaryTests.
    [Test]
    public async Task BlockedAccount_CannotOpenOrListAttachments()
    {
        var responses = new[]
        {
            await GetAsync(AttachmentPath(_world.AttachmentA), AttachmentWorld.BlockedStudentToken),
            await GetAsync(AttachmentPath(_world.CourseWideAttachment), AttachmentWorld.BlockedStudentToken),
            await GetAsync(AttachmentPath(Guid.NewGuid()), AttachmentWorld.BlockedStudentToken),
            await GetAsync(MaterialsPath(_world.CourseA), AttachmentWorld.BlockedStudentToken)
        };

        foreach (var response in responses)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            await AssertSafeBodyAsync(response);
        }
        Assert.That(_world.Denials.Snapshot(), Is.Empty, "denied before the ACC-06 endpoint");
    }

    // AT09. ACC-06, ACC-01. In an archived course a student, even a member of the allowed group, gets
    // 404; the teacher keeps read access to the history.
    [Test]
    public async Task ArchivedCourse_DeniesStudentButKeepsTeacherAccess()
    {
        var student = await GetAsync(AttachmentPath(_world.ArchivedCourseAttachment), AttachmentWorld.ArchivedStudentToken);
        var studentList = await GetAsync(MaterialsPath(_world.ArchivedCourse), AttachmentWorld.ArchivedStudentToken);
        var teacher = await GetAsync(AttachmentPath(_world.ArchivedCourseAttachment), AttachmentWorld.TeacherToken);

        Assert.That(student.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(studentList.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        await AssertSafeBodyAsync(student);
        Assert.That(teacher.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(_world.Denials.Reasons(), Is.EqualTo(new[] { DenialReason.CourseArchived, DenialReason.CourseArchived }));
    }

    // AT10. ACC-05 (default deny), SEC-01. An unknown attachment, and an ID that exists only as a
    // course-wide assignment, answer 404 like a hidden one; the type is part of the reference.
    [Test]
    public async Task UnknownAttachmentOrOtherMaterialType_IsNotFound()
    {
        var unknown = await GetAsync(AttachmentPath(Guid.NewGuid()), AttachmentWorld.StudentAToken);
        var typeConfusion = await GetAsync(AttachmentPath(_world.CourseWideAssignment), AttachmentWorld.StudentAToken);
        var asAssignment = await GetAsync($"/api/materials/assignment/{_world.CourseWideAssignment}", AttachmentWorld.StudentAToken);

        Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(typeConfusion.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        await AssertSafeBodyAsync(typeConfusion);
        Assert.That(asAssignment.StatusCode, Is.EqualTo(HttpStatusCode.OK), "control: the same ID is visible as an assignment");
        Assert.That(_world.Denials.Reasons(), Is.EqualTo(new[] { DenialReason.NoRule, DenialReason.NoRule }));
    }

    // AT11. Fail closed, SEC-05, OPS-07. When the course membership source (ACC-02) fails, both the
    // direct check and the list answer a ProblemDetails 500 with a fixed message: no reference, no
    // empty list, no exception text. The failure is not recorded as a denial.
    [Test]
    public async Task MembershipSourceFailure_FailsClosed()
    {
        _world.FailMembershipLookups = true;

        foreach (var path in new[] { AttachmentPath(_world.AttachmentA), MaterialsPath(_world.CourseA) })
        {
            var response = await GetAsync(path, AttachmentWorld.StudentAToken);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError), path);
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"), path);
            await AssertSafeBodyAsync(response);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.That(body.RootElement.GetProperty("detail").GetString(),
                Is.EqualTo("Material visibility is temporarily unavailable."), path);
            Assert.That(body.RootElement.GetRawText(), Does.Not.Contain(AttachmentWorld.OutageMessage)
                .And.Not.Contain(nameof(TimeoutException)), path);
        }
        Assert.That(_world.Denials.Snapshot(), Is.Empty, "a technical failure is not recorded as a denial");
    }

    // SEC-05, OPS-07: an error body names no attachment, group or course and carries no internals
    private async Task AssertSafeBodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        foreach (var value in new[]
        {
            "Exception", "   at ", "Npgsql", "Password", "Host=", "StackTrace", "Group A", "Group B",
            _world.AttachmentA.ToString(), _world.AttachmentB.ToString(), _world.CourseWideAttachment.ToString(),
            _world.OtherCourseAttachment.ToString(), _world.ArchivedCourseAttachment.ToString(),
            _world.CourseWideAssignment.ToString(), _world.CourseB.ToString(), _world.GroupA.ToString(), _world.GroupB.ToString()
        })
            Assert.That(body, Does.Not.Contain(value), $"{(int)response.StatusCode} body leaks \"{value}\"");
    }

    private (string Type, Guid Id) CourseWideAssignmentRef => ("Assignment", _world.CourseWideAssignment);

    private static async Task<(string Type, Guid Id)[]> ReadReferencesAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("type").GetString()!, e.GetProperty("materialId").GetGuid()))
            .ToArray();
    }

    private Task<HttpResponseMessage> GetAsync(string path, string token, Guid? spoofAs = null) =>
        SendAsync(HttpMethod.Get, path, token, spoofAs);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, Guid? spoofAs = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        if (spoofAs is { } spoofed)
        {
            request.Headers.Add("X-Test-User", spoofed.ToString());
            request.Headers.Add("X-User-Id", spoofed.ToString());
        }

        var response = await _client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private static string AttachmentPath(Guid attachment) => $"/api/materials/attachment/{attachment}";
    private static string MaterialsPath(Guid course) => $"/api/courses/{course}/materials";

    private sealed class AttachmentHostFactory(AttachmentWorld world) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Outside Development: no startup migrations, no demo seed, no header actor
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                // Stores and other teams' inputs only; middleware, Access and Team 21 services stay real
                services.Replace(ServiceDescriptor.Scoped<PlatformIdentityDbContext>(
                    _ => new PlatformIdentityDbContext(world.IdentityOptions)));
                services.Replace(ServiceDescriptor.Scoped<IGroupsDbContext>(_ => world.GroupsDb()));
                services.Replace(ServiceDescriptor.Singleton<IAccountStatusReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseMembershipReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseStateReader>(world));
                services.Replace(ServiceDescriptor.Singleton<IVisibilityAuditWriter>(world.Denials));
                services.Replace(ServiceDescriptor.Singleton<IAuditTrail>(NoAuditTrail.Instance));
                // The real central adapter needs PostgreSQL; the SQLite fixture gets an explicit double
                if (!world.Postgres)
                    services.Replace(ServiceDescriptor.Singleton<IGroupMutationAudit>(world.Mutations));
            });
        }
    }

    /// <summary>Records ACC-06 visibility denials. Thread safe: the host may run requests in parallel.</summary>
    private sealed class RecordingVisibilityAuditWriter : IVisibilityAuditWriter
    {
        private readonly ConcurrentQueue<VisibilityDenial> _denials = new();

        public VisibilityDenial[] Snapshot() => [.. _denials];

        public DenialReason[] Reasons() => [.. _denials.Select(d => d.Reason)];

        public Task WriteDenialAsync(VisibilityDenial denial, CancellationToken ct = default)
        {
            _denials.Enqueue(denial);
            return Task.CompletedTask;
        }
    }

    private sealed class NoAuditTrail : IAuditTrail
    {
        public static readonly NoAuditTrail Instance = new();

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Course A (active): group A has StudentA and BlockedStudent, group B has StudentB, StudentC is in
    /// no group. Attachment A is restricted to group A, attachment B to group B, one attachment is
    /// course-wide, and one ID is a course-wide assignment only. Course B (active): its group has
    /// OtherStudent and holds a restricted attachment. Archived course: its group has ArchivedStudent and
    /// an attachment restricted to that group. The teacher teaches course A and the archived course.
    /// </summary>
    private sealed class AttachmentWorld(DbContextOptions<GroupsDbContext> groupOptions, bool postgres)
        : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader
    {
        public const string TeacherToken = "synthetic-m2-04-teacher";
        public const string StudentAToken = "synthetic-m2-04-student-a";
        public const string StudentBToken = "synthetic-m2-04-student-b";
        public const string StudentCToken = "synthetic-m2-04-student-c";
        public const string BlockedStudentToken = "synthetic-m2-04-blocked-student";
        public const string OtherStudentToken = "synthetic-m2-04-other-student";
        public const string ArchivedStudentToken = "synthetic-m2-04-archived-student";
        public const string OutageMessage = "synthetic ACC-02 membership outage";

        private readonly Dictionary<(Guid, Guid), CourseRole> _roles = new();
        private volatile bool _failMembershipLookups;

        public Guid Teacher { get; } = Guid.NewGuid();
        public Guid StudentA { get; } = Guid.NewGuid();
        public Guid StudentB { get; } = Guid.NewGuid();
        public Guid StudentC { get; } = Guid.NewGuid();
        public Guid BlockedStudent { get; } = Guid.NewGuid();
        public Guid OtherStudent { get; } = Guid.NewGuid();
        public Guid ArchivedStudent { get; } = Guid.NewGuid();
        public Guid CourseA { get; } = Guid.NewGuid();
        public Guid CourseB { get; } = Guid.NewGuid();
        public Guid ArchivedCourse { get; } = Guid.NewGuid();
        public Guid GroupA { get; } = Guid.NewGuid();
        public Guid GroupB { get; } = Guid.NewGuid();
        public Guid OtherCourseGroup { get; } = Guid.NewGuid();
        public Guid ArchivedCourseGroup { get; } = Guid.NewGuid();
        public Guid AttachmentA { get; } = Guid.NewGuid();
        public Guid AttachmentB { get; } = Guid.NewGuid();
        public Guid CourseWideAttachment { get; } = Guid.NewGuid();
        public Guid OtherCourseAttachment { get; } = Guid.NewGuid();
        public Guid ArchivedCourseAttachment { get; } = Guid.NewGuid();
        public Guid CourseWideAssignment { get; } = Guid.NewGuid();
        public RecordingVisibilityAuditWriter Denials { get; } = new();
        public RecordingGroupMutationAudit Mutations { get; } = new();
        public bool Postgres => postgres;

        /// <summary>Simulates an outage of the course membership source (ACC-02).</summary>
        public bool FailMembershipLookups
        {
            get => _failMembershipLookups;
            set => _failMembershipLookups = value;
        }

        public DbContextOptions<PlatformIdentityDbContext> IdentityOptions { get; } =
            new DbContextOptionsBuilder<PlatformIdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        public GroupsDbContext GroupsDb() => new(groupOptions);

        public async Task SeedAsync()
        {
            foreach (var (user, course, role) in new[]
            {
                (Teacher, CourseA, CourseRole.Teacher), (Teacher, ArchivedCourse, CourseRole.Teacher),
                (StudentA, CourseA, CourseRole.Student), (StudentB, CourseA, CourseRole.Student),
                (StudentC, CourseA, CourseRole.Student), (BlockedStudent, CourseA, CourseRole.Student),
                (OtherStudent, CourseB, CourseRole.Student), (ArchivedStudent, ArchivedCourse, CourseRole.Student)
            })
                _roles[(user, course)] = role;

            var now = DateTimeOffset.UtcNow;
            await using (var identity = new PlatformIdentityDbContext(IdentityOptions))
            {
                foreach (var (token, user) in new[]
                {
                    (TeacherToken, Teacher), (StudentAToken, StudentA), (StudentBToken, StudentB),
                    (StudentCToken, StudentC), (BlockedStudentToken, BlockedStudent),
                    (OtherStudentToken, OtherStudent), (ArchivedStudentToken, ArchivedStudent)
                })
                {
                    identity.Accounts.Add(new UserAccount(user, $"{user:N}@example.invalid"));
                    // Created a minute ago: the session counts as recently active, so the Identity
                    // inactivity timeout does not reject it before the ACC-06 checks run
                    identity.Sessions.Add(new Session(Guid.NewGuid(), user,
                        SHA256.HashData(Encoding.UTF8.GetBytes(token)), Guid.NewGuid(),
                        AuthLevel.Active, now.AddMinutes(-1), now.AddHours(1)));
                }
                await identity.SaveChangesAsync();
            }

            await using var db = GroupsDb();
            db.Groups.AddRange(
                NewGroup(GroupA, CourseA, "Group A"),
                NewGroup(GroupB, CourseA, "Group B"),
                NewGroup(OtherCourseGroup, CourseB, "Course B group"),
                NewGroup(ArchivedCourseGroup, ArchivedCourse, "Archived course group"));
            db.GroupMembers.AddRange(
                NewMember(GroupA, StudentA), NewMember(GroupA, BlockedStudent), NewMember(GroupB, StudentB),
                NewMember(OtherCourseGroup, OtherStudent), NewMember(ArchivedCourseGroup, ArchivedStudent));
            await db.SaveChangesAsync();

            db.MaterialAudiences.AddRange(
                Audience(CourseA, MaterialType.Attachment, AttachmentA, GroupA),
                Audience(CourseA, MaterialType.Attachment, AttachmentB, GroupB),
                Audience(CourseA, MaterialType.Attachment, CourseWideAttachment),
                Audience(CourseA, MaterialType.Assignment, CourseWideAssignment),
                Audience(CourseB, MaterialType.Attachment, OtherCourseAttachment, OtherCourseGroup),
                Audience(ArchivedCourse, MaterialType.Attachment, ArchivedCourseAttachment, ArchivedCourseGroup));
            await db.SaveChangesAsync();
        }

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(accountId == BlockedStudent ? AccountStatus.Blocked : AccountStatus.Active);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default)
        {
            if (FailMembershipLookups)
                return Task.FromException<CourseMembership?>(new TimeoutException(OutageMessage));

            return Task.FromResult(_roles.TryGetValue((accountId, courseId), out var role)
                ? new CourseMembership(courseId, role, Active: true, CanReview: false)
                : null);
        }

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(
                courseId == ArchivedCourse ? CourseState.Archived
                : courseId == CourseA || courseId == CourseB ? CourseState.Active
                : null);

        // Without a group the material is course-wide
        private MaterialAudience Audience(Guid course, MaterialType type, Guid material, Guid? group = null)
        {
            var audience = new MaterialAudience
            {
                CourseId = course, MaterialType = type, MaterialId = material, CreatedBy = Teacher,
                Visibility = group is null ? MaterialVisibility.CourseWide : MaterialVisibility.RestrictedToGroups
            };
            if (group is { } allowed)
                audience.GroupAccess.Add(new GroupMaterialAccess { GroupId = allowed, CreatedBy = Teacher });
            return audience;
        }

        private Group NewGroup(Guid id, Guid course, string name) => new()
        {
            Id = id, CourseId = course, Name = name, CreatedBy = Teacher, Status = GroupStatus.Active
        };

        private GroupMember NewMember(Guid group, Guid user) => new() { GroupId = group, UserId = user, CreatedBy = Teacher };
    }
}
