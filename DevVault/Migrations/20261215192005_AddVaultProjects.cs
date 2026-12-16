using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevVault.Migrations
{
    /// <inheritdoc />
    public partial class AddVaultProjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExecutiveSummary",
                table: "SavedReleases",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "SavedReleases",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "Tags",
                table: "SavedReleases",
                type: "text[]",
                nullable: false,
                defaultValueSql: "ARRAY[]::text[]");

            migrationBuilder.CreateTable(
                name: "Projects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TechStack = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NameKey = table.Column<string>(type: "text", nullable: true, computedColumnSql: "lower(\"Name\")", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Projects", x => x.Id);
                    table.UniqueConstraint("AK_Projects_UserId_Id", x => new { x.UserId, x.Id });
                    table.CheckConstraint("CK_Projects_Color", "\"Color\" IS NULL OR \"Color\" ~ '^#[a-fA-F0-9]{6}$'");
                    table.CheckConstraint("CK_Projects_Name", "length(btrim(\"Name\")) > 0 AND \"Name\" = btrim(\"Name\") AND lower(\"Name\") <> 'general'");
                    table.ForeignKey(
                        name: "FK_Projects_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SavedReleases_UserId_ProjectId_CreatedAt",
                table: "SavedReleases",
                columns: new[] { "UserId", "ProjectId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Projects_UserId_NameKey",
                table: "Projects",
                columns: new[] { "UserId", "NameKey" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SavedReleases_Projects_UserId_ProjectId",
                table: "SavedReleases",
                columns: new[] { "UserId", "ProjectId" },
                principalTable: "Projects",
                principalColumns: new[] { "UserId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SavedReleases_Projects_UserId_ProjectId",
                table: "SavedReleases");

            migrationBuilder.DropTable(
                name: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_SavedReleases_UserId_ProjectId_CreatedAt",
                table: "SavedReleases");

            migrationBuilder.DropColumn(
                name: "ExecutiveSummary",
                table: "SavedReleases");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "SavedReleases");

            migrationBuilder.DropColumn(
                name: "Tags",
                table: "SavedReleases");
        }
    }
}
