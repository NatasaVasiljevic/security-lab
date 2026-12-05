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
            PlatformIdentityDbContext.SchemaName);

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