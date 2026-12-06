using Microsoft.EntityFrameworkCore;
using Platform.LabLocalization.Domain;

namespace Platform.LabLocalization.Infrastructure.Persistence;

/// <summary>
/// LAB-07 translations in PostgreSQL, in their own schema and with their own migration history, so the module
/// never changes tables of another team. They live in the same database as the REV revisions
/// (ConnectionStrings:Laboratories), because a translation belongs to exactly one revision.
/// </summary>
public sealed class LabLocalizationDbContext(DbContextOptions<LabLocalizationDbContext> options) : DbContext(options)
{
    public const string SchemaName = "lab_localization";
    public const string TableName = "translations";

    public DbSet<LabTranslationRow> Translations => Set<LabTranslationRow>();

    /// <summary>The same options for the application, the design-time tools and the tests.</summary>
    public static DbContextOptions<LabLocalizationDbContext> CreateOptions(string connectionString) =>
        new DbContextOptionsBuilder<LabLocalizationDbContext>()
            .UseNpgsql(connectionString, postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", SchemaName))
            .Options;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SchemaName);
        var row = modelBuilder.Entity<LabTranslationRow>();
        row.ToTable(TableName, table =>
        {
            // The database repeats the domain rules, so a row written past the application is refused too.
            table.HasCheckConstraint("ck_translations_revision_id",
                "revision_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_translations_language", "language IN ('sr', 'en')");
            table.HasCheckConstraint("ck_translations_title", "length(btrim(title)) > 0");
        });
        // One translation per revision and language: a second one is a conflict, never an overwrite.
        row.HasKey(value => new { value.RevisionId, value.Language }).HasName("pk_translations");
        row.Property(value => value.RevisionId).HasColumnName("revision_id").ValueGeneratedNever();
        row.Property(value => value.Language).HasColumnName("language").HasMaxLength(2).IsRequired();
        row.Property(value => value.Title).HasColumnName("title")
            .HasMaxLength(Domain.LabLocalization.MaxTitleLength).IsRequired();
        row.Property(value => value.Description).HasColumnName("description")
            .HasMaxLength(Domain.LabLocalization.MaxDescriptionLength).IsRequired();
        row.Property(value => value.Instructions).HasColumnName("instructions")
            .HasMaxLength(Domain.LabLocalization.MaxInstructionsLength).IsRequired();
        row.Property(value => value.CreatedAt).HasColumnName("created_at");
    }

    internal static string ToCode(LabLanguage language) => language == LabLanguage.En ? "en" : "sr";
}
