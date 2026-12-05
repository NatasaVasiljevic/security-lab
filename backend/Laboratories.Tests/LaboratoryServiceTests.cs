using Platform.Tests.LabVisibility;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Laboratories.Tests;

// Jedinicni testovi LAB-01 i LAB-03 slucajeva upotrebe, bez HTTP-a.
[TestFixture]
public sealed class LaboratoryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid OtherCourseId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private InMemoryLaboratoryRepository _repository = null!;
    private InMemoryCourseMembership _membership = null!;
    private InMemoryLabPublicContentReader _publicContent = null!;
    private TestLabAccessAudit _audit = null!;
    private LaboratoryService _service = null!;
    private TestLaboratoryMutationAudit _mutations = null!;

    [SetUp]
    public void SetUp()
    {
        _repository = new InMemoryLaboratoryRepository();

        // LAB-03: marko je nastavnik na kursu, petar ima platformsku ulogu nastavnika, ali je na kursu student.
        _membership = new InMemoryCourseMembership();
        _membership.Set(CourseId, CallerId.From(new Caller("marko", PlatformRole.Teacher))!.Value, CourseRole.Teacher);
        _membership.Set(CourseId, CallerId.From(new Caller("petar", PlatformRole.Teacher))!.Value, CourseRole.Student);

        // LAB-03 (KT2): objavljenost za studenta (isti izvor kao katalog).
        _publicContent = new InMemoryLabPublicContentReader();
        _audit = new TestLabAccessAudit();
        _mutations = new TestLaboratoryMutationAudit();

        _service = new LaboratoryService(_repository, _membership, new FixedTimeProvider(Now),
            NullLogger<LaboratoryService>.Instance, _publicContent, _audit, _mutations);
    }

    [Test]
    public async Task Create_UsesServerIdentityAsCreatorAndServerTime()
    {
        var teacher = new Caller("marko", PlatformRole.Teacher);

        LabResult result = await _service.CreateAsync(CourseId, "Kontrola pristupa", teacher, CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        Laboratory? stored = await _repository.GetByIdAsync(result.Laboratory!.Id);
        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.CreatedBy, Is.EqualTo(CallerId.From(teacher)));
            Assert.That(stored.CreatedAt, Is.EqualTo(Now));
            Assert.That(stored.Status, Is.EqualTo(LabStatus.Draft));
        });
    }

    [Test]
    public async Task Create_WhenCallerIsAnonymous_StoresNothing()
    {
        LabResult result = await _service.CreateAsync(CourseId, "Kontrola pristupa", new AnonymousIdentityContext(), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Unauthenticated));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task Create_WithMissingTitle_StoresNothing(string? title)
    {
        LabResult result = await _service.CreateAsync(CourseId, title, new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.InvalidTitle));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task Create_WithOverlongTitle_StoresNothing()
    {
        string title = new('x', Laboratory.MaxTitleLength + 1);

        LabResult result = await _service.CreateAsync(CourseId, title, new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.InvalidTitle));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    // ---------- LAB-03: vezivanje za kurs ----------

    [Test]
    public async Task Create_WhenCallerTeachesCourse_StoresCourse()
    {
        LabResult result = await _service.CreateAsync(CourseId, "Kontrola pristupa", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        Laboratory? stored = await _repository.GetByIdAsync(result.Laboratory!.Id);
        Assert.That(stored!.CourseId, Is.EqualTo(CourseId));
    }

    [TestCase(null)]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task Create_WithoutCourse_ReturnsInvalidCourseAndStoresNothing(string? courseId)
    {
        Guid? course = courseId is null ? null : Guid.Parse(courseId);

        LabResult result = await _service.CreateAsync(course, "Kontrola pristupa", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.InvalidCourse));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task Create_WhenCallerIsNotMemberOfCourse_ReturnsForbiddenAndStoresNothing()
    {
        LabResult result = await _service.CreateAsync(CourseId, "Kontrola pristupa", new Caller("jelena", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Forbidden));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task Create_WhenTeacherUsesCourseNotTaught_ReturnsForbiddenAndStoresNothing()
    {
        // Zamena ID-a kursa u zahtevu: marko je nastavnik na CourseId, ali ne i na OtherCourseId.
        LabResult result = await _service.CreateAsync(OtherCourseId, "Kontrola pristupa", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Forbidden));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task Create_WhenCallerIsStudentOnCourse_ReturnsForbiddenEvenWithTeacherPlatformRole()
    {
        // Odlucuje uloga na kursu, ne globalna uloga na platformi.
        LabResult result = await _service.CreateAsync(CourseId, "Kontrola pristupa", new Caller("petar", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Forbidden));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task Create_WhenNotTeacherAndTitleInvalid_StillReturnsForbidden()
    {
        // Redosled provera: ko nije nastavnik kursa ne dobija gresku validacije naslova.
        LabResult result = await _service.CreateAsync(CourseId, "", new Caller("jelena", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Forbidden));
    }

    [Test]
    public async Task Rename_KeepsCourse()
    {
        Laboratory lab = await CreateAsync("marko", "Stari naslov");

        await _service.RenameAsync(lab.Id, "Novi naslov", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That((await _repository.GetByIdAsync(lab.Id))!.CourseId, Is.EqualTo(CourseId));
    }

    [Test]
    public async Task Get_WhenCallerIsNotCreator_ReturnsNotFound()
    {
        Laboratory lab = await CreateAsync("marko", "Tudji nacrt");

        LabResult result = await _service.GetAsync(lab.Id, new Caller("jelena", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
        Assert.That(result.Laboratory, Is.Null);
    }

    [Test]
    public async Task Rename_KeepsIdAndCreationDataAndPersists()
    {
        Laboratory lab = await CreateAsync("marko", "Stari naslov");

        LabResult result = await _service.RenameAsync(lab.Id, "Novi naslov", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        Laboratory? stored = await _repository.GetByIdAsync(lab.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Id, Is.EqualTo(lab.Id));
            Assert.That(stored.Title, Is.EqualTo("Novi naslov"));
            Assert.That(stored.CreatedBy, Is.EqualTo(lab.CreatedBy));
            Assert.That(stored.CreatedAt, Is.EqualTo(lab.CreatedAt));
            Assert.That(stored.Status, Is.EqualTo(lab.Status));
        });
    }

    [Test]
    public async Task Rename_ByAnotherTeacher_ReturnsNotFoundAndKeepsTitle()
    {
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");

        LabResult result = await _service.RenameAsync(lab.Id, "Tudja izmena", new Caller("jelena", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task Rename_ByAnotherTeacherWithInvalidTitle_StillReturnsNotFound()
    {
        // Redosled provera: tudja laboratorija se ne otkriva ni kroz gresku validacije.
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");

        LabResult result = await _service.RenameAsync(lab.Id, "", new Caller("jelena", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task Rename_WithInvalidTitle_KeepsStoredTitle(string? title)
    {
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");

        LabResult result = await _service.RenameAsync(lab.Id, title, new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.InvalidTitle));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task Rename_WhenLaboratoryDoesNotExist_ReturnsNotFound()
    {
        LabResult result = await _service.RenameAsync(Guid.NewGuid(), "Novi naslov", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
    }

    // ---------- LAB-03 (KT2): preimenovanje samo za nastavnika kursa koji je autor ----------

    [Test]
    public async Task Rename_WhenCourseTeacherIsAuthor_SavesNewTitle()
    {
        Laboratory lab = await CreateAsync("marko", "Stari naslov");

        LabResult result = await _service.RenameAsync(lab.Id, "Novi naslov", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Novi naslov"));
    }

    [Test]
    public async Task Rename_WhenStudentOnCourse_ReturnsNotFoundAndKeepsTitle()
    {
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await _service.RenameAsync(lab.Id, "Studentska izmena", student, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task Rename_WhenCourseTeacherIsNotAuthor_ReturnsNotFoundAndKeepsTitle()
    {
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");
        var otherTeacher = new Caller("jelena", PlatformRole.Teacher);
        _membership.Set(CourseId, CallerId.From(otherTeacher)!.Value, CourseRole.Teacher);

        LabResult result = await _service.RenameAsync(lab.Id, "Tudja izmena", otherTeacher, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task Rename_WhenNotCourseMember_ReturnsNotFoundAndKeepsTitle()
    {
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");

        LabResult result = await _service.RenameAsync(lab.Id, "Izmena spolja", new Caller("mila", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task Rename_WhenAuthorLeftCourse_ReturnsNotFoundAndKeepsTitle()
    {
        // Autor koji vise nije nastavnik na kursu ne menja ni svoju laboratoriju.
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");
        var marko = new Caller("marko", PlatformRole.Teacher);
        _membership.Set(CourseId, CallerId.From(marko)!.Value, CourseRole.None);

        LabResult result = await _service.RenameAsync(lab.Id, "Novi naslov", marko, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task Rename_WhenCallerIsAnonymous_ReturnsUnauthenticated()
    {
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");

        LabResult result = await _service.RenameAsync(lab.Id, "Novi naslov", new AnonymousIdentityContext(), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Unauthenticated));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task Rename_WhenLaboratoryHasNoCourse_ReturnsNotFoundEvenToAuthor()
    {
        // LegacyRowRepository baca izuzetak na UpdateAsync, pa test dokazuje i da se nista ne upisuje.
        var marko = new Caller("marko", PlatformRole.Teacher);
        Laboratory legacy = Laboratory.Rehydrate(
            Guid.NewGuid(), "Bez kursa", LabStatus.Draft, CallerId.From(marko)!.Value, Now).Laboratory!;
        var service = new LaboratoryService(
            new LegacyRowRepository(legacy), _membership, new FixedTimeProvider(Now), NullLogger<LaboratoryService>.Instance,
            _publicContent, _audit, _mutations);

        LabResult result = await service.RenameAsync(legacy.Id, "Novi naslov", marko, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
    }

    // ---------- LAB-03 (KT2): audit odbijanja ----------

    [Test]
    public async Task Audit_WhenCreateIsDenied_RecordsCreateWithReasonCode()
    {
        LabResult result = await _service.CreateAsync(CourseId, "Kontrola pristupa", new Caller("jelena", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Forbidden));
        Assert.That(_audit.Denied, Is.EqualTo(new[] { (LabActions.Create, CourseId, LabCourseCodes.NotCourseTeacher) }));
    }

    [Test]
    public async Task Audit_WhenOpenIsDenied_RecordsReadWithReasonCode()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");

        LabResult result = await _service.GetAsync(lab.Id, new Caller("mila", PlatformRole.Student), CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
        Assert.That(_audit.Denied, Is.EqualTo(new[] { (LabActions.Read, CourseId, LabOpenCodes.NotCourseMember) }));
    }

    [Test]
    public async Task Audit_WhenStudentOpensDraft_RecordsStudentDraft()
    {
        Laboratory lab = await CreateAsync("marko", "Nacrt");
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        await _service.GetAsync(lab.Id, student, CancellationToken.None);

        Assert.That(_audit.Denied, Is.EqualTo(new[] { (LabActions.Read, CourseId, LabOpenCodes.StudentDraft) }));
    }

    [Test]
    public async Task Audit_WhenRenameIsDenied_RecordsRenameWithReasonCode()
    {
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");
        var otherTeacher = new Caller("jelena", PlatformRole.Teacher);
        _membership.Set(CourseId, CallerId.From(otherTeacher)!.Value, CourseRole.Teacher);

        LabResult result = await _service.RenameAsync(lab.Id, "Tudja izmena", otherTeacher, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
        Assert.That(_audit.Denied, Is.EqualTo(new[] { (LabActions.Rename, CourseId, LabRenameCodes.NotOwner) }));
    }

    [Test]
    public async Task Audit_WhenActionsAreAllowed_RecordsNoDenial()
    {
        var marko = new Caller("marko", PlatformRole.Teacher);

        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");
        LabResult opened = await _service.GetAsync(lab.Id, marko, CancellationToken.None);
        LabResult renamed = await _service.RenameAsync(lab.Id, "Novi naslov", marko, CancellationToken.None);

        Assert.That(opened.Status, Is.EqualTo(LabResultStatus.Ok));
        Assert.That(renamed.Status, Is.EqualTo(LabResultStatus.Ok));
        Assert.That(_audit.Denied, Is.Empty);
    }

    [Test]
    public async Task Audit_WhenDenialIsNotLab03Decision_RecordsNothing()
    {
        // Neprijavljen pozivalac i nepostojeca laboratorija nisu odluke LAB-03 politike.
        await _service.GetAsync(Guid.NewGuid(), new AnonymousIdentityContext(), CancellationToken.None);
        await _service.GetAsync(Guid.NewGuid(), new Caller("marko", PlatformRole.Teacher), CancellationToken.None);
        await _service.RenameAsync(Guid.NewGuid(), "Novi naslov", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(_audit.Denied, Is.Empty);
    }

    [Test]
    public async Task Audit_WhenAuditFails_ResponsesStayTheSame()
    {
        // Nedostupan audit (AUD-01, Unavailable) ne sme da promeni odgovor ni da prekine odbijanje.
        Laboratory lab = await CreateAsync("marko", "Originalni naslov");
        var audit = new AuditLabAccessAudit(new UnavailableAuditWriter(), NullLogger<AuditLabAccessAudit>.Instance);
        var service = new LaboratoryService(_repository, _membership, new FixedTimeProvider(Now),
            NullLogger<LaboratoryService>.Instance, _publicContent, audit, _mutations);
        var outsider = new Caller("jelena", PlatformRole.Teacher);

        LabResult created = await service.CreateAsync(CourseId, "Lab", outsider, CancellationToken.None);
        LabResult opened = await service.GetAsync(lab.Id, outsider, CancellationToken.None);
        LabResult renamed = await service.RenameAsync(lab.Id, "Izmena", outsider, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(created, Is.EqualTo(LabResult.Forbidden));
            Assert.That(opened, Is.EqualTo(LabResult.NotFound));
            Assert.That(renamed, Is.EqualTo(LabResult.NotFound));
        });
    }

    // ---------- LAB-03: provera konteksta pri otvaranju ----------
    // Studenti ne prolaze RequireLabAccess(Read) u FakeAccessDecision, pa se ovde testira servis direktno.

    [Test]
    public async Task Open_WhenStudentEnrolledOnCourse_ReturnsLaboratory()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");
        Publish(lab, lab.CourseId);
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await _service.GetAsync(lab.Id, student, CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        Assert.That(result.Laboratory!.Id, Is.EqualTo(lab.Id));
    }

    // ---------- LAB-03 (KT2): student i objavljenost ----------

    [Test]
    public async Task Open_WhenStudentEnrolledAndLaboratoryIsDraft_ReturnsNotFound()
    {
        Laboratory lab = await CreateAsync("marko", "Nacrt");
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult draft = await _service.GetAsync(lab.Id, student, CancellationToken.None);
        LabResult missing = await _service.GetAsync(Guid.NewGuid(), student, CancellationToken.None);

        Assert.That(draft, Is.EqualTo(LabResult.NotFound));
        Assert.That(draft, Is.EqualTo(missing));
    }

    [Test]
    public async Task Open_WhenPublishedContentBelongsToOtherCourse_ReturnsNotFound()
    {
        // Javni sadrzaj sa drugog kursa ne sme da otvori laboratoriju ovog kursa.
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");
        Publish(lab, OtherCourseId);
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await _service.GetAsync(lab.Id, student, CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
    }

    [Test]
    public async Task Open_WhenStudentOfOtherCourseAndLaboratoryIsPublished_ReturnsNotFound()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");
        Publish(lab, lab.CourseId);
        var student = new Caller("luka", PlatformRole.Student);
        _membership.Set(OtherCourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await _service.GetAsync(lab.Id, student, CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
    }

    [Test]
    public async Task Open_WhenCourseTeacherIsCreator_OpensDraft()
    {
        // Nastavnik-autor otvara i nacrt (bez javnog sadrzaja).
        Laboratory lab = await CreateAsync("marko", "Nacrt");

        LabResult result = await _service.GetAsync(lab.Id, new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
    }

    // ---------- LAB-03 (review #304): Archived i doslednost sa PRG-04 ----------

    [Test]
    public async Task Open_WhenStudentEnrolledAndContentIsArchived_ReturnsNotFound()
    {
        Laboratory lab = await CreateAsync("marko", "Povucena vezba");
        Publish(lab, lab.CourseId, LabVisibilityState.Archived);
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await _service.GetAsync(lab.Id, student, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
    }

    [Test]
    public async Task Open_WhenLaboratoryIsArchivedButContentIsPublished_ReturnsNotFound()
    {
        // Arhivirana laboratorija (LAB-01) nije objavljena za studenta, cak i kad javni sadrzaj kaze Published.
        var marko = new Caller("marko", PlatformRole.Teacher);
        Laboratory archived = Laboratory.Rehydrate(
            Guid.NewGuid(), CourseId, "Arhivirana vezba", LabStatus.Archived, CallerId.From(marko)!.Value, Now).Laboratory!;
        await _repository.AddAsync(archived);
        Publish(archived, CourseId);
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await _service.GetAsync(archived.Id, student, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
    }

    [Test]
    public async Task Open_WhenPublishedContentIsForAnotherLaboratory_ReturnsNotFound()
    {
        // Citac vrati sadrzaj druge laboratorije: content.LabId mora biti isti kao laboratory.Id.
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");
        LabPublicContent otherLab = LabPublicContent.Create(
            Guid.NewGuid(), lab.CourseId, lab.CreatedBy, LabVisibilityState.Published, "Druga vezba", "Cilj vezbe", []).RequireSuccess();
        var service = new LaboratoryService(_repository, _membership, new FixedTimeProvider(Now),
            NullLogger<LaboratoryService>.Instance, new FixedContentReader(otherLab), _audit, _mutations);
        var student = new Caller("ana", PlatformRole.Student);
        _membership.Set(CourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await service.GetAsync(lab.Id, student, CancellationToken.None);

        Assert.That(result, Is.EqualTo(LabResult.NotFound));
    }

    [Test]
    public async Task Open_WhenCourseTeacherIsCreator_ReturnsLaboratory()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");

        LabResult result = await _service.GetAsync(lab.Id, new Caller("marko", PlatformRole.Teacher), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        Assert.That(result.Laboratory!.CourseId, Is.EqualTo(CourseId));
    }

    [Test]
    public async Task Open_WhenStudentIsNotOnAnyCourse_ReturnsNotFoundEvenWithKnownId()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");

        LabResult result = await _service.GetAsync(lab.Id, new Caller("mila", PlatformRole.Student), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
        Assert.That(result.Laboratory, Is.Null);
    }

    [Test]
    public async Task Open_WhenStudentEnrolledOnOtherCourse_ReturnsNotFound()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");
        var student = new Caller("luka", PlatformRole.Student);
        _membership.Set(OtherCourseId, CallerId.From(student)!.Value, CourseRole.Student);

        LabResult result = await _service.GetAsync(lab.Id, student, CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
        Assert.That(result.Laboratory, Is.Null);
    }

    [Test]
    public async Task Open_WhenCallerIsAnonymous_ReturnsUnauthenticated()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");

        LabResult result = await _service.GetAsync(lab.Id, new AnonymousIdentityContext(), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Unauthenticated));
        Assert.That(result.Laboratory, Is.Null);
    }

    [Test]
    public async Task Open_ForeignAndMissingLaboratory_GiveSameResult()
    {
        Laboratory lab = await CreateAsync("marko", "Kontrola pristupa");
        var outsider = new Caller("mila", PlatformRole.Student);

        LabResult foreign = await _service.GetAsync(lab.Id, outsider, CancellationToken.None);
        LabResult missing = await _service.GetAsync(Guid.NewGuid(), outsider, CancellationToken.None);

        Assert.That(foreign, Is.EqualTo(missing));
    }

    [Test]
    public async Task Open_WhenLaboratoryHasNoCourse_ReturnsNotFoundEvenToCreator()
    {
        // Laboratorija ucitana kroz Rehydrate bez kursa (skladiste bez kolone CourseId).
        var marko = new Caller("marko", PlatformRole.Teacher);
        Laboratory legacy = Laboratory.Rehydrate(
            Guid.NewGuid(), "Bez kursa", LabStatus.Draft, CallerId.From(marko)!.Value, Now).Laboratory!;
        var service = new LaboratoryService(
            new LegacyRowRepository(legacy), _membership, new FixedTimeProvider(Now), NullLogger<LaboratoryService>.Instance,
            _publicContent, _audit, _mutations);

        LabResult result = await service.GetAsync(legacy.Id, marko, CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
    }

    [Test]
    public async Task MutationAudit_CreateSuccess_IdentifiesTheStoredLaboratory()
    {
        Laboratory lab = await CreateAsync("marko", "Sensitive title");
        Assert.That(_mutations.Events, Is.EqualTo(new[] {
            new LaboratoryMutation(LabActions.Create, LaboratoryMutationOutcome.Success, CourseId, lab.Id, null) }));
        Assert.That(await _repository.GetByIdAsync(lab.Id), Is.Not.Null);
        Assert.That(_mutations.Events.Single().ToString(), Does.Not.Contain("Sensitive title"));
    }

    [Test]
    public async Task MutationAudit_RenameSuccess_KeepsIdentityAndCreationData()
    {
        Laboratory lab = await CreateAsync("marko", "Original");
        _mutations.Events.Clear();
        LabResult result = await _service.RenameAsync(lab.Id, "Updated", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);
        Laboratory stored = (await _repository.GetByIdAsync(lab.Id))!;
        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        Assert.That(_mutations.Events, Is.EqualTo(new[] {
            new LaboratoryMutation(LabActions.Rename, LaboratoryMutationOutcome.Success, CourseId, lab.Id, null) }));
        Assert.That((stored.Id, stored.CourseId, stored.CreatedBy, stored.CreatedAt, stored.Status),
            Is.EqualTo((lab.Id, lab.CourseId, lab.CreatedBy, lab.CreatedAt, lab.Status)));
    }

    [Test]
    public async Task MutationAudit_DeniedCreate_StoresNothingAndRecordsNoSuccess()
    {
        await _service.CreateAsync(CourseId, "Sensitive title", new Caller("petar", PlatformRole.Teacher), CancellationToken.None);
        Assert.That(await _repository.ListAsync(), Is.Empty);
        Assert.That(_mutations.Events, Is.EqualTo(new[] {
            new LaboratoryMutation(LabActions.Create, LaboratoryMutationOutcome.Denied, CourseId, null, "access_denied") }));
    }

    [Test]
    public async Task MutationAudit_DeniedRename_Preserves404AndStoredTitle()
    {
        Laboratory lab = await CreateAsync("marko", "Original");
        _mutations.Events.Clear();
        LabResult result = await _service.RenameAsync(lab.Id, "Updated", new Caller("petar", PlatformRole.Teacher), CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Original"));
        Assert.That(_mutations.Events, Is.EqualTo(new[] {
            new LaboratoryMutation(LabActions.Rename, LaboratoryMutationOutcome.Denied, CourseId, lab.Id, "access_denied") }));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task MutationAudit_InvalidTitle_IsFailureWithoutContent(string? title)
    {
        await _service.CreateAsync(CourseId, title, new Caller("marko", PlatformRole.Teacher), CancellationToken.None);
        Assert.That(_mutations.Events.Single().Outcome, Is.EqualTo(LaboratoryMutationOutcome.Failure));
        Assert.That(_mutations.Events.Single().ReasonCode, Is.EqualTo("invalid_title"));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task MutationAudit_MissingTarget_IsFailureInsteadOfDenial()
    {
        Guid id = Guid.NewGuid();
        await _service.RenameAsync(id, "Title", new Caller("marko", PlatformRole.Teacher), CancellationToken.None);
        Assert.That(_mutations.Events, Is.EqualTo(new[] {
            new LaboratoryMutation(LabActions.Rename, LaboratoryMutationOutcome.Failure, null, null, "not_found") }));
    }

    [Test]
    public async Task MutationAudit_InvalidRename_PreservesTitleAndRecordsFailure()
    {
        Laboratory lab = await CreateAsync("marko", "Original");
        _mutations.Events.Clear();
        await _service.RenameAsync(lab.Id, new string('x', 201), new Caller("marko", PlatformRole.Teacher), CancellationToken.None);
        Assert.That((await _repository.GetByIdAsync(lab.Id))!.Title, Is.EqualTo("Original"));
        Assert.That(_mutations.Events, Is.EqualTo(new[] {
            new LaboratoryMutation(LabActions.Rename, LaboratoryMutationOutcome.Failure, CourseId, lab.Id, "invalid_title") }));
    }

    [Test]
    public async Task MutationAudit_AnonymousAttempt_IsDeniedWithoutInventingAnActor()
    {
        await _service.CreateAsync(CourseId, "Title", new AnonymousIdentityContext(), CancellationToken.None);
        Assert.That(_mutations.Events.Single().Outcome, Is.EqualTo(LaboratoryMutationOutcome.Denied));
        Assert.That(_mutations.Events.Single().ReasonCode, Is.EqualTo("unauthenticated"));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    private async Task<Laboratory> CreateAsync(string user, string title)
    {
        LabResult result = await _service.CreateAsync(CourseId, title, new Caller(user, PlatformRole.Teacher), CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Ok));
        return result.Laboratory!;
    }

    // Upisuje javni sadrzaj laboratorije (LabVisibility) za dati kurs; podrazumevano objavljen.
    private void Publish(Laboratory lab, Guid courseId, LabVisibilityState state = LabVisibilityState.Published) =>
        _publicContent.Save(LabPublicContent.Create(
            lab.Id, courseId, lab.CreatedBy, state, lab.Title, "Cilj vezbe", []).RequireSuccess());

    private sealed class Caller(string userId, PlatformRole role) : IIdentityContext
    {
        public bool IsAuthenticated => true;
        public string? UserId { get; } = userId;
        public PlatformRole? Role { get; } = role;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // LAB-03 (KT2): centralni audit cije je skladiste nedostupno (Result pattern: Unavailable).
    private sealed class UnavailableAuditWriter : Platform.Audit.Contracts.IAuditWriter
    {
        public ValueTask<Platform.Audit.Contracts.AuditWriteResult> WriteAsync(
            Platform.Audit.Contracts.AuditEventDraft draft, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Platform.Audit.Contracts.AuditWriteResult.Unavailable());
    }

    // LAB-03: citac javnog sadrzaja koji za svaki ID vraca isti sadrzaj (za proveru content.LabId).
    private sealed class FixedContentReader(LabPublicContent content) : ILabPublicContentReader
    {
        public ValueTask<LabPublicContent?> GetAsync(Guid labId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<LabPublicContent?>(content);
    }

    // LAB-03: skladiste koje vraca laboratoriju bez kursa, kao PostgreSQL pre migracije Tima 20.
    private sealed class LegacyRowRepository(Laboratory stored) : ILaboratoryRepository
    {
        public Task<Laboratory?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Laboratory?>(id == stored.Id ? stored : null);

        public Task<RepositoryResult> AddAsync(Laboratory laboratory, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Laboratory>> ListAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RepositoryResult> UpdateAsync(Laboratory laboratory, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RepositoryResult<LabRevision>> AddRevisionAsync(Guid laboratoryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RepositoryResult<IReadOnlyList<LabRevision>>> GetRevisionsAsync(Guid laboratoryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
