using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Audit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IndexAccountLoginEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_audit_events_login_account_time_id",
                schema: "audit",
                table: "audit_events",
                columns: new[] { "resource_id", "occurred_at", "id" },
                descending: new[] { false, true, true },
                filter: "event_type = 'auth.login' AND resource_type = 'Account'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_audit_events_login_account_time_id",
                schema: "audit",
                table: "audit_events");
        }
    }
}
