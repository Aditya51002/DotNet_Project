using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotNet_Project.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyWellbeingReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DailyWellbeingReports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ChildProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    ReportDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ChildReportJson = table.Column<string>(type: "TEXT", nullable: false),
                    ParentSummaryJson = table.Column<string>(type: "TEXT", nullable: false),
                    EvidenceSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    DataCoverageJson = table.Column<string>(type: "TEXT", nullable: false),
                    GenerationStatus = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    GeneratedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastAttemptedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PromptVersion = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ModelName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ErrorCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyWellbeingReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DailyWellbeingReports_ChildProfiles_ChildProfileId",
                        column: x => x.ChildProfileId,
                        principalTable: "ChildProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DailyWellbeingReports_ChildProfileId_ReportDate",
                table: "DailyWellbeingReports",
                columns: new[] { "ChildProfileId", "ReportDate" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DailyWellbeingReports");
        }
    }
}
