using Platform.Authoring.Tests.Fakes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Authoring.Application;
using Platform.Authoring.Composition;
using Platform.Authoring.Domain;
using Platform.Authoring.Infrastructure;
using Platform.Authoring.Infrastructure.Persistence;
using Platform.Authoring.Tests.Support;

namespace Platform.Authoring.Tests.Persistence;

/// <summary>
/// AUT-01 / AUT-06 storage tests against a real PostgreSQL. They are skipped unless
/// AUTHORING_TEST_CONNECTION_STRING is set (same convention as the Audit tests), so CI without a database stays green.
/// Each test uses fresh random ids, so the tests need no cleanup and can share one database.
/// </summary>
[TestFixture]
[Category("AuthoringPostgres")]
public sealed class PostgresDraftRepositoryTests
{
    private string _connectionString = null!;
    private readonly Guid _owner = Guid.NewGuid();

    [OneTimeSetUp]
    public async Task MigrateDatabase()
    {
        var configured = Environment.GetEnvironmentVariable("AUTHORING_TEST_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(configured))
        {
            Assert.Ignore("Set AUTHORING_TEST_CONNECTION_STRING to run the Authoring storage tests against PostgreSQL.");
            return;
        }

        _connectionString = new NpgsqlConnectionStringBuilder(configured) { Pooling = false }.ConnectionString;
        await AuthoringPersistenceExtensions.MigrateAuthoringDatabaseAsync(_connectionString);
    }

    // A new context per operation, like one per HTTP request: nothing is served from a cache.
    private AuthoringDbContext OpenContext() => new(new DbContextOptionsBuilder<AuthoringDbContext>()
        .UseNpgsql(_connectionString, p => p.MigrationsHistoryTable("__EFMigrationsHistory", AuthoringDbContext.Schema))
        .Options);

    private static LabContent Content(string title = "Lab one", string goal = "Goal") =>
        LabContent.Create(title, goal, LabType.AccessControl).Value();

    private async Task<LabDraft> AddNewDraftAsync(LabContent? content = null, Guid? source = null)
    {
        var draft = LabDraft.Create(Guid.NewGuid(), _owner, content ?? Content(), source).Value();
        await using var db = OpenContext();
        (await new PostgresDraftRepository(db).AddAsync(draft)).AssertSuccess();
        return draft;
    }

    private async Task<AuthoringResult<LabDraft>> ReadResultAsync(Guid id)
    {
        await using var db = OpenContext();
        return await new PostgresDraftRepository(db).GetAsync(id);
    }

    // The stored draft, or null when there is none.
    private async Task<LabDraft?> ReadAsync(Guid id) =>
        await ReadResultAsync(id) is AuthoringResult<LabDraft>.Success { value: var draft } ? draft : null;

    [Test]
    public async Task A_stored_draft_is_read_back_unchanged_by_a_new_context()
    {
        var source = BuiltInTemplates.LogAnalysisId;
        var draft = await AddNewDraftAsync(LabContent.Create("Stored lab", "Line one\nLine two", LabType.LogAnalysis).Value(), source);

        var read = await ReadAsync(draft.Id);

        Assert.That(read, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(read!.OwnerId, Is.EqualTo(_owner));
            Assert.That(read.SourceTemplateId, Is.EqualTo(source));
            Assert.That(read.Status, Is.EqualTo(DraftStatus.Draft));
            Assert.That(read.Version, Is.EqualTo(1));
            Assert.That(read.Content, Is.EqualTo(draft.Content));
        }
    }

    [Test]
    public async Task An_unknown_draft_is_NOT_FOUND()
    {
        Assert.That((await ReadResultAsync(Guid.NewGuid())).Code(), Is.EqualTo(AuthoringErrorCodes.NotFound));
    }

    [Test]
    public async Task Adding_an_existing_id_is_CONFLICT_and_keeps_the_stored_draft()
    {
        var draft = await AddNewDraftAsync(Content("Original"));
        var duplicate = LabDraft.Create(draft.Id, Guid.NewGuid(), Content("Overwrite attempt")).Value();

        await using var db = OpenContext();
        var result = await new PostgresDraftRepository(db).AddAsync(duplicate);

        Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.Conflict));
        var read = await ReadAsync(draft.Id);
        Assert.That(read!.Content.Title, Is.EqualTo("Original"));
        Assert.That(read.OwnerId, Is.EqualTo(_owner));
    }

    [Test]
    public async Task Saving_with_the_current_version_stores_the_change_and_bumps_the_version()
    {
        var draft = await AddNewDraftAsync();
        var loaded = (await ReadAsync(draft.Id))!;
        Assert.That(loaded.Edit(Content("Edited", "New goal"), expectedVersion: 1).Value(), Is.True);

        await using (var db = OpenContext())
            (await new PostgresDraftRepository(db).SaveAsync(loaded, previousVersion: 1)).AssertSuccess();

        var read = (await ReadAsync(draft.Id))!;
        Assert.That(read.Version, Is.EqualTo(2));
        Assert.That(read.Content.Title, Is.EqualTo("Edited"));
        Assert.That(read.Content.Goal, Is.EqualTo("New goal"));
    }

    [Test]
    public async Task A_stale_save_is_CONFLICT_and_does_not_overwrite_newer_work()
    {
        var draft = await AddNewDraftAsync();
        var first = (await ReadAsync(draft.Id))!;
        var second = (await ReadAsync(draft.Id))!;
        first.Edit(Content("First editor"), 1).Value();
        second.Edit(Content("Second editor"), 1).Value();

        await using (var db = OpenContext())
            (await new PostgresDraftRepository(db).SaveAsync(first, 1)).AssertSuccess();

        await using var db2 = OpenContext();
        var result = await new PostgresDraftRepository(db2).SaveAsync(second, 1);

        Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.Conflict));
        Assert.That((await ReadAsync(draft.Id))!.Content.Title, Is.EqualTo("First editor"));
    }

    [Test]
    public async Task Two_simultaneous_saves_of_the_same_version_let_exactly_one_win()
    {
        var draft = await AddNewDraftAsync();
        var a = (await ReadAsync(draft.Id))!;
        var b = (await ReadAsync(draft.Id))!;
        a.Edit(Content("Writer A"), 1).Value();
        b.Edit(Content("Writer B"), 1).Value();

        async Task<bool> TrySave(LabDraft d)
        {
            await using var db = OpenContext();
            var result = await new PostgresDraftRepository(db).SaveAsync(d, 1);
            if (result is AuthoringResult.Success) return true;
            Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.Conflict));
            return false;
        }

        var results = await Task.WhenAll(TrySave(a), TrySave(b));

        Assert.That(results.Count(won => won), Is.EqualTo(1));
        Assert.That((await ReadAsync(draft.Id))!.Version, Is.EqualTo(2));
    }

    [Test]
    public async Task Saving_a_draft_that_does_not_exist_is_NOT_FOUND_and_stores_nothing()
    {
        var ghost = LabDraft.Create(Guid.NewGuid(), _owner, Content()).Value();
        ghost.Edit(Content("Changed"), 1).Value();

        await using var db = OpenContext();
        var result = await new PostgresDraftRepository(db).SaveAsync(ghost, 1);

        Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.NotFound));
        Assert.That(await ReadAsync(ghost.Id), Is.Null);
    }

    [Test]
    public async Task Copying_a_template_stores_a_new_owned_draft_and_leaves_the_template_unchanged()
    {
        var templates = new BuiltInTemplateRepository();
        var before = await templates.GetAsync(BuiltInTemplates.AccessControlId);

        LabDraft copy;
        await using (var db = OpenContext())
        {
            var service = new DraftService(new PostgresDraftRepository(db), templates, new AllowEveryone(), FakeLaboratoryDirectory.AllowAll());
            copy = (await service.CreateDraftFromTemplateAsync(_owner, BuiltInTemplates.AccessControlId, Guid.NewGuid())).Value();
        }

        var read = (await ReadAsync(copy.Id))!;
        var after = await templates.GetAsync(BuiltInTemplates.AccessControlId);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(copy.Id, Is.Not.EqualTo(BuiltInTemplates.AccessControlId));
            Assert.That(read.OwnerId, Is.EqualTo(_owner));
            Assert.That(read.SourceTemplateId, Is.EqualTo(BuiltInTemplates.AccessControlId));
            Assert.That(read.Content, Is.EqualTo(before!.Content));
            Assert.That(after, Is.SameAs(before));
        }
    }

    [Test]
    public async Task A_denied_copy_stores_nothing()
    {
        var rowsBefore = await CountRowsAsync();

        await using (var db = OpenContext())
        {
            var service = new DraftService(new PostgresDraftRepository(db), new BuiltInTemplateRepository(), new DenyEveryone(), FakeLaboratoryDirectory.AllowAll());
            var result = await service.CreateDraftFromTemplateAsync(Guid.NewGuid(), BuiltInTemplates.AccessControlId, Guid.NewGuid());
            Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.Forbidden));
        }

        Assert.That(await CountRowsAsync(), Is.EqualTo(rowsBefore));
    }

    [Test]
    public async Task The_lab_id_is_stored_and_read_back()
    {
        var draft = await AddNewDraftAsync();

        var read = (await ReadAsync(draft.Id))!;

        Assert.That(read.LabId, Is.EqualTo(draft.LabId));
        Assert.That(read.LabId, Is.Not.EqualTo(Guid.Empty).And.Not.EqualTo(read.Id));
    }

    [Test]
    public async Task The_lab_id_survives_edits_saved_in_the_database()
    {
        var draft = await AddNewDraftAsync();
        for (var version = 1; version <= 3; version++)
        {
            var loaded = (await ReadAsync(draft.Id))!;
            Assert.That(loaded.Edit(Content($"Edit {version}"), version).Value(), Is.True);
            await using var db = OpenContext();
            (await new PostgresDraftRepository(db).SaveAsync(loaded, version)).AssertSuccess();
        }

        var read = (await ReadAsync(draft.Id))!;

        Assert.That(read.Version, Is.EqualTo(4));
        Assert.That(read.LabId, Is.EqualTo(draft.LabId));
    }

    [Test]
    public async Task Two_drafts_cannot_share_a_lab_id()
    {
        var first = await AddNewDraftAsync();
        var second = LabDraft.Create(Guid.NewGuid(), _owner, Content("Second"), labId: first.LabId).Value();

        await using var db = OpenContext();
        var result = await new PostgresDraftRepository(db).AddAsync(second);

        Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.Conflict));
        Assert.That(await ReadAsync(second.Id), Is.Null);
    }

    [Test]
    public async Task Two_copies_of_one_template_get_different_lab_ids()
    {
        var templates = new BuiltInTemplateRepository();
        LabDraft first, second;
        await using (var db = OpenContext())
        {
            var service = new DraftService(new PostgresDraftRepository(db), templates, new AllowEveryone(), FakeLaboratoryDirectory.AllowAll());
            first = (await service.CreateDraftFromTemplateAsync(_owner, BuiltInTemplates.SecureConfigurationId, Guid.NewGuid())).Value();
            second = (await service.CreateDraftFromTemplateAsync(_owner, BuiltInTemplates.SecureConfigurationId, Guid.NewGuid())).Value();
        }

        Assert.That(first.LabId, Is.Not.EqualTo(second.LabId));
        Assert.That((await ReadAsync(first.Id))!.LabId, Is.EqualTo(first.LabId));
        Assert.That((await ReadAsync(second.Id))!.LabId, Is.EqualTo(second.LabId));
    }

    [Test]
    public async Task Listing_returns_only_the_owners_drafts_in_a_stable_order()
    {
        var me = Guid.NewGuid();
        var someoneElse = Guid.NewGuid();
        var mine = new List<LabDraft>();
        for (var i = 0; i < 3; i++)
        {
            var d = LabDraft.Create(Guid.NewGuid(), me, Content($"Mine {i}")).Value();
            await using var db = OpenContext();
            (await new PostgresDraftRepository(db).AddAsync(d)).AssertSuccess();
            mine.Add(d);
        }
        var foreign = LabDraft.Create(Guid.NewGuid(), someoneElse, Content("Not mine")).Value();
        await using (var db = OpenContext())
            (await new PostgresDraftRepository(db).AddAsync(foreign)).AssertSuccess();

        IReadOnlyList<LabDraft> list, again;
        await using (var db = OpenContext())
            list = (await new PostgresDraftRepository(db).ListByOwnerAsync(me)).Value();
        await using (var db = OpenContext())
            again = (await new PostgresDraftRepository(db).ListByOwnerAsync(me)).Value();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(list.Select(d => d.Id), Is.EquivalentTo(mine.Select(d => d.Id)));
            Assert.That(again.Select(d => d.Id), Is.EqualTo(list.Select(d => d.Id)), "the order must be the same on every call");
            Assert.That(list.Select(d => d.LabId), Is.EquivalentTo(mine.Select(d => d.LabId)));
            Assert.That(list.All(d => d.OwnerId == me), Is.True);
            Assert.That(list.Any(d => d.Id == foreign.Id), Is.False);
        }
    }

    [Test]
    public async Task Listing_for_an_owner_without_drafts_is_empty()
    {
        await using var db = OpenContext();

        var list = (await new PostgresDraftRepository(db).ListByOwnerAsync(Guid.NewGuid())).Value();

        Assert.That(list, Is.Empty);
    }

    [Test]
    public async Task Drafts_are_still_there_after_the_connection_pool_is_cleared()
    {
        // Stands in for an application restart: no connection and no context from before is reused.
        var draft = await AddNewDraftAsync(Content("Survives restart"));
        NpgsqlConnection.ClearAllPools();

        var read = await ReadAsync(draft.Id);

        Assert.That(read, Is.Not.Null);
        Assert.That(read!.Content.Title, Is.EqualTo("Survives restart"));
        Assert.That(read.LabId, Is.EqualTo(draft.LabId));
    }

    private async Task<int> CountRowsAsync()
    {
        await using var db = OpenContext();
        return await db.Drafts.CountAsync();
    }

    private sealed class AllowEveryone : IAuthoringAccess
    {
        public bool IsAllowed(Guid actorId, AuthoringAction action, Guid? resourceId) => actorId != Guid.Empty;
    }

    private sealed class DenyEveryone : IAuthoringAccess
    {
        public bool IsAllowed(Guid actorId, AuthoringAction action, Guid? resourceId) => false;
    }
}
