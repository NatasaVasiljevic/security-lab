using Platform.Api.Modules.Authoring;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LabVisibility.Contracts;

namespace Platform.Authoring.Tests.Api;

/// <summary>
/// The adapter that lets Authoring ask LAB whether a lab id is a real laboratory the author may use.
/// It must apply LAB's own rule: a teacher of the laboratory's course who created the laboratory.
/// </summary>
[TestFixture]
public sealed class LaboratoryDirectoryAdapterTests
{
    private static readonly Guid Course = Guid.NewGuid();
    private readonly Guid _creator = Guid.NewGuid();
    private InMemoryLaboratoryRepository _laboratories = null!;
    private Laboratory _laboratory = null!;

    [SetUp]
    public async Task SetUp()
    {
        _laboratories = new InMemoryLaboratoryRepository();
        _laboratory = Laboratory.Create(Course, "Lab for drafts", _creator).Laboratory!;
        await _laboratories.AddAsync(_laboratory);
    }

    private LaboratoryDirectoryAdapter Adapter(CourseRole role) => new(_laboratories, new FixedMembership(role));

    [Test]
    public async Task The_teacher_who_created_the_laboratory_may_author_it()
    {
        Assert.That(await Adapter(CourseRole.Teacher).CanAuthorAsync(_creator, _laboratory.Id), Is.True);
    }

    [Test]
    public async Task A_laboratory_that_does_not_exist_is_refused()
    {
        Assert.That(await Adapter(CourseRole.Teacher).CanAuthorAsync(_creator, Guid.NewGuid()), Is.False);
    }

    [Test]
    public async Task A_teacher_who_did_not_create_the_laboratory_is_refused()
    {
        Assert.That(await Adapter(CourseRole.Teacher).CanAuthorAsync(Guid.NewGuid(), _laboratory.Id), Is.False);
    }

    [TestCase(CourseRole.Student)]
    [TestCase(CourseRole.None)]
    public async Task Someone_who_is_not_a_teacher_of_the_course_is_refused(CourseRole role)
    {
        Assert.That(await Adapter(role).CanAuthorAsync(_creator, _laboratory.Id), Is.False);
    }

    [Test]
    public async Task Empty_ids_are_refused()
    {
        var adapter = Adapter(CourseRole.Teacher);

        Assert.That(await adapter.CanAuthorAsync(Guid.Empty, _laboratory.Id), Is.False);
        Assert.That(await adapter.CanAuthorAsync(_creator, Guid.Empty), Is.False);
    }

    private sealed class FixedMembership(CourseRole role) : ICourseMembership
    {
        public ValueTask<CourseRole> GetRoleAsync(Guid courseId, Guid userId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(role);
    }
}
