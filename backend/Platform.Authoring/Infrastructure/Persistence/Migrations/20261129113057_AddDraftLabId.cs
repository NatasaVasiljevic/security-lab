using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Authoring.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDraftLabId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing drafts (created before KT2) get their stable LabId here, once, in three steps.
            // EF's default (an all-zero id for every row) would break the unique index as soon as two drafts exist.
            // 1. Add the column as nullable.
            migrationBuilder.AddColumn<Guid>(
                name: "LabId",
                schema: "authoring_drafts",
                table: "drafts",
                type: "uuid",
                nullable: true);

            // 2. Give every existing draft its own random LabId (gen_random_uuid() is built into PostgreSQL 13+).
            migrationBuilder.Sql(
                "UPDATE authoring_drafts.drafts SET \"LabId\" = gen_random_uuid() WHERE \"LabId\" IS NULL;");

            // 3. From now on a draft without a LabId is impossible.
            migrationBuilder.AlterColumn<Guid>(
                name: "LabId",
                schema: "authoring_drafts",
                table: "drafts",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_drafts_LabId",
                schema: "authoring_drafts",
                table: "drafts",
                column: "LabId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_drafts_LabId",
                schema: "authoring_drafts",
                table: "drafts");

            migrationBuilder.DropColumn(
                name: "LabId",
                schema: "authoring_drafts",
                table: "drafts");
        }
    }
}
