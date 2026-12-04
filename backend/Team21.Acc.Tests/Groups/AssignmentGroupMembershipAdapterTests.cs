using Microsoft.EntityFrameworkCore;
using Team21.Acc.Api.Groups;
using Team21.Acc.Core.Groups;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// ACC-06 answer to ASN-05's IGroupMembership (M2-03), through <see cref="AssignmentGroupMembershipAdapter"/>.
/// <para>
/// Most tests use a small reader double, so they prove the adapter's own rules: id parsing, the exact
/// (student, course, group) match, fail closed and cancellation. One test runs the real reader on the
/// EF in memory provider; the real reader on PostgreSQL is in GroupPostgreSqlTests. The full ASN
/// services (VisibleAssignmentsService, StartAttemptService) are not exercised here (M2-09).
/// </para>
/// </summary>
public class AssignmentGroupMembershipAdapterTests
{
    private Guid _student;
    private Guid _course;
    private Guid _group;
    private Reader _reader = null!;

    [SetUp]
    public void ActiveMembership()
    {
        _student = Guid.NewGuid();
        _course = Guid.NewGuid();
        _group = Guid.NewGuid();
        _reader = new Reader();
        _reader.Returns(new GroupMembership(_group, "Group A", _course, DateTime.UtcNow));
    }

    // AD01. Spec ACC-06 / ASN-05 (positive)
    [Test]
    public async Task IsGroupMember_ActiveMembershipOfRequestedGroupAndCourse_ReturnsTrue()
    {
        var result = await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(_group));

        Assert.That(result, Is.True);
        Assert.That(_reader.Calls, Is.EqualTo(new[] { (_student, _course) }), "asked once, for the parsed ids");
    }

    // AD02. Spec ACC-06: members of one group do not get another group's assignment
    [Test]
    public async Task IsGroupMember_MemberOfAnotherGroupOnly_ReturnsFalse()
    {
        var result = await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(Guid.NewGuid()));

        Assert.That(result, Is.False);
    }

    // AD03. Spec ACC-06, SEC-01 (cross-course). The honest reader has nothing for the other course.
    [Test]
    public async Task IsGroupMember_RequestedForAnotherCourse_ReturnsFalse()
    {
        var otherCourse = Guid.NewGuid();
        _reader.ReturnsOnlyFor(_course);

        var result = await Adapter().IsGroupMemberAsync(Id(_student), Id(otherCourse), Id(_group));

        Assert.That(result, Is.False);
        Assert.That(_reader.Calls, Is.EqualTo(new[] { (_student, otherCourse) }));
    }

    // AD04. Spec ACC-06, ACC-05 (default deny)
    [Test]
    public async Task IsGroupMember_NoMembership_ReturnsFalse()
    {
        _reader.Returns();

        var result = await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(_group));

        Assert.That(result, Is.False);
    }

    // AD05. Spec ACC-06, SEC-01. A faulty reader answers with the right group but another course;
    // an inconsistent answer must not grant the assignment.
    [Test]
    public async Task IsGroupMember_ReaderReturnsMembershipOfAnotherCourse_ReturnsFalse()
    {
        _reader.Returns(new GroupMembership(_group, "Group A", Guid.NewGuid(), DateTime.UtcNow));

        var result = await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(_group));

        Assert.That(result, Is.False);
    }

    // AD06. Spec SEC-05 (input validation), ACC-05 (default deny). Ids that are not canonical ACC-06
    // GUIDs never reach the reader. GUID text form is an assumption pending Team 13 (see adapter docs).
    [TestCaseSource(nameof(InvalidIds))]
    public async Task IsGroupMember_InvalidIdentifier_ReturnsFalseWithoutReading(string? invalid, string position)
    {
        var ids = new[] { Id(_student), Id(_course), Id(_group) };
        ids[position switch { "student" => 0, "course" => 1, _ => 2 }] = invalid!;

        var result = await Adapter().IsGroupMemberAsync(ids[0], ids[1], ids[2]);

        Assert.That(result, Is.False);
        Assert.That(_reader.Calls, Is.Empty);
    }

    // AD07. Cancellation reaches the reader unchanged and is not turned into an answer
    [Test]
    public async Task IsGroupMember_PassesCancellationTokenToReader()
    {
        using var cts = new CancellationTokenSource();

        await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(_group), cts.Token);

        Assert.That(_reader.Tokens, Is.EqualTo(new[] { cts.Token }));
    }

    // AD08. A cancelled request does not read and does not answer
    [Test]
    public void IsGroupMember_AlreadyCancelled_ThrowsWithoutReading()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(_group), cts.Token));
        Assert.That(_reader.Calls, Is.Empty);
    }

    // AD09. Cancellation raised by the reader propagates, it is not swallowed into false or true
    [Test]
    public void IsGroupMember_ReaderCancelled_Propagates()
    {
        _reader.Throws(new OperationCanceledException());

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(_group)));
    }

    // AD10. Spec ACC-05 (never fail open). A failing reader yields no answer at all, never true;
    // ASN's callers turn the exception into a denial.
    [Test]
    public void IsGroupMember_ReaderFails_ThrowsAndNeverGrants()
    {
        _reader.Throws(new InvalidOperationException("database unavailable"));

        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Adapter().IsGroupMemberAsync(Id(_student), Id(_course), Id(_group)));
    }

    // AD11. Spec ACC-06, 2.1. Through the real reader: the next check after a removal is false.
    // EF in memory; the same flow on PostgreSQL is in GroupPostgreSqlTests.
    [Test]
    public async Task IsGroupMember_RealReader_RemovedMemberIsDeniedOnNextCheck()
    {
        var options = new DbContextOptionsBuilder<GroupsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        Guid groupId, memberId;
        await using (var db = new GroupsDbContext(options))
        {
            var group = new Group { CourseId = _course, Name = "Group A", CreatedBy = Guid.NewGuid() };
            var member = new GroupMember { Group = group, UserId = _student, CreatedBy = group.CreatedBy };
            db.GroupMembers.Add(member);
            await db.SaveChangesAsync();
            (groupId, memberId) = (group.Id, member.Id);
        }

        bool before, after;
        await using (var db = new GroupsDbContext(options))
            before = await new AssignmentGroupMembershipAdapter(new GroupMembershipReader(db))
                .IsGroupMemberAsync(Id(_student), Id(_course), Id(groupId));

        await using (var db = new GroupsDbContext(options))
        {
            var member = await db.GroupMembers.SingleAsync(m => m.Id == memberId);
            member.IsDeleted = true;
            member.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        await using (var db = new GroupsDbContext(options))
            after = await new AssignmentGroupMembershipAdapter(new GroupMembershipReader(db))
                .IsGroupMemberAsync(Id(_student), Id(_course), Id(groupId));

        Assert.That((before, after), Is.EqualTo((true, false)));
    }

    private static IEnumerable<TestCaseData> InvalidIds()
    {
        var valid = Guid.NewGuid();
        var invalid = new (string? Value, string Name)[]
        {
            (null, "null"),
            ("", "empty"),
            ("   ", "whitespace"),
            ("course-oib", "not a guid"),
            (Guid.Empty.ToString("D"), "Guid.Empty"),
            (valid.ToString("N"), "N format"),
            (valid.ToString("B"), "braces"),
            ($" {valid:D} ", "padded"),
            (valid.ToString("D") + "\n", "trailing newline")
        };

        foreach (var position in new[] { "student", "course", "group" })
            foreach (var (value, name) in invalid)
                yield return new TestCaseData(value, position).SetArgDisplayNames(position, name);
    }

    private AssignmentGroupMembershipAdapter Adapter() => new(_reader);

    private static string Id(Guid id) => id.ToString("D");

    // Reader double: records what it was asked, answers with the configured memberships
    private sealed class Reader : IGroupMembershipReader
    {
        private IReadOnlyList<GroupMembership> _answer = [];
        private Guid? _onlyCourse;
        private Exception? _failure;

        public List<(Guid AccountId, Guid CourseId)> Calls { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];

        public void Returns(params GroupMembership[] memberships) => _answer = memberships;

        // Honest behavior: memberships only for their own course
        public void ReturnsOnlyFor(Guid courseId) => _onlyCourse = courseId;

        public void Throws(Exception failure) => _failure = failure;

        public Task<IReadOnlyList<GroupMembership>> GroupsOfAsync(Guid accountId, Guid courseId, CancellationToken ct = default)
        {
            Calls.Add((accountId, courseId));
            Tokens.Add(ct);

            if (_failure is not null)
                throw _failure;

            return Task.FromResult(_onlyCourse is { } only && only != courseId ? [] : _answer);
        }
    }
}
