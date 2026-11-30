using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotNet_Project.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWellbeingActionPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ActionPlanSuggestions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ChildProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    SuggestedTitle = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SuggestedDescription = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    SuggestedInstructions = table.Column<string>(type: "TEXT", maxLength: 1500, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    DurationMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    SuggestedFrequency = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Reasoning = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SourceContext = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    GeneratedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ReviewedByParentUserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true),
                    ConvertedActionPlanId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ActionPlanSuggestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ActionPlanSuggestions_ChildProfiles_ChildProfileId",
                        column: x => x.ChildProfileId,
                        principalTable: "ChildProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WellbeingActionPlans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ChildProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedByParentUserId = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Goal = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WellbeingActionPlans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WellbeingActionPlans_AspNetUsers_CreatedByParentUserId",
                        column: x => x.CreatedByParentUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WellbeingActionPlans_ChildProfiles_ChildProfileId",
                        column: x => x.ChildProfileId,
                        principalTable: "ChildProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WellbeingActionItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ActionPlanId = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Instructions = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    EstimatedDurationMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    RecurrenceType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    IsRequired = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WellbeingActionItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WellbeingActionItems_WellbeingActionPlans_ActionPlanId",
                        column: x => x.ActionPlanId,
                        principalTable: "WellbeingActionPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ActionItemCompletions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ActionItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ChildProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    OccurrenceDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Feedback = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    HelpfulnessRating = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ActionItemCompletions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ActionItemCompletions_ChildProfiles_ChildProfileId",
                        column: x => x.ChildProfileId,
                        principalTable: "ChildProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ActionItemCompletions_WellbeingActionItems_ActionItemId",
                        column: x => x.ActionItemId,
                        principalTable: "WellbeingActionItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ActionItemCompletions_ActionItemId_ChildProfileId_OccurrenceDate",
                table: "ActionItemCompletions",
                columns: new[] { "ActionItemId", "ChildProfileId", "OccurrenceDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ActionItemCompletions_ChildProfileId_Status",
                table: "ActionItemCompletions",
                columns: new[] { "ChildProfileId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ActionPlanSuggestions_ChildProfileId_Status_GeneratedAt",
                table: "ActionPlanSuggestions",
                columns: new[] { "ChildProfileId", "Status", "GeneratedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WellbeingActionItems_ActionPlanId_DisplayOrder",
                table: "WellbeingActionItems",
                columns: new[] { "ActionPlanId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_WellbeingActionPlans_ChildProfileId_Status",
                table: "WellbeingActionPlans",
                columns: new[] { "ChildProfileId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_WellbeingActionPlans_CreatedByParentUserId_Status",
                table: "WellbeingActionPlans",
                columns: new[] { "CreatedByParentUserId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ActionItemCompletions");

            migrationBuilder.DropTable(
                name: "ActionPlanSuggestions");

            migrationBuilder.DropTable(
                name: "WellbeingActionItems");

            migrationBuilder.DropTable(
                name: "WellbeingActionPlans");
        }
    }
}
