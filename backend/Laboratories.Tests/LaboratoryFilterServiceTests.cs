using Platform.Tests.LabVisibility;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Application;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using static Laboratories.Tests.LabSearchTestContext;

namespace Laboratories.Tests;

[TestFixture]
public sealed class LaboratoryFilterServiceTests
{
    private static readonly Caller Teacher = new("marko", PlatformRole.Teacher);
    private static readonly Caller OtherTeacher = new("jelena", PlatformRole.Teacher);
    private InMemoryLaboratoryRepository _repository = null!;
    private MetadataStore _metadata = null!;
    private LaboratorySearchService _service = null!;
    private LaboratorySearchOptionsService _options = null!;
    private InMemoryCourseMembership _membership = null!;
    private InMemoryLabPublicContentReader _publicContent = null!;

    [SetUp]
    public void SetUp()
    {
        _repository = new();
        _metadata = new();
        _membership = LabSearchTestContext.CreateMembership();
        _publicContent = new();
        (_service, _options) = CreateServices(_repository, _membership, new FakeAccessDecision(), _publicContent, _metadata);
    }

    [Test]
    public async Task Search_CombinesFiltersAndRemovingSelectionsBroadensResults()
    {
        Laboratory first = await AddAsync("Lab A", LaboratoryDifficulty.Easy, LaboratoryType.LogAnalysis, ["security", "access"]);
        Laboratory second = await AddAsync("Lab B", LaboratoryDifficulty.Easy, LaboratoryType.LogAnalysis, ["security"]);
        Laboratory third = await AddAsync("Lab C", LaboratoryDifficulty.Easy, LaboratoryType.AccessControl, ["security"]);
        Laboratory fourth = await AddAsync("Lab D", LaboratoryDifficulty.Hard, LaboratoryType.LogAnalysis, ["security", "access"]);
        Laboratory missing = await AddAsync("Lab without metadata");
        Laboratory hidden = await AddAsync("Lab hidden", LaboratoryDifficulty.Easy, LaboratoryType.LogAnalysis, ["security", "access"], OtherTeacher);
        LabSearchResult combined = await SearchAsync("lab", Filters(LaboratoryDifficulty.Easy, LaboratoryType.LogAnalysis, ["security", "access"]));
        LabSearchResult oneTag = await SearchAsync("lab", Filters(LaboratoryDifficulty.Easy, LaboratoryType.LogAnalysis, ["security"]));
        LabSearchResult noType = await SearchAsync("lab", Filters(LaboratoryDifficulty.Easy, tags: ["security"]));
        LabSearchResult reset = await SearchAsync(null, LabSearchFilters.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(combined.Items.Select(l => l.Id), Is.EqualTo(new[] { first.Id }));
            Assert.That(oneTag.Items.Select(l => l.Id), Is.EquivalentTo(new[] { first.Id, second.Id }));
            Assert.That(noType.Items.Select(l => l.Id), Is.EquivalentTo(new[] { first.Id, second.Id, third.Id }));
            Assert.That(reset.Items.Select(l => l.Id), Is.EquivalentTo(new[] { first.Id, second.Id, third.Id, fourth.Id, missing.Id }));
            Assert.That(_metadata.Reads, Does.Not.Contain(hidden.Id));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task Search_EmptyTitleAllowsFiltersOnlyAndReset(string? query)
    {
        Laboratory easy = await AddAsync("First", LaboratoryDifficulty.Easy);
        Laboratory hard = await AddAsync("Second", LaboratoryDifficulty.Hard);

        LabSearchResult filtered = await SearchAsync(query, Filters(LaboratoryDifficulty.Easy));
        LabSearchResult reset = await SearchAsync(query, LabSearchFilters.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(filtered.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(filtered.Items.Select(l => l.Id), Is.EqualTo(new[] { easy.Id }));
            Assert.That(reset.Items.Select(l => l.Id), Is.EquivalentTo(new[] { easy.Id, hard.Id }));
        });
    }

    [Test]
    public async Task Search_TagsAreTrimmedCaseInsensitiveExactMatchesAndAllAreRequired()
    {
        Laboratory match = await AddAsync("Lab exact", LaboratoryDifficulty.Easy, tags: ["security", "access"]);
        await AddAsync("Lab partial", LaboratoryDifficulty.Easy, tags: ["security-tools", "access"]);
        await AddAsync("Lab one tag", LaboratoryDifficulty.Easy, tags: ["security"]);

        LabSearchResult result = await SearchAsync(null, Filters(tags: [" SECURITY ", "Access", "security"]));

        Assert.That(result.Items.Select(l => l.Id), Is.EqualTo(new[] { match.Id }));
    }

    [Test]
    public async Task Search_FilteringPrecedesResultLimitAndTruncation()
    {
        for (int i = 0; i < LaboratorySearchService.MaxResults + 10; i++)
            await AddAsync($"Lab {i:D3}", LaboratoryDifficulty.Hard);
        Laboratory selected = await AddAsync("Lab Z selected", LaboratoryDifficulty.Easy);

        LabSearchResult result = await SearchAsync("lab", Filters(LaboratoryDifficulty.Easy));

        Assert.Multiple(() =>
        {
            Assert.That(result.Items.Select(l => l.Id), Is.EqualTo(new[] { selected.Id }));
            Assert.That(result.Truncated, Is.False);
        });
    }

    [TestCase(PlatformRole.Teacher)]
    [TestCase(PlatformRole.Student)]
    public async Task Options_OnlyReadAndExposeMetadataOfVisibleLaboratories(PlatformRole platformRole)
    {
        Laboratory own = await AddAsync("Own", LaboratoryDifficulty.Easy, tags: ["visible", "shared"]);
        await AddAsync("Hidden", LaboratoryDifficulty.Easy, tags: ["secret", "shared"], owner: OtherTeacher);
        var options = await _options.GetAsync(new Caller("marko", platformRole), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(options.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(options.Values["difficulties"], Is.EqualTo(Enum.GetNames<LaboratoryDifficulty>()));
            Assert.That(options.Values["types"], Is.EqualTo(Enum.GetNames<LaboratoryType>()));
            Assert.That(options.Values["tags"], Is.EqualTo(new[] { "shared", "visible" }));
            Assert.That(options.MetadataAvailable, Is.True);
            Assert.That(_metadata.Reads, Is.EqualTo(new[] { own.Id }));
        });
    }

    [TestCase(PlatformRole.Student)]
    [TestCase(PlatformRole.Teacher)]
    public async Task SearchAndOptions_WhenCourseStudentSearches_UsePublishedTitleAndVisibleTags(PlatformRole platformRole)
    {
        const string publishedTitle = "Published laboratory";
        Laboratory published = await AddAsync("Working title", LaboratoryDifficulty.Easy, tags: ["visible"]);
        await AddAsync("Published query match in draft", LaboratoryDifficulty.Easy, tags: ["draft-only"]);
        Laboratory foreign = await AddAsync("Foreign working title", LaboratoryDifficulty.Easy,
            tags: ["other-course"], courseId: Guid.NewGuid());
        _publicContent.Save(LabPublicContent.Create(published.Id, published.CourseId, published.CreatedBy,
            LabVisibilityState.Published, publishedTitle, "Objective", []).RequireSuccess());
        _publicContent.Save(LabPublicContent.Create(foreign.Id, foreign.CourseId, foreign.CreatedBy,
            LabVisibilityState.Published, "Published laboratory on another course", "Objective", []).RequireSuccess());
        var student = new Caller("ana", platformRole);

        LabSearchResult result = await _service.SearchAsync("published", student, CancellationToken.None,
            Filters(LaboratoryDifficulty.Easy));
        LabSearchResult byWorkingTitle = await _service.SearchAsync("working", student, CancellationToken.None);
        LabSearchFilterOptions options = await _options.GetAsync(student, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(result.Items.Select(item => item.Id), Is.EqualTo(new[] { published.Id }));
            Assert.That(result.Items.Select(item => item.Title), Is.EqualTo(new[] { publishedTitle }));
            Assert.That(result.Items.Select(item => item.Status), Is.EqualTo(new[] { "Published" }));
            Assert.That(byWorkingTitle.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(byWorkingTitle.Items, Is.Empty);
            Assert.That(options.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(options.Values["tags"], Is.EqualTo(new[] { "visible" }));
            Assert.That(_metadata.Reads, Is.EqualTo(new[] { published.Id, published.Id }));
        });
    }

    [Test]
    public async Task MissingStore_DoesNotDisableTitleSearchOrSilentlyIgnoreFilters()
    {
        Laboratory lab = await AddAsync("Lab", LaboratoryDifficulty.Easy);
        var (search, filterOptions) = CreateServices(_repository, _membership, new FakeAccessDecision(), _publicContent);

        LabSearchResult title = await search.SearchAsync("lab", Teacher, CancellationToken.None);
        LabSearchResult filtered = await search.SearchAsync(null, Teacher, CancellationToken.None, Filters(LaboratoryDifficulty.Easy));
        LabSearchFilterOptions options = await filterOptions.GetAsync(Teacher, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(title.Items.Select(l => l.Id), Is.EqualTo(new[] { lab.Id }));
            Assert.That(filtered.Status, Is.EqualTo(LabSearchStatus.FiltersUnavailable));
            Assert.That(filtered.Items, Is.Empty);
            Assert.That(options.MetadataAvailable, Is.False);
            Assert.That(options.Values["tags"], Is.Empty);
        });
    }

    [Test]
    public async Task Search_InvalidFiltersAreRejectedBeforeMetadataReads()
    {
        LabSearchFilters[] invalid =
        [
            LabSearchFilters.Bind(null),
            Filters((LaboratoryDifficulty)999), Filters(type: (LaboratoryType)999),
            Filters(tags: [""]), Filters(tags: ["bad\nvalue"]),
        ];
        foreach (var filters in invalid)
            Assert.That((await SearchAsync(null, filters)).Status, Is.EqualTo(LabSearchStatus.InvalidQuery));
        Assert.That(_metadata.Reads, Is.Empty);
    }

    [Test]
    public async Task Search_UsesExistingTagsWithoutIntroducingMetadataLengthOrCountRestrictions()
    {
        string[] tags = Enumerable.Range(0, 21).Select(i => new string('a', 201) + i).ToArray();
        Laboratory laboratory = await AddAsync("Lab", LaboratoryDifficulty.Easy, tags: tags);

        LabSearchResult result = await SearchAsync(null, Filters(tags: tags));
        LabSearchFilterOptions options = await _options.GetAsync(Teacher, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Items.Select(lab => lab.Id), Is.EqualTo(new[] { laboratory.Id }));
            Assert.That(options.Values["tags"], Is.EquivalentTo(tags));
        });
    }

    [Test]
    public async Task Search_StoreFailureReturnsNoPartialResultsAndDoesNotReadHiddenMetadata()
    {
        await AddAsync("First", LaboratoryDifficulty.Easy);
        Laboratory failing = await AddAsync("Second", LaboratoryDifficulty.Easy);
        _metadata.FailOn = failing.Id;

        LabSearchResult search = await SearchAsync(null, Filters(LaboratoryDifficulty.Easy));
        LabSearchFilterOptions options = await _options.GetAsync(Teacher, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(search.Status, Is.EqualTo(LabSearchStatus.Unavailable));
            Assert.That(search.Items, Is.Empty);
            Assert.That(options.Status, Is.EqualTo(LabSearchStatus.Unavailable));
            Assert.That(options.Values, Is.Empty);
        });
    }

    [Test]
    public async Task Search_WhenCanceledDuringMetadataRead_ReturnsCanceledWithoutPartialResults()
    {
        await AddAsync("First", LaboratoryDifficulty.Easy);
        await AddAsync("Second", LaboratoryDifficulty.Easy);
        using var cancellation = new CancellationTokenSource();
        _metadata.OnRead = cancellation.Cancel;

        LabSearchResult result = await _service.SearchAsync(null, Teacher, cancellation.Token, Filters(LaboratoryDifficulty.Easy));
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(LabSearchStatus.Canceled));
            Assert.That(result.Items, Is.Empty);
            Assert.That(_metadata.Reads, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Search_AnonymousCallerCannotReadMetadataOrOptions()
    {
        await AddAsync("Lab", LaboratoryDifficulty.Easy);
        var caller = new AnonymousIdentityContext();
        var result = await _service.SearchAsync(null, caller, CancellationToken.None, Filters(LaboratoryDifficulty.Easy));
        var options = await _options.GetAsync(caller, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(LabSearchStatus.Unauthenticated));
            Assert.That(options.Status, Is.EqualTo(LabSearchStatus.Unauthenticated));
            Assert.That(_metadata.Reads, Is.Empty);
        });
    }

    [TestCase(CourseRole.None, false)]
    [TestCase(CourseRole.Teacher, true)]
    public async Task SearchAndOptions_UseMembershipOfStoredCourse(CourseRole role, bool allowed)
    {
        Laboratory lab = await AddAsync("Lab member", LaboratoryDifficulty.Easy, tags: ["course-secret"]);
        Guid callerId = CallerId.From(Teacher)!.Value;
        _membership.Set(Guid.NewGuid(), callerId, CourseRole.Teacher);
        _membership.Set(lab.CourseId, callerId, role);

        var result = await SearchAsync("lab", Filters(LaboratoryDifficulty.Easy));
        var options = await _options.GetAsync(Teacher, CancellationToken.None);
        var reader = new LaboratoryService(_repository, _membership, TimeProvider.System,
            NullLogger<LaboratoryService>.Instance,
            _publicContent,
            new TestLabAccessAudit(), new TestLaboratoryMutationAudit());
        var opened = await reader.GetAsync(lab.Id, Teacher, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(result.Items.Count, Is.EqualTo(allowed ? 1 : 0));
            Assert.That(options.Values["tags"], Is.EqualTo(allowed ? new[] { "course-secret" } : Array.Empty<string>()));
            Assert.That(opened.Status, Is.EqualTo(allowed ? LabResultStatus.Ok : LabResultStatus.NotFound));
            Assert.That(_metadata.Reads.Count, Is.EqualTo(allowed ? 2 : 0));
        });
    }

    [Test]
    public async Task RevokedMembership_HidesResultsAndTagsForTitleFiltersAndReset()
    {
        await AddAsync("Lab member", LaboratoryDifficulty.Easy, tags: ["course-secret"]);
        Assert.That((await SearchAsync("lab", LabSearchFilters.Empty)).Items, Has.Count.EqualTo(1));
        Assert.That((await _options.GetAsync(Teacher, CancellationToken.None)).Values["tags"],
            Does.Contain("course-secret"));

        _membership.Set(LabSearchTestContext.CourseId, CallerId.From(Teacher)!.Value, CourseRole.None);
        _metadata.Reads.Clear();
        foreach (var criteria in new (string? Query, LabSearchFilters Filters)[]
                 { ("lab", LabSearchFilters.Empty), (null, Filters(LaboratoryDifficulty.Easy)), (null, LabSearchFilters.Empty) })
        {
            var result = await SearchAsync(criteria.Query, criteria.Filters);
            Assert.That(result.Items, Is.Empty);
            Assert.That(result.Truncated, Is.False);
        }
        Assert.That((await _options.GetAsync(Teacher, CancellationToken.None)).Values["tags"], Is.Empty);
        Assert.That(_metadata.Reads, Is.Empty);
    }

    [Test]
    public async Task LegacyLaboratoryWithoutCourse_IsNotReturnedOrReadForTags()
    {
        var legacy = Laboratory.Rehydrate(Guid.NewGuid(), "Lab legacy", LabStatus.Draft,
            CallerId.From(Teacher)!.Value, DateTimeOffset.UtcNow).Laboratory!;

        var (search, options) = CreateServices(new LegacyRepository(legacy), _membership,
            new FakeAccessDecision(), _publicContent, _metadata);

        _metadata.Items[legacy.Id] = LaboratoryMetadata.Create(
            legacy.Id,
            "Legacy objective",
            LaboratoryDifficulty.Easy,
            LaboratoryType.LogAnalysis,
            ["legacy-secret"]).Value!;

        Assert.That((await search.SearchAsync("lab", Teacher, CancellationToken.None, Filters(LaboratoryDifficulty.Easy))).Items, Is.Empty);
        Assert.That((await options.GetAsync(Teacher, CancellationToken.None)).Values["tags"], Is.Empty);
        Assert.That(_metadata.Reads, Is.Empty);
    }

    private sealed class LegacyRepository(Laboratory legacy) : ILaboratoryListing
    {
        public Task<IReadOnlyList<Laboratory>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Laboratory>>([legacy]);
    }

    [Test]
    public async Task MembershipFailure_StopsSearchAndOptionsWithoutReadingMetadata()
    {
        await AddAsync("Lab member", LaboratoryDifficulty.Easy);
        var (search, options) = CreateServices(_repository, new UnavailableMembership(),
            new FakeAccessDecision(), _publicContent, _metadata);

        LabSearchResult searchResult =
            await search.SearchAsync("lab", Teacher, CancellationToken.None, Filters(LaboratoryDifficulty.Easy));
        LabSearchFilterOptions optionsResult = await options.GetAsync(Teacher, CancellationToken.None);
        Assert.That(searchResult.Status, Is.EqualTo(LabSearchStatus.Unavailable));
        Assert.That(optionsResult.Status, Is.EqualTo(LabSearchStatus.Unavailable));
        Assert.That(_metadata.Reads, Is.Empty);
    }

    [TestCase(LabStatus.Archived, true)]
    [TestCase(LabStatus.Draft, false)]
    public async Task SearchAndOptions_ExcludeUnusablePublication(LabStatus status, bool matchingCourse)
    {
        var course = LabSearchTestContext.CourseId;
        var lab = Laboratory.Rehydrate(Guid.NewGuid(), course, "Working title", status,
            CallerId.From(Teacher)!.Value, DateTimeOffset.UtcNow).Laboratory!;
        await _repository.AddAsync(lab);
        var metadataResult = LaboratoryMetadata.Create(lab.Id, "Objective", LaboratoryDifficulty.Easy, LaboratoryType.LogAnalysis,["private"]);

        Assert.That(metadataResult.IsSuccess, Is.True);
        _metadata.Items[lab.Id] = metadataResult.Value!;
        _publicContent.Save(LabPublicContent.Create(lab.Id, matchingCourse ? course : Guid.NewGuid(), lab.CreatedBy,
            LabVisibilityState.Published, "Published title", "Objective", []).RequireSuccess());
        var student = new Caller("ana", PlatformRole.Student);

        var results = await _service.SearchAsync("Published", student, CancellationToken.None);
        var options = await _options.GetAsync(student, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(results.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(results.Items, Is.Empty);
            Assert.That(options.Status, Is.EqualTo(LabSearchStatus.Ok));
            Assert.That(options.Values["tags"], Is.Empty);
            Assert.That(_metadata.Reads, Is.Empty);
        });
    }

    private sealed class UnavailableMembership : ICourseMembership
    {
        public ValueTask<CourseRole> GetRoleAsync(Guid courseId, Guid userId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Membership unavailable.");
    }

    private Task<LabSearchResult> SearchAsync(string? query, LabSearchFilters filters) =>
        _service.SearchAsync(query, Teacher, CancellationToken.None, filters);

    private async Task<Laboratory> AddAsync(
        string title,
        LaboratoryDifficulty? difficulty = null,
        LaboratoryType type = LaboratoryType.LogAnalysis,
        string[]? tags = null,
        Caller? owner = null,
        Guid? courseId = null)
    {
        var lab = Laboratory.Create(
            courseId ?? LabSearchTestContext.CourseId,
            title,
            CallerId.From(owner ?? Teacher)!.Value).Laboratory!;
        await _repository.AddAsync(lab);

        if (difficulty is not null)
        {
            var result = LaboratoryMetadata.Restore(
                lab.Id,
                "Existing LAB-02 objective",
                difficulty.Value,
                type,
                tags ?? []);

            Assert.That(result.IsSuccess, Is.True);

            _metadata.Items[lab.Id] = result.Value!;
        }

        return lab;
    }

    private sealed record Caller(string? UserId, PlatformRole? Role) : IIdentityContext
    {
        public bool IsAuthenticated => true;
    }

    private sealed class MetadataStore : ILaboratoryMetadataReader
    {
        public Dictionary<Guid, LaboratoryMetadata> Items { get; } = [];
        public List<Guid> Reads { get; } = [];
        public Guid? FailOn { get; set; }
        public Action? OnRead { get; set; }

        public Task<LaboratoryMetadata?> GetAsync(Guid laboratoryId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Reads.Add(laboratoryId);
            OnRead?.Invoke();
            if (FailOn == laboratoryId) throw new InvalidOperationException("Metadata unavailable.");
            return Task.FromResult(Items.GetValueOrDefault(laboratoryId));
        }
    }
}
