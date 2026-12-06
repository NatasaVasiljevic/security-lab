using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.LabLocalization.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreateLabTranslations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "lab_localization");

            migrationBuilder.CreateTable(
                name: "translations",
                schema: "lab_localization",
                columns: table => new
                {
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    instructions = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_translations", x => new { x.revision_id, x.language });
                    table.CheckConstraint("ck_translations_language", "language IN ('sr', 'en')");
                    table.CheckConstraint("ck_translations_revision_id", "revision_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_translations_title", "length(btrim(title)) > 0");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "translations",
                schema: "lab_localization");
        }
    }
}
