using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Team21.Acc.Core.Groups;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// ACC-06 removal of a group member under concurrency, at the persistence level (M2-01).
/// <para>
/// IsDeleted is a concurrency token, so a removal is sent as UPDATE ... WHERE "IsDeleted" = false and
/// a stale second removal affects no row. SQLite runs that real relational UPDATE; it does not prove
/// PostgreSQL row locking under READ COMMITTED, which stays a follow-up against a real database.
/// </para>
/// </summary>
public class GroupMemberPersistenceTests
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<GroupsDbContext> _options = null!;

    [SetUp]
    public async Task CreateDatabase()
    {
        // Only GroupMembers rows are written; Group's xmin row version has no SQLite equivalent,
        // so the foreign key to Groups is left off instead of seeding a group.
        _connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<GroupsDbContext>().UseSqlite(_connection).Options;
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();
    }

    [TearDown]
    public async Task CloseDatabase() => await _connection.DisposeAsync();

    [Test]
    public void IsDeletedIsConcurrencyTokenOfGroupMember()
    {
        using var db = NewContext();
        var property = db.Model.FindEntityType(typeof(GroupMember))!.FindProperty(nameof(GroupMember.IsDeleted));

        Assert.That(property!.IsConcurrencyToken, Is.True);
    }

    [Test]
    public async Task StaleRemovalCannotOverwriteFirstRemoval()
    {
        var member = await InsertMemberAsync();
        await using var first = NewContext();
        await using var second = NewContext();
        var a = await first.GroupMembers.SingleAsync(m => m.Id == member.Id);
        var b = await second.GroupMembers.SingleAsync(m => m.Id == member.Id);
        var firstActor = Guid.NewGuid();
        MarkRemoved(a, firstActor);
        await first.SaveChangesAsync();
        MarkRemoved(b, Guid.NewGuid());

        Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () => await second.SaveChangesAsync());

        await using var check = NewContext();
        var stored = await check.GroupMembers
            .IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
            .SingleAsync();
        Assert.Multiple(() =>
        {
            Assert.That(stored.IsDeleted, Is.True);
            Assert.That(stored.DeletedBy, Is.EqualTo(firstActor));
            Assert.That(stored.UpdatedBy, Is.EqualTo(firstActor));
        });
    }

    // The token is model metadata only: no column changes, so no new migration is needed
    [Test]
    public void PostgreSqlMigrationsStillMatchModel()
    {
        var options = new DbContextOptionsBuilder<GroupsDbContext>();
        options.UseTeamNpgsql("Host=localhost;Database=unused;Username=unused", GroupsDbContext.SchemaName);
        using var db = new GroupsDbContext(options.Options);

        Assert.That(db.Database.HasPendingModelChanges(), Is.False);
        Assert.That(db.Database.GetMigrations(), Is.EqualTo(new[] { "20261101210238_AddGroups" }));
        var sql = db.GetService<IMigrator>().GenerateScript();
        Assert.That(sql, Does.Contain("CREATE TABLE groups.\"GroupMembers\""));
    }

    // T3. The migrations snapshot must describe the same model as the code. HasPendingModelChanges only
    // compares the relational schema, so a concurrency token missing from the snapshot (M2-01) would go
    // unnoticed there; this compares every property's EF facets directly.
    [Test]
    public void MigrationsSnapshotMatchesRuntimeModelForEveryProperty()
    {
        var options = new DbContextOptionsBuilder<GroupsDbContext>();
        options.UseTeamNpgsql("Host=localhost;Database=unused;Username=unused", GroupsDbContext.SchemaName);
        using var db = new GroupsDbContext(options.Options);
        var runtime = db.GetService<IDesignTimeModel>().Model;
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;

        // The snapshot stores a converted property by its provider type (an enum saved as text is a
        // string there), so the stored type is compared, not the entity's CLR type
        static string StoredType(IReadOnlyProperty property)
        {
            var type = property.GetValueConverter()?.ProviderClrType ?? property.GetProviderClrType() ?? property.ClrType;
            return (Nullable.GetUnderlyingType(type) ?? type).Name;
        }

        static string[] Facets(IReadOnlyModel model) =>
        [
            .. model.GetEntityTypes()
                .SelectMany(entity => entity.GetProperties().Select(property =>
                    $"{entity.Name}.{property.Name}: concurrency={property.IsConcurrencyToken} " +
                    $"nullable={property.IsNullable} generated={property.ValueGenerated} " +
                    $"stored={StoredType(property)}"))
                .Order(StringComparer.Ordinal)
        ];

        Assert.That(Facets(snapshot), Is.EqualTo(Facets(runtime)));
        var isDeleted = snapshot.FindEntityType(typeof(GroupMember).FullName!)!.FindProperty(nameof(GroupMember.IsDeleted))!;
        Assert.That(isDeleted.IsConcurrencyToken, Is.True);
    }

    private GroupsDbContext NewContext() => new(_options);

    private async Task<GroupMember> InsertMemberAsync()
    {
        await using var db = NewContext();
        var member = new GroupMember { GroupId = Guid.NewGuid(), UserId = Guid.NewGuid(), CreatedBy = Guid.NewGuid() };
        db.GroupMembers.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    private static void MarkRemoved(GroupMember member, Guid actor)
    {
        member.IsDeleted = true;
        member.DeletedAt = DateTime.UtcNow;
        member.DeletedBy = actor;
        member.UpdatedBy = actor;
    }
}
