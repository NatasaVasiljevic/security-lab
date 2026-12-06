using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Identity.Migrations
{
    /// <inheritdoc />
    public partial class HardenMfaBackupCodeConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_codes_created_at",
                schema: "identity",
                table: "backup_codes",
                sql: "isfinite(created_at) AND created_at > TIMESTAMPTZ '0001-01-01 00:00:00+00' AND created_at <= TIMESTAMPTZ '9999-12-31 23:59:59.999999+00'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_codes_exclusive_state",
                schema: "identity",
                table: "backup_codes",
                sql: "NOT (is_used AND is_revoked)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_codes_hash_format",
                schema: "identity",
                table: "backup_codes",
                sql: "char_length(code_hash) = 64 AND code_hash !~ '[^0-9A-F]'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_codes_revocation_state",
                schema: "identity",
                table: "backup_codes",
                sql: "(NOT is_revoked AND revoked_at = '-infinity'::timestamptz) OR (is_revoked AND isfinite(revoked_at) AND revoked_at >= created_at AND revoked_at <= TIMESTAMPTZ '9999-12-31 23:59:59.999999+00')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_codes_usage_state",
                schema: "identity",
                table: "backup_codes",
                sql: "(NOT is_used AND used_at = '-infinity'::timestamptz) OR (is_used AND isfinite(used_at) AND used_at >= created_at AND used_at <= TIMESTAMPTZ '9999-12-31 23:59:59.999999+00')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_codes_valid_ids",
                schema: "identity",
                table: "backup_codes",
                sql: "id <> '00000000-0000-0000-0000-000000000000' AND user_id <> '00000000-0000-0000-0000-000000000000'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_codes_created_at",
                schema: "identity",
                table: "backup_codes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_codes_exclusive_state",
                schema: "identity",
                table: "backup_codes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_codes_hash_format",
                schema: "identity",
                table: "backup_codes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_codes_revocation_state",
                schema: "identity",
                table: "backup_codes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_codes_usage_state",
                schema: "identity",
                table: "backup_codes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_codes_valid_ids",
                schema: "identity",
                table: "backup_codes");
        }
    }
}
