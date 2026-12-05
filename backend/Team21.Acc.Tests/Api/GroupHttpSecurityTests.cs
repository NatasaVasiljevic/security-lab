using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Audit.Composition;
using CentralAudit = Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Dtos;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Tests.Groups;
using AccountStatus = Team21.Acc.Core.Groups.Visibility.AccountStatus;
using CourseRole = Team21.Acc.Core.Groups.Visibility.CourseRole;

namespace Team21.Acc.Tests.Api;

/// <summary>
/// ACC-06 security through real HTTP requests (M2-08): the real Program host with its session,
/// CSRF and Access middleware, the real ACC-06 endpoints, services and EF readers.
/// <para>
/// Real: HTTP pipeline, SessionManager over the Identity store, CsrfProtectionMiddleware, Access
/// policies, GroupService, MaterialVisibilityService, GroupMembershipReader, MaterialAccessRuleReader.
/// Database: the groups schema runs on SQLite in memory (mutations need a real transaction), and in the
/// PostgreSql fixture on a disposable PostgreSQL database built by the real Groups and Audit migrations.
/// Test doubles: account status, course membership and course state readers (ACC-02/IDN/ACC-01
/// inputs), and IAuditTrail (local denial records; not central AUD storage).
/// Successful mutations (BL-SH-01): in the PostgreSql fixture the real TransactionalGroupAudit from the
/// host's DI with the real central PostgreSQL writer, Groups and Audit in the same database; in the
/// SQLite fixture an explicit IGroupMutationAudit double. The Identity store stays EF in memory and
/// ACC-02 membership stays a double, so this is not a fully integrated Identity/Membership test.
/// Authorization is never replaced: every decision comes from the real Access policies and services.
/// </para>
/// <para>
/// Material tests prove which material references the ACC-06 endpoints show; they do not prove that
/// the content of ASN assignments or LAB/AUT attachments is protected (their owners serve it, M2-04).
/// </para>
/// </summary>
[TestFixture(false)]
[TestFixture(true, Category = "PostgreSql")]
public class GroupHttpSecurityTests(bool postgres)
{
    private GroupWorld _world = null!;
    private DisposableGroupsDatabases? _databases;
    private SqliteGroupsDatabase? _sqlite;
    private GroupHostFactory _factory = null!;
    private HttpClient _client = null!;
    private HttpClient _noCsrf = null!;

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
            // Groups and Audit share the database: the central writer joins the mutation's transaction
            if (postgres)
                await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(CentralGroupAudit.ConnectionStringOf(groupOptions));
            _world = new GroupWorld(groupOptions, postgres);
            await _world.SeedAsync();
            _factory = new GroupHostFactory(_world);
            var options = new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://localhost") };
            _client = _factory.CreateCsrfClient(options);
            _noCsrf = _factory.CreateClient(options);
        }
        catch
        {
            // NUnit skips TearDown when SetUp fails, so the database created above is dropped here
            await TearDown();
            throw;
        }
    }

    // Host and its connections first, then the databases this test created
    [TearDown]
    public async Task TearDown()
    {
        _client?.Dispose();
        _noCsrf?.Dispose();
        _factory?.Dispose();
        (_client, _noCsrf, _factory) = (null!, null!, null!);
        if (_databases is not null)
        {
            await _databases.DisposeAsync();
            _databases = null;
        }
        _sqlite?.Dispose();
        _sqlite = null;
    }

    // H01. ACC-06 positive, SEC-01, SEC-03. Valid session and CSRF: the teacher creates a group, adds and
    // removes a member. A spoofed actor header never replaces the session user as CreatedBy/DeletedBy.
    [Test]
    public async Task Teacher_ManagesGroupAndMembers_WithSessionAndCsrf()
    {
        var created = await SendAsync(HttpMethod.Post, GroupsPath(_world.CourseA), GroupWorld.TeacherToken,
            new { name = "HTTP group" }, spoofAs: _world.OtherTeacher);
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var group = (await created.Content.ReadFromJsonAsync<GroupDto>())!;

        var added = await SendAsync(HttpMethod.Post, MembersPath(_world.CourseA, group.Id), GroupWorld.TeacherToken,
            new { userId = _world.StudentC }, spoofAs: _world.OtherTeacher);
        Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var listed = await SendAsync(HttpMethod.Get, MembersPath(_world.CourseA, group.Id), GroupWorld.TeacherToken);
        Assert.That(await listed.Content.ReadAsStringAsync(), Does.Contain(_world.StudentC.ToString()));

        var removed = await SendAsync(HttpMethod.Delete, $"{MembersPath(_world.CourseA, group.Id)}/{_world.StudentC}",
            GroupWorld.TeacherToken, spoofAs: _world.OtherTeacher);
        Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        await using var db = _world.GroupsDb();
        var savedGroup = await db.Groups.SingleAsync(g => g.Id == group.Id);
        var row = await db.GroupMembers.IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
            .SingleAsync(m => m.GroupId == group.Id);
        Assert.Multiple(() =>
        {
            Assert.That(savedGroup.CreatedBy, Is.EqualTo(_world.Teacher));
            Assert.That(row.CreatedBy, Is.EqualTo(_world.Teacher));
            Assert.That(row.IsDeleted, Is.True, "removal is a soft delete, the history row stays");
            Assert.That(row.DeletedBy, Is.EqualTo(_world.Teacher));
        });
        // BL-SH-01: exactly one central Audit record per committed mutation, with the session user as
        // actor and the member's account; the logging trail no longer records successes
        Assert.That(await _world.MutationAuditAsync(), Is.EquivalentTo(new[]
        {
            new GroupMutationRecord(RecordingGroupMutationAudit.GroupCreated, _world.Teacher, _world.CourseA, group.Id, null),
            new GroupMutationRecord(RecordingGroupMutationAudit.MemberAdded, _world.Teacher, _world.CourseA, group.Id, _world.StudentC),
            new GroupMutationRecord(RecordingGroupMutationAudit.MemberRemoved, _world.Teacher, _world.CourseA, group.Id, _world.StudentC)
        }));
        Assert.That(_world.Audit.Snapshot(), Is.Empty);
        Assert.That(_world.Denials.Records, Is.Empty, "successful changes record no denial");
    }

    // H02. ACC-06, SEC-01 (server side authorization). A student, a teacher of another course, an
    // outsider and an assistant of the course, also one with the delegated review right (L4), each with
    // a valid session, CSRF token and a spoofed teacher header, change nothing.
    [TestCase(GroupWorld.StudentAToken)]
    [TestCase(GroupWorld.OtherTeacherToken)]
    [TestCase(GroupWorld.OutsiderToken)]
    [TestCase(GroupWorld.AssistantToken)]
    [TestCase(GroupWorld.ReviewingAssistantToken)]
    public async Task NonTeacher_CannotCreateGroupOrChangeMembers(string token)
    {
        var before = await _world.SnapshotAsync();

        var responses = new[]
        {
            await SendAsync(HttpMethod.Post, GroupsPath(_world.CourseA), token, new { name = "Hijacked" }, spoofAs: _world.Teacher),
            await SendAsync(HttpMethod.Post, MembersPath(_world.CourseA, _world.GroupA), token,
                new { userId = _world.StudentC }, spoofAs: _world.Teacher),
            await SendAsync(HttpMethod.Delete, $"{MembersPath(_world.CourseA, _world.GroupA)}/{_world.StudentA}", token,
                spoofAs: _world.Teacher)
        };

        foreach (var response in responses)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            await AssertSafeBodyAsync(response);
        }
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before));
        Assert.That(_world.Audit.Snapshot().Select(r => r.Outcome), Is.All.EqualTo(AuditOutcome.Denied));
        Assert.That(_world.Audit.Snapshot(), Has.Length.EqualTo(3), "every denied change of a signed-in user is audited");
        Assert.That(await _world.MutationAuditAsync(), Is.Empty, "a denial never records a successful mutation");

        // Denied Audit D9: central Access allowed these requests (active account); a student or an assistant
        // of the course is a confirmed role denial, recorded once per mutation with the verified course. A teacher
        // of another course or an outsider has no membership here, which is not yet proof (BL-M1-04).
        var confirmed = token is GroupWorld.StudentAToken or GroupWorld.AssistantToken or GroupWorld.ReviewingAssistantToken;
        Assert.That(_world.Denials.Records, Is.EqualTo(confirmed
            ? new[]
            {
                new GroupDenialRecord(GroupDenialAction.Create, _world.CourseA),
                new GroupDenialRecord(GroupDenialAction.AddMember, _world.CourseA),
                new GroupDenialRecord(GroupDenialAction.RemoveMember, _world.CourseA)
            }
            : Array.Empty<GroupDenialRecord>()));
        Assert.That(_world.Denials.Records.Select(r => r.VerifiedCourseId), Has.None.EqualTo(_world.GroupA), "the course, never the group");
    }

    // H03. SEC-01 (IDOR, cross-course). The teacher of course A reaches course B's group neither through
    // course A's path nor through course B's path.
    [Test]
    public async Task Teacher_CannotChangeGroupOfAnotherCourse()
    {
        var before = await _world.SnapshotAsync();

        var throughOwnCourse = await SendAsync(HttpMethod.Post, MembersPath(_world.CourseA, _world.OtherGroup),
            GroupWorld.TeacherToken, new { userId = _world.StudentC });
        var throughForeignCourse = await SendAsync(HttpMethod.Post, MembersPath(_world.CourseB, _world.OtherGroup),
            GroupWorld.TeacherToken, new { userId = _world.StudentC });
        var removeForeign = await SendAsync(HttpMethod.Delete,
            $"{MembersPath(_world.CourseA, _world.OtherGroup)}/{_world.OtherStudent}", GroupWorld.TeacherToken);
        var readForeign = await SendAsync(HttpMethod.Get, MembersPath(_world.CourseB, _world.OtherGroup), GroupWorld.TeacherToken);

        foreach (var response in new[] { throughOwnCourse, throughForeignCourse, removeForeign, readForeign })
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            await AssertSafeBodyAsync(response);
        }
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before));
    }

    // H04. SEC-01 (IDOR, cross-group). Removing StudentB through group A's path does not touch StudentB's
    // membership in group B.
    [Test]
    public async Task Teacher_CannotRemoveMemberOfAnotherGroupThroughWrongGroupPath()
    {
        var before = await _world.SnapshotAsync();

        var response = await SendAsync(HttpMethod.Delete,
            $"{MembersPath(_world.CourseA, _world.GroupA)}/{_world.StudentB}", GroupWorld.TeacherToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        await AssertSafeBodyAsync(response);
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before));
    }

    // H05. SEC-03. Missing, forged and other-session CSRF tokens are refused before any change.
    [TestCase("missing")]
    [TestCase("forged")]
    [TestCase("other-session")]
    public async Task Mutation_WithoutValidCsrfToken_ChangesNothing(string csrf)
    {
        var before = await _world.SnapshotAsync();
        var studentPair = csrf == "other-session" ? await CsrfPair.FetchAsync(_noCsrf, GroupWorld.StudentAToken) : null;

        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, GroupsPath(_world.CourseA), new { name = "CSRF group" }),
            (HttpMethod.Post, MembersPath(_world.CourseA, _world.GroupA), new { userId = _world.StudentC }),
            (HttpMethod.Delete, $"{MembersPath(_world.CourseA, _world.GroupA)}/{_world.StudentA}", null)
        })
        {
            using var request = Request(method, path, GroupWorld.TeacherToken, body);
            if (csrf == "forged")
                request.Headers.Add(CsrfToken.HeaderName, "forged-token");
            // A valid pair, but issued for the student's session, sent with the teacher's session
            studentPair?.ApplyTo(request.Headers);

            using var response = await _noCsrf.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), $"{method} {path}");
            await AssertSafeBodyAsync(response);
        }
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before));
        Assert.That(_world.Audit.Snapshot(), Is.Empty, "the request never reached the service");
        Assert.That(await _world.MutationAuditAsync(), Is.Empty);
        Assert.That(_world.Denials.Records, Is.Empty, "a CSRF refusal is no service denial");
    }

    // H06. ACC-06. Adding an existing active member answers 409 and keeps exactly one active row.
    [Test]
    public async Task DuplicateMembership_ReturnsConflict()
    {
        var before = await _world.SnapshotAsync();

        var response = await SendAsync(HttpMethod.Post, MembersPath(_world.CourseA, _world.GroupA),
            GroupWorld.TeacherToken, new { userId = _world.StudentA });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await AssertSafeBodyAsync(response);
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before));
        Assert.That(await _world.MutationAuditAsync(), Is.Empty, "a duplicate records no successful mutation");
    }

    // H07. ACC-06, ACC-01 (archived course keeps history, no new changes). Archived course and archived
    // group reject every change and leave the data as it was.
    [Test]
    public async Task ArchivedCourseAndGroup_RejectChanges()
    {
        var before = await _world.SnapshotAsync();

        var responses = new[]
        {
            await SendAsync(HttpMethod.Post, GroupsPath(_world.ArchivedCourse), GroupWorld.TeacherToken, new { name = "Late group" }),
            await SendAsync(HttpMethod.Post, MembersPath(_world.ArchivedCourse, _world.GroupInArchivedCourse),
                GroupWorld.TeacherToken, new { userId = _world.StudentC }),
            await SendAsync(HttpMethod.Post, MembersPath(_world.CourseA, _world.ArchivedGroup),
                GroupWorld.TeacherToken, new { userId = _world.StudentC }),
            await SendAsync(HttpMethod.Delete, $"{MembersPath(_world.CourseA, _world.ArchivedGroup)}/{_world.StudentA}",
                GroupWorld.TeacherToken)
        };

        foreach (var response in responses)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            await AssertSafeBodyAsync(response);
        }
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before));
    }

    // H08. ACC-06: members of one group do not see the closed materials of another. Both the list and
    // the direct reference are filtered on the server.
    [Test]
    public async Task GroupBStudent_CannotListOrOpenGroupARestrictedMaterial()
    {
        var listB = await SendAsync(HttpMethod.Get, MaterialsPath, GroupWorld.StudentBToken);
        var openB = await SendAsync(HttpMethod.Get, MaterialPath(_world.MaterialA), GroupWorld.StudentBToken, spoofAs: _world.StudentA);
        var listA = await SendAsync(HttpMethod.Get, MaterialsPath, GroupWorld.StudentAToken);

        Assert.That(listB.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var bodyB = await listB.Content.ReadAsStringAsync();
        Assert.That(bodyB, Does.Contain(_world.MaterialB.ToString()));
        Assert.That(bodyB, Does.Not.Contain(_world.MaterialA.ToString()));
        Assert.That(openB.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        await AssertSafeBodyAsync(openB);
        var bodyA = await listA.Content.ReadAsStringAsync();
        Assert.That(bodyA, Does.Contain(_world.MaterialA.ToString()).And.Not.Contain(_world.MaterialB.ToString()));
    }

    // H09. ACC-06, 2.1. Removing the membership revokes the restricted material on the next request;
    // the membership row stays as history.
    [Test]
    public async Task RemovingMembership_RevokesAccessOnNextRequest()
    {
        var before = await SendAsync(HttpMethod.Get, MaterialPath(_world.MaterialA), GroupWorld.StudentAToken);
        Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK), "precondition: the member sees the material");

        var removed = await SendAsync(HttpMethod.Delete,
            $"{MembersPath(_world.CourseA, _world.GroupA)}/{_world.StudentA}", GroupWorld.TeacherToken);
        Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var open = await SendAsync(HttpMethod.Get, MaterialPath(_world.MaterialA), GroupWorld.StudentAToken);
        var list = await SendAsync(HttpMethod.Get, MaterialsPath, GroupWorld.StudentAToken);

        Assert.That(open.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await list.Content.ReadAsStringAsync(), Does.Not.Contain(_world.MaterialA.ToString()));
        await using var db = _world.GroupsDb();
        Assert.That(await db.GroupMembers.IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
            .CountAsync(m => m.GroupId == _world.GroupA && m.UserId == _world.StudentA && m.IsDeleted), Is.EqualTo(1));
    }

    // H10 (L4). ACC-06, ACC-07 (delegated review). The review right lets an assistant see restricted
    // material references for review, but never manage groups; an assistant without it sees neither.
    [Test]
    public async Task ReviewingAssistant_KeepsReviewVisibilityButCannotManageGroups()
    {
        var reviewerSeesMaterial = await SendAsync(HttpMethod.Get, MaterialPath(_world.MaterialA), GroupWorld.ReviewingAssistantToken);
        var assistantSeesMaterial = await SendAsync(HttpMethod.Get, MaterialPath(_world.MaterialA), GroupWorld.AssistantToken);
        var reviewerReadsGroups = await SendAsync(HttpMethod.Get, GroupsPath(_world.CourseA), GroupWorld.ReviewingAssistantToken);
        var reviewerReadsMembers = await SendAsync(HttpMethod.Get, MembersPath(_world.CourseA, _world.GroupA), GroupWorld.ReviewingAssistantToken);

        Assert.That(reviewerSeesMaterial.StatusCode, Is.EqualTo(HttpStatusCode.OK), "legitimate review visibility stays");
        Assert.That(assistantSeesMaterial.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(reviewerReadsGroups.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "group management is teacher only");
        Assert.That(reviewerReadsMembers.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        foreach (var denied in new[] { assistantSeesMaterial, reviewerReadsGroups, reviewerReadsMembers })
            await AssertSafeBodyAsync(denied);
    }

    // H11. BL-M2-01, elimination criterion E2. A technical failure inside GroupService (the target
    // student's account status lookup, which only GroupService makes), after the real session, CSRF and
    // Access checks passed, is a controlled 503 ProblemDetails: fixed message, no internals, no change,
    // no success and no denial audit.
    [Test]
    public async Task GroupServiceDependencyFailure_Returns503WithoutChange()
    {
        var before = await _world.SnapshotAsync();

        var response = await SendAsync(HttpMethod.Post, MembersPath(_world.CourseA, _world.GroupA),
            GroupWorld.TeacherToken, new { userId = _world.UnreadableStudent });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        var body = await response.Content.ReadAsStringAsync();
        using (var problem = JsonDocument.Parse(body))
        {
            Assert.That(problem.RootElement.GetProperty("status").GetInt32(), Is.EqualTo(503));
            Assert.That(problem.RootElement.GetProperty("detail").GetString(),
                Is.EqualTo("Group management is temporarily unavailable."));
        }
        Assert.That(body, Does.Not.Contain(GroupWorld.ReaderFailureDetail));
        await AssertSafeBodyAsync(response);
        Assert.That(_world.FailedStatusReads, Is.EqualTo(1), "the request reached the failing lookup inside GroupService");
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before));
        Assert.That(_world.Audit.Snapshot(), Is.Empty, "neither a success nor a denial is recorded");
        Assert.That(await _world.MutationAuditAsync(), Is.Empty);
    }

    public enum Mutation
    {
        Create,
        Add,
        Remove
    }

    // H12. BL-SH-01, AUD producer obligation 1. When the central Audit does not confirm the record, the
    // mutation is not committed: 503 with the adapter's fixed message, no change, no Audit row. In the
    // PostgreSql fixture the real central writer first inserts the row in the same transaction and then
    // reports Unavailable, so the test also proves that the inserted Audit row is rolled back with the
    // group change. In the SQLite fixture the Audit double answers Unavailable.
    [TestCase(Mutation.Create)]
    [TestCase(Mutation.Add)]
    [TestCase(Mutation.Remove)]
    public async Task AuditNotConfirmed_Returns503AndCommitsNothing(Mutation mutation)
    {
        var before = await _world.SnapshotAsync();
        var writer = new UnconfirmedGroupAuditWriter();
        _world.Mutations.Answer = () => Error.Unavailable("Group change could not be recorded.");
        using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<CentralAudit.ITransactionalAuditWriter>(writer))));
        using var client = failing.CreateCsrfClient(
            new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://localhost") });

        using var request = mutation switch
        {
            Mutation.Create => Request(HttpMethod.Post, GroupsPath(_world.CourseA), GroupWorld.TeacherToken, new { name = "Unaudited" }),
            Mutation.Add => Request(HttpMethod.Post, MembersPath(_world.CourseA, _world.GroupA), GroupWorld.TeacherToken,
                new { userId = _world.StudentC }),
            _ => Request(HttpMethod.Delete, $"{MembersPath(_world.CourseA, _world.GroupA)}/{_world.StudentA}", GroupWorld.TeacherToken)
        };
        using var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        using (var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            Assert.That(problem.RootElement.GetProperty("detail").GetString(), Is.EqualTo("Group change could not be recorded."));
        await AssertSafeBodyAsync(response);
        Assert.That(await _world.SnapshotAsync(), Is.EqualTo(before), "the group change was not committed");
        Assert.That(await _world.MutationAuditAsync(), Is.Empty, "no Audit row survives");
        if (postgres)
            Assert.That(writer.Inserted, Is.EqualTo(1), "the real writer inserted the row before reporting the failure");
        Assert.That(_world.Audit.Snapshot(), Is.Empty);
    }

    // H13. BL-SH-01, commit uncertainty, one request each. (a) The commit fails before the COMMIT reaches
    // the database: nothing is persisted, no Audit row. (b) The COMMIT really happens and only its
    // acknowledgement is lost: group change and Audit row are both persisted exactly once. Either way the
    // service cannot know the outcome, answers 503 "could not be confirmed" (the message the frontend
    // reconciles on) and does not retry. Checked through a fresh connection; in the PostgreSql fixture
    // with the real central adapter and writer.
    [TestCase(false)]
    [TestCase(true)]
    public async Task CommitOutcomeUnknown_Returns503UnconfirmedWithoutRetry(bool committed)
    {
        var commit = new CommitFault(committed);
        using var faulty = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Scoped<IGroupsDbContext>(_ => _world.GroupsDb(commit)))));
        using var client = faulty.CreateCsrfClient(
            new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://localhost") });

        using var request = Request(HttpMethod.Post, MembersPath(_world.CourseA, _world.GroupA), GroupWorld.TeacherToken,
            new { userId = _world.StudentC });
        using var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        using (var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            Assert.That(problem.RootElement.GetProperty("detail").GetString(), Is.EqualTo("The group change could not be confirmed."));
        await AssertSafeBodyAsync(response);
        Assert.That(commit.Attempts, Is.EqualTo(1), "one commit attempt, no retry");

        await using var db = _world.GroupsDb();
        var rows = await db.GroupMembers.CountAsync(m => m.GroupId == _world.GroupA && m.UserId == _world.StudentC);
        var audit = await _world.MutationAuditAsync();
        if (committed)
        {
            Assert.That(rows, Is.EqualTo(1), "the commit had happened, exactly once");
            Assert.That(audit, Is.EqualTo(new[]
            {
                new GroupMutationRecord(RecordingGroupMutationAudit.MemberAdded, _world.Teacher, _world.CourseA, _world.GroupA, _world.StudentC)
            }));
        }
        else
        {
            Assert.That(rows, Is.Zero, "the COMMIT never reached the database");
            if (postgres)
                Assert.That(audit, Is.Empty, "the Audit row was not committed either");
        }
    }

    // SEC-05, OPS-07: an error body names no other resource and carries no internals
    private async Task AssertSafeBodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        foreach (var value in new[]
        {
            "Exception", "   at ", "Npgsql", "Password", "Host=", "StackTrace",
            "Group A", "Group B", "Other group", "Archived group",
            _world.CourseB.ToString(), _world.OtherGroup.ToString(), _world.GroupB.ToString(),
            _world.MaterialA.ToString(), _world.MaterialB.ToString(), _world.OtherStudent.ToString()
        })
            Assert.That(body, Does.Not.Contain(value), $"{(int)response.StatusCode} body leaks \"{value}\"");

        if (body.Length > 0 && response.Content.Headers.ContentType?.MediaType?.Contains("json") == true)
            Assert.DoesNotThrow(() => JsonDocument.Parse(body).Dispose());
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string token, object? body = null, Guid? spoofAs = null)
    {
        using var request = Request(method, path, token, body);
        if (spoofAs is { } spoofed)
        {
            request.Headers.Add("X-Test-User", spoofed.ToString());
            request.Headers.Add("X-User-Id", spoofed.ToString());
        }

        var response = await _client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private static string GroupsPath(Guid course) => $"/api/courses/{course}/groups";
    private static string MembersPath(Guid course, Guid group) => $"/api/courses/{course}/groups/{group}/members";
    private string MaterialsPath => $"/api/courses/{_world.CourseA}/materials";
    private static string MaterialPath(Guid material) => $"/api/materials/assignment/{material}";

    private sealed class GroupHostFactory(GroupWorld world) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Outside Development: no startup migrations, no demo seed, no header actor
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                // Stores and external inputs only; middleware, Access and Team 21 services stay real
                services.Replace(ServiceDescriptor.Scoped<PlatformIdentityDbContext>(
                    _ => new PlatformIdentityDbContext(world.IdentityOptions)));
                services.Replace(ServiceDescriptor.Scoped<IGroupsDbContext>(_ => world.GroupsDb()));
                services.Replace(ServiceDescriptor.Singleton<IAccountStatusReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseMembershipReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseStateReader>(world));
                services.Replace(ServiceDescriptor.Singleton<IAuditTrail>(world.Audit));
                // The real central adapter needs PostgreSQL; the SQLite fixture gets an explicit double
                if (!world.Postgres)
                    services.Replace(ServiceDescriptor.Singleton<IGroupMutationAudit>(world.Mutations));
                // Denied Audit D9: confirmed role denials go to a double in both fixtures; the real central
                // adapter (Acc06DenialAudit) and its writer are covered by Member 1's adapter tests
                services.Replace(ServiceDescriptor.Scoped<IGroupDenialAudit>(_ => world.Denials));
            });
        }
    }

    private sealed class SyntheticDbException(string message) : DbException(message);

    /// <summary>Fails the commit before it starts, or after it completed (lost acknowledgement).</summary>
    private sealed class CommitFault(bool afterCommit) : DbTransactionInterceptor
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _attempts);
            return afterCommit
                ? ValueTask.FromResult(result)
                : ValueTask.FromException<InterceptionResult>(new TimeoutException("synthetic: commit did not start"));
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            afterCommit ? Task.FromException(new TimeoutException("synthetic: commit not acknowledged")) : Task.CompletedTask;
    }

    /// <summary>The real central writer, which then reports Unavailable (like M1's course audit test).</summary>
    private sealed class UnconfirmedGroupAuditWriter : CentralAudit.ITransactionalAuditWriter
    {
        private readonly PostgresTransactionalAuditWriter _writer = new(TimeProvider.System);
        private int _inserted;

        public int Inserted => Volatile.Read(ref _inserted);

        public async ValueTask<CentralAudit.AuditWriteResult> WriteAsync(
            CentralAudit.AuditEventDraft draft, CentralAudit.AuditContext context, DbTransaction transaction,
            CancellationToken ct = default)
        {
            var result = await _writer.WriteAsync(draft, context, transaction, ct);
            if (result.IsRecorded)
                Interlocked.Increment(ref _inserted);
            return CentralAudit.AuditWriteResult.Unavailable();
        }
    }

    /// <summary>Thread safe: the host may run requests in parallel.</summary>
    private sealed class RecordingAuditTrail : IAuditTrail
    {
        private readonly List<(string Action, Guid ResourceId, AuditOutcome Outcome)> _records = [];
        private readonly Lock _gate = new();

        public (string Action, Guid ResourceId, AuditOutcome Outcome)[] Snapshot()
        {
            lock (_gate)
                return [.. _records];
        }

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default)
        {
            lock (_gate)
                _records.Add((action, resourceId, outcome));
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Courses A (active), B (active) and an archived course. Group A has StudentA, group B has
    /// StudentB, the archived group in course A has StudentA, course B's group has OtherStudent.
    /// Material A is restricted to group A, material B to group B. StudentC is enrolled in course A
    /// and in no group. The outsider has a valid session and no course membership.
    /// </summary>
    private sealed class GroupWorld(DbContextOptions<GroupsDbContext> groupOptions, bool postgres)
        : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader
    {
        public const string TeacherToken = "synthetic-m2-08-teacher";
        public const string OtherTeacherToken = "synthetic-m2-08-other-teacher";
        public const string StudentAToken = "synthetic-m2-08-student-a";
        public const string StudentBToken = "synthetic-m2-08-student-b";
        public const string OutsiderToken = "synthetic-m2-08-outsider";
        public const string AssistantToken = "synthetic-l4-assistant";
        public const string ReviewingAssistantToken = "synthetic-l4-reviewing-assistant";
        public const string ReaderFailureDetail = "Host=identity.internal;Password=synthetic-bl-m2-01";

        private int _failedStatusReads;

        private readonly Dictionary<(Guid, Guid), CourseRole> _roles = new();
        private readonly HashSet<Guid> _reviewers = [];

        public Guid Teacher { get; } = Guid.NewGuid();
        public Guid OtherTeacher { get; } = Guid.NewGuid();
        public Guid StudentA { get; } = Guid.NewGuid();
        public Guid StudentB { get; } = Guid.NewGuid();
        public Guid StudentC { get; } = Guid.NewGuid();
        // Enrolled in course A, but its account status cannot be read (a failing IDN dependency)
        public Guid UnreadableStudent { get; } = Guid.NewGuid();
        public int FailedStatusReads => Volatile.Read(ref _failedStatusReads);
        public Guid OtherStudent { get; } = Guid.NewGuid();
        public Guid Outsider { get; } = Guid.NewGuid();
        public Guid Assistant { get; } = Guid.NewGuid();
        public Guid ReviewingAssistant { get; } = Guid.NewGuid();
        public Guid CourseA { get; } = Guid.NewGuid();
        public Guid CourseB { get; } = Guid.NewGuid();
        public Guid ArchivedCourse { get; } = Guid.NewGuid();
        public Guid GroupA { get; } = Guid.NewGuid();
        public Guid GroupB { get; } = Guid.NewGuid();
        public Guid ArchivedGroup { get; } = Guid.NewGuid();
        public Guid OtherGroup { get; } = Guid.NewGuid();
        public Guid GroupInArchivedCourse { get; } = Guid.NewGuid();
        public Guid MaterialA { get; } = Guid.NewGuid();
        public Guid MaterialB { get; } = Guid.NewGuid();
        public RecordingAuditTrail Audit { get; } = new();
        public RecordingGroupMutationAudit Mutations { get; } = new();
        public RecordingGroupDenialAudit Denials { get; } = new();
        public bool Postgres => postgres;

        /// <summary>Successful mutation Audit: central PostgreSQL rows (all Success) or the double's records.</summary>
        public async Task<GroupMutationRecord[]> MutationAuditAsync()
        {
            if (!postgres)
                return Mutations.Records;

            var rows = new List<(GroupMutationRecord Record, string Outcome)>();
            foreach (var course in new[] { CourseA, CourseB, ArchivedCourse })
                rows.AddRange(await CentralGroupAudit.ReadAsync(CentralGroupAudit.ConnectionStringOf(groupOptions), course));
            Assert.That(rows.Select(r => r.Outcome), Is.All.EqualTo("Success"));
            return [.. rows.Select(r => r.Record)];
        }

        public DbContextOptions<PlatformIdentityDbContext> IdentityOptions { get; } =
            new DbContextOptionsBuilder<PlatformIdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        public GroupsDbContext GroupsDb() => new(groupOptions);

        public GroupsDbContext GroupsDb(IInterceptor interceptor) =>
            new(new DbContextOptionsBuilder<GroupsDbContext>(groupOptions).AddInterceptors(interceptor).Options);

        public async Task SeedAsync()
        {
            foreach (var (user, course, role) in new[]
            {
                (Teacher, CourseA, CourseRole.Teacher), (Teacher, ArchivedCourse, CourseRole.Teacher),
                (OtherTeacher, CourseB, CourseRole.Teacher),
                (StudentA, CourseA, CourseRole.Student), (StudentB, CourseA, CourseRole.Student),
                (StudentC, CourseA, CourseRole.Student), (StudentC, ArchivedCourse, CourseRole.Student),
                (UnreadableStudent, CourseA, CourseRole.Student),
                (OtherStudent, CourseB, CourseRole.Student),
                (Assistant, CourseA, CourseRole.Assistant), (ReviewingAssistant, CourseA, CourseRole.Assistant)
            })
                _roles[(user, course)] = role;
            _reviewers.Add(ReviewingAssistant);

            var now = DateTimeOffset.UtcNow;
            await using (var identity = new PlatformIdentityDbContext(IdentityOptions))
            {
                foreach (var (token, user) in new[]
                {
                    (TeacherToken, Teacher), (OtherTeacherToken, OtherTeacher), (StudentAToken, StudentA),
                    (StudentBToken, StudentB), (OutsiderToken, Outsider),
                    (AssistantToken, Assistant), (ReviewingAssistantToken, ReviewingAssistant)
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
                NewGroup(ArchivedGroup, CourseA, "Archived group", archived: true),
                NewGroup(OtherGroup, CourseB, "Other group"),
                NewGroup(GroupInArchivedCourse, ArchivedCourse, "Group in archived course"));
            db.GroupMembers.AddRange(
                NewMember(GroupA, StudentA), NewMember(GroupB, StudentB),
                NewMember(ArchivedGroup, StudentA), NewMember(OtherGroup, OtherStudent));
            await db.SaveChangesAsync();

            foreach (var (material, group) in new[] { (MaterialA, GroupA), (MaterialB, GroupB) })
            {
                var audience = new MaterialAudience
                {
                    CourseId = CourseA, MaterialType = MaterialType.Assignment, MaterialId = material,
                    Visibility = MaterialVisibility.RestrictedToGroups, CreatedBy = Teacher
                };
                audience.GroupAccess.Add(new GroupMaterialAccess { GroupId = group, CreatedBy = Teacher });
                db.MaterialAudiences.Add(audience);
            }
            await db.SaveChangesAsync();
        }

        /// <summary>Every group and membership row, deleted ones included, with its history fields.</summary>
        public async Task<string[]> SnapshotAsync()
        {
            await using var db = GroupsDb();
            var groups = await db.Groups.IgnoreQueryFilters().AsNoTracking()
                .Select(g => $"G {g.Id} {g.CourseId} {g.Name} {g.Status} {g.IsDeleted} {g.UpdatedAt}").ToListAsync();
            var members = await db.GroupMembers.IgnoreQueryFilters().AsNoTracking()
                .Select(m => $"M {m.Id} {m.GroupId} {m.UserId} {m.IsDeleted} {m.DeletedBy} {m.UpdatedAt}").ToListAsync();
            return [.. groups.Concat(members).Order(StringComparer.Ordinal)];
        }

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default)
        {
            if (accountId != UnreadableStudent)
                return Task.FromResult(AccountStatus.Active);

            Interlocked.Increment(ref _failedStatusReads);
            return Task.FromException<AccountStatus>(new SyntheticDbException(ReaderFailureDetail));
        }

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Task.FromResult(_roles.TryGetValue((accountId, courseId), out var role)
                ? new CourseMembership(courseId, role, Active: true, CanReview: _reviewers.Contains(accountId))
                : null);

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(
                courseId == ArchivedCourse ? CourseState.Archived
                : courseId == CourseA || courseId == CourseB ? CourseState.Active
                : null);

        private Group NewGroup(Guid id, Guid course, string name, bool archived = false) => new()
        {
            Id = id, CourseId = course, Name = name, CreatedBy = Teacher,
            Status = archived ? GroupStatus.Archived : GroupStatus.Active,
            ArchivedAt = archived ? DateTime.UtcNow : null,
            ArchivedBy = archived ? Teacher : null
        };

        private GroupMember NewMember(Guid group, Guid user) => new() { GroupId = group, UserId = user, CreatedBy = Teacher };
    }
}
