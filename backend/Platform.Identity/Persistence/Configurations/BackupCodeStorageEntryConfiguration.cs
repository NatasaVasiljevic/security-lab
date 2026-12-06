using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Identity.Entities;

namespace Platform.Identity.Persistence.Configurations;

internal sealed class BackupCodeStorageEntryConfiguration
    : IEntityTypeConfiguration<BackupCodeStorageEntry>
{
    public void Configure(
        EntityTypeBuilder<BackupCodeStorageEntry> builder)
    {
        builder.ToTable(
            "backup_codes",
            PlatformIdentityDbContext.SchemaName,
            table =>
            {
                table.HasCheckConstraint(
                    "ck_backup_codes_valid_ids",
                    "id <> '00000000-0000-0000-0000-000000000000' AND " +
                    "user_id <> '00000000-0000-0000-0000-000000000000'");

                table.HasCheckConstraint(
                    "ck_backup_codes_hash_format",
                    "char_length(code_hash) = 64 AND code_hash !~ '[^0-9A-F]'");

                table.HasCheckConstraint(
                    "ck_backup_codes_created_at",
                    "isfinite(created_at) AND " +
                    "created_at > TIMESTAMPTZ '0001-01-01 00:00:00+00' AND " +
                    "created_at <= TIMESTAMPTZ '9999-12-31 23:59:59.999999+00'");

                table.HasCheckConstraint(
                    "ck_backup_codes_usage_state",
                    "(NOT is_used AND used_at = '-infinity'::timestamptz) OR " +
                    "(is_used AND isfinite(used_at) AND used_at >= created_at AND " +
                    "used_at <= TIMESTAMPTZ '9999-12-31 23:59:59.999999+00')");

                table.HasCheckConstraint(
                    "ck_backup_codes_revocation_state",
                    "(NOT is_revoked AND revoked_at = '-infinity'::timestamptz) OR " +
                    "(is_revoked AND isfinite(revoked_at) AND revoked_at >= created_at AND " +
                    "revoked_at <= TIMESTAMPTZ '9999-12-31 23:59:59.999999+00')");

                table.HasCheckConstraint(
                    "ck_backup_codes_exclusive_state",
                    "NOT (is_used AND is_revoked)");
            });

        builder.HasKey(entry => entry.Id);

        builder.Property(entry => entry.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(entry => entry.UserId)
            .HasColumnName("user_id")
            .IsRequired();

        builder.Property(entry => entry.CodeHash)
            .HasColumnName("code_hash")
            .HasMaxLength(64)
            .IsUnicode(false)
            .IsRequired();

        builder.Property(entry => entry.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(entry => entry.IsUsed)
            .HasColumnName("is_used")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(entry => entry.UsedAt)
            .HasColumnName("used_at")
            .IsRequired();

        builder.Property(entry => entry.IsRevoked)
            .HasColumnName("is_revoked")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(entry => entry.RevokedAt)
            .HasColumnName("revoked_at")
            .IsRequired();

        builder.HasIndex(entry => new
            {
                entry.UserId,
                entry.CodeHash
            })
            .IsUnique()
            .HasDatabaseName(
                "ix_backup_codes_user_id_code_hash");

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(entry => entry.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
