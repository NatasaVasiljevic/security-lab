using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// M2-04-FINAL. The boundary between ACC-06 and the owner of attachment content (AUT-05, AUT-10).
/// <para>
/// ACC-06 decides whether a caller may see an attachment <b>reference</b>. The file content belongs to
/// the attachment module, which has no assigned team. As the teaching assistant confirmed, that
/// dependency is a double until its owner delivers it: <see cref="TestOnlyAttachmentContentProvider"/>
/// exists only in this test project and shows the contract the real owner must keep: ask
/// <see cref="IMaterialVisibilityService.CanAccessAsync"/> first and read no content when it fails.
/// It is not an AUT implementation and is never registered in the application.
/// </para>
/// <para>
/// Real: MaterialVisibilityService, MaterialAccessRuleReader and GroupMembershipReader over the groups
/// schema (EF in memory; in the PostgreSql fixture a disposable database built by the real migrations).
/// Doubles: current actor, account status (IDN), course membership (ACC-02), course state, audit sink.
/// </para>
/// </summary>
[TestFixture(false)]
[TestFixture(true, Category = "PostgreSql")]
public class AttachmentContentBoundaryTests(bool postgres)
{
    private static readonly byte[] SecretContent = "synthetic attachment bytes"u8.ToArray();

    private DisposableGroupsDatabases? _databases;
    private DbContextOptions<GroupsDbContext> _options = null!;
    private Inputs _inputs = null!;
    private TestOnlyAttachmentContentProvider _provider = null!;

    private readonly Guid _teacher = Guid.NewGuid();
    private readonly Guid _member = Guid.NewGuid();
    private readonly Guid _otherStudent = Guid.NewGuid();
    private readonly Guid _course = Guid.NewGuid();
    private readonly Guid _group = Guid.NewGuid();
    private readonly Guid _otherGroup = Guid.NewGuid();
    private readonly Guid _attachment = Guid.NewGuid();
    private readonly Guid _assignmentOnly = Guid.NewGuid();

    [SetUp]
    public async Task SetUp()
    {
        if (postgres)
        {
            if (DisposableGroupsDatabases.ServerConnectionString is not { } server)
            {
                Assert.Ignore($"Set {DisposableGroupsDatabases.ConnectionVariable} to a dedicated PostgreSQL test server.");
                return;
            }
            _databases = new DisposableGroupsDatabases(server);
            try
            {
                _options = await _databases.CreateAsync();
            }
            catch
            {
                await TearDown();
                throw;
            }
        }
        else
        {
            _options = new DbContextOptionsBuilder<GroupsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        }

        try
        {
            await SeedAsync();
        }
        catch
        {
            await TearDown();
            throw;
        }

        _inputs = new Inputs(_course);
        _inputs.Enroll(_teacher, CourseRole.Teacher);
        _inputs.Enroll(_member, CourseRole.Student);
        _inputs.Enroll(_otherStudent, CourseRole.Student);

        _provider = new TestOnlyAttachmentContentProvider(new Dictionary<Guid, byte[]>
        {
            [_attachment] = SecretContent,
            [_assignmentOnly] = SecretContent
        });
    }

    [TearDown]
    public async Task TearDown()
    {
        if (_databases is not null)
        {
            await _databases.DisposeAsync();
            _databases = null;
        }
    }

    // B01. ACC-06 positive: content is read only after ACC-06 allows the reference.
    [Test]
    public async Task AllowedGroupMember_ReceivesContent()
    {
        var result = await OpenAsAsync(_member, _attachment);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.EqualTo(SecretContent));
        Assert.That(_provider.ContentReads, Is.EqualTo(1));
    }

    // B02. ACC-06, SEC-01. A student of another group gets NotFound and the provider never reads content.
    [Test]
    public async Task StudentOfOtherGroup_ReceivesNoContent()
    {
        var result = await OpenAsAsync(_otherStudent, _attachment);

        AssertNotFoundWithoutRead(result);
        Assert.That(_inputs.Denials.Select(d => d.Reason), Is.EqualTo(new[] { DenialReason.NotInGroup }));
    }

    // B03. ACC-06. When the teacher revokes the group's access to the attachment (soft-deleted
    // GroupMaterialAccess row), the next request returns no content.
    [Test]
    public async Task RevokedGroupAccess_StopsContentOnNextRequest()
    {
        Assert.That((await OpenAsAsync(_member, _attachment)).IsSuccess, Is.True, "precondition");

        await using (var db = new GroupsDbContext(_options))
        {
            var access = await db.GroupMaterialAccesses.SingleAsync(a => a.GroupId == _group);
            access.IsDeleted = true;
            access.DeletedAt = DateTime.UtcNow;
            access.DeletedBy = _teacher;
            await db.SaveChangesAsync();
        }

        AssertNotFoundWithoutRead(await OpenAsAsync(_member, _attachment), expectedReads: 1);
    }

    // B04. ACC-05, SEC-01. A course-wide assignment with the same ID never unlocks attachment content.
    [Test]
    public async Task AssignmentReference_DoesNotUnlockAttachmentContent()
    {
        AssertNotFoundWithoutRead(await OpenAsAsync(_member, _assignmentOnly));
        Assert.That(_inputs.Denials.Select(d => d.Reason), Is.EqualTo(new[] { DenialReason.NoRule }));
    }

    // B05. ACC-06, IDN-03. A blocked account gets no content.
    [Test]
    public async Task BlockedAccount_ReceivesNoContent()
    {
        _inputs.Block(_member);

        AssertNotFoundWithoutRead(await OpenAsAsync(_member, _attachment));
        Assert.That(_inputs.Denials.Select(d => d.Reason), Is.EqualTo(new[] { DenialReason.AccountNotActive }));
    }

    // B06. Fail closed. When the course membership source fails, ACC-06 returns an explicit Internal
    // failure (not a denial and not an allow), and the provider reads no content.
    [Test]
    public async Task MembershipSourceFailure_ReadsNoContent()
    {
        _inputs.FailMembershipLookups = true;

        var result = await OpenAsAsync(_member, _attachment);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.Internal));
        Assert.That(result.Error.Message, Is.EqualTo("Material visibility is temporarily unavailable."));
        Assert.That(_provider.ContentReads, Is.Zero);
        Assert.That(_inputs.Denials, Is.Empty, "a technical failure is not recorded as a denial");
    }

    private Task<Result<byte[]>> OpenAsAsync(Guid user, Guid attachment) =>
        _provider.OpenAsync(Service(user), attachment);

    private void AssertNotFoundWithoutRead(Result<byte[]> result, int expectedReads = 0)
    {
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(result.Error.Message, Does.Not.Contain(_attachment.ToString()));
        Assert.That(_provider.ContentReads, Is.EqualTo(expectedReads), "content is never read for a denied reference");
    }

    // A fresh context per service, like one HTTP request scope
    private MaterialVisibilityService Service(Guid user)
    {
        var db = new GroupsDbContext(_options);
        return new MaterialVisibilityService(
            new FixedActor(user), new FixedCorrelation(), _inputs, _inputs, _inputs,
            new MaterialAccessRuleReader(db), new GroupMembershipReader(db), _inputs, TimeProvider.System,
            NullLogger<MaterialVisibilityService>.Instance);
    }

    private async Task SeedAsync()
    {
        await using var db = new GroupsDbContext(_options);
        db.Groups.AddRange(
            new Group { Id = _group, CourseId = _course, Name = "Allowed group", CreatedBy = _teacher },
            new Group { Id = _otherGroup, CourseId = _course, Name = "Other group", CreatedBy = _teacher });
        db.GroupMembers.AddRange(
            new GroupMember { GroupId = _group, UserId = _member, CreatedBy = _teacher },
            new GroupMember { GroupId = _otherGroup, UserId = _otherStudent, CreatedBy = _teacher });
        await db.SaveChangesAsync();

        var restricted = new MaterialAudience
        {
            CourseId = _course, MaterialType = MaterialType.Attachment, MaterialId = _attachment,
            Visibility = MaterialVisibility.RestrictedToGroups, CreatedBy = _teacher
        };
        restricted.GroupAccess.Add(new GroupMaterialAccess { GroupId = _group, CreatedBy = _teacher });
        db.MaterialAudiences.AddRange(restricted, new MaterialAudience
        {
            CourseId = _course, MaterialType = MaterialType.Assignment, MaterialId = _assignmentOnly,
            Visibility = MaterialVisibility.CourseWide, CreatedBy = _teacher
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// TEST ONLY. Stands in for the attachment owner (AUT-05/AUT-10, no assigned team). Shows the
    /// consumer contract: the ACC-06 check comes first, content is read only after it succeeds, and
    /// a denial is returned as is (NotFound), without saying whether the attachment exists.
    /// </summary>
    private sealed class TestOnlyAttachmentContentProvider(IReadOnlyDictionary<Guid, byte[]> files)
    {
        public int ContentReads { get; private set; }

        public async Task<Result<byte[]>> OpenAsync(IMaterialVisibilityService visibility, Guid attachmentId)
        {
            var allowed = await visibility.CanAccessAsync(
                new MaterialRef(MaterialType.Attachment, attachmentId), MaterialAction.Read);
            if (allowed.IsFailure)
                return allowed.Error!;

            if (!files.TryGetValue(attachmentId, out var content))
                return Error.NotFound("Material not found.");

            ContentReads++;
            return content;
        }
    }

    private sealed class FixedActor(Guid userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => true;
    }

    private sealed class FixedCorrelation : ICorrelationContext
    {
        public string CorrelationId => "m2-04-boundary";
    }

    /// <summary>Other teams' inputs for one active course, and the denial sink.</summary>
    private sealed class Inputs(Guid course)
        : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader, IVisibilityAuditWriter
    {
        private readonly Dictionary<Guid, CourseRole> _roles = new();
        private readonly HashSet<Guid> _blocked = [];

        public List<VisibilityDenial> Denials { get; } = [];
        public bool FailMembershipLookups { get; set; }

        public void Enroll(Guid user, CourseRole role) => _roles[user] = role;
        public void Block(Guid user) => _blocked.Add(user);

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(_blocked.Contains(accountId) ? AccountStatus.Blocked : AccountStatus.Active);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default)
        {
            if (FailMembershipLookups)
                return Task.FromException<CourseMembership?>(new TimeoutException("synthetic ACC-02 outage"));

            return Task.FromResult(courseId == course && _roles.TryGetValue(accountId, out var role)
                ? new CourseMembership(courseId, role, Active: true, CanReview: false)
                : null);
        }

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(courseId == course ? CourseState.Active : null);

        public Task WriteDenialAsync(VisibilityDenial denial, CancellationToken ct = default)
        {
            Denials.Add(denial);
            return Task.CompletedTask;
        }
    }
}
