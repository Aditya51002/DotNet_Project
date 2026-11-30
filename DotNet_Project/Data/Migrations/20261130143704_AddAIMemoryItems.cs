using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotNet_Project.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAIMemoryItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AIMemoryItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OwnerType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ChildProfileId = table.Column<int>(type: "INTEGER", nullable: true),
                    ParentUserId = table.Column<string>(type: "TEXT", nullable: true),
                    Category = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Key = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Confidence = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    SourceConversationId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RelevanceScore = table.Column<double>(type: "REAL", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AIMemoryItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AIMemoryItems_AspNetUsers_ParentUserId",
                        column: x => x.ParentUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AIMemoryItems_ChildProfiles_ChildProfileId",
                        column: x => x.ChildProfileId,
                        principalTable: "ChildProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AIMemoryItems_ChildProfileId",
                table: "AIMemoryItems",
                column: "ChildProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_AIMemoryItems_ExpiresAt",
                table: "AIMemoryItems",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_AIMemoryItems_OwnerType_ChildProfileId_Category",
                table: "AIMemoryItems",
                columns: new[] { "OwnerType", "ChildProfileId", "Category" });

            migrationBuilder.CreateIndex(
                name: "IX_AIMemoryItems_OwnerType_ParentUserId_Category",
                table: "AIMemoryItems",
                columns: new[] { "OwnerType", "ParentUserId", "Category" });

            migrationBuilder.CreateIndex(
                name: "IX_AIMemoryItems_ParentUserId",
                table: "AIMemoryItems",
                column: "ParentUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AIMemoryItems");
        }
    }
}
