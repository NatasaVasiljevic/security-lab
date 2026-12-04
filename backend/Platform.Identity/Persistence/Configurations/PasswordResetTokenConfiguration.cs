using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Identity.Entities;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Persistence.Configurations;

internal sealed class PasswordResetTokenConfiguration
    : IEntityTypeConfiguration<PasswordResetToken>
{
    public void Configure(
        EntityTypeBuilder<PasswordResetToken> builder)
    {
        builder.ToTable(
            "password_reset_tokens",
            table =>
            {
                table.HasCheckConstraint(
                    "ck_password_reset_tokens_hash_format",
                    "char_length(token_hash) = 64 AND " +
                    "token_hash !~ '[^0-9A-F]'");

                table.HasCheckConstraint(
                    "ck_password_reset_tokens_valid_ids",
                    "id <> '00000000-0000-0000-0000-000000000000' " +
                    "AND user_id <> '00000000-0000-0000-0000-000000000000'");

                table.HasCheckConstraint(
                    "ck_password_reset_tokens_valid_lifetime",
                    "isfinite(created_at) AND " +
                    "isfinite(expires_at) AND " +
                    "expires_at > created_at");

                table.HasCheckConstraint(
                    "ck_password_reset_tokens_usage_state",
                    "(NOT is_used AND used_at = '-infinity'::timestamptz) " +
                    "OR (is_used AND used_at >= created_at " +
                    "AND used_at < expires_at)");
            });

        builder.HasKey(token => token.Id);

        builder.Property(token => token.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(token => token.UserId)
            .HasColumnName("user_id")
            .IsRequired();

        builder.Property(token => token.TokenHash)
            .HasColumnName("token_hash")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(token => token.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(token => token.ExpiresAt)
            .HasColumnName("expires_at")
            .IsRequired();

        builder.Property(token => token.IsUsed)
            .HasColumnName("is_used")
            .IsRequired();

        builder.Property(token => token.UsedAt)
            .HasColumnName("used_at")
            .IsRequired();

        builder.HasIndex(token => token.TokenHash)
            .IsUnique()
            .HasDatabaseName(
                "ux_password_reset_tokens_token_hash");

        builder.HasIndex(token => new
        {
            token.UserId,
            token.ExpiresAt
        })
        .HasDatabaseName(
            "ix_password_reset_tokens_user_expiry");

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(token => token.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}