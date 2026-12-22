using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AiPulse.Migrations.Productivity
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BookmarkAnnotations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Link = table.Column<string>(type: "TEXT", nullable: false),
                    Tags = table.Column<string>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookmarkAnnotations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BookmarkCollectionEntries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CollectionId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Link = table.Column<string>(type: "TEXT", nullable: false),
                    AddedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookmarkCollectionEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BookmarkCollections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookmarkCollections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedSearchHits",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RuleId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    LinkHash = table.Column<string>(type: "TEXT", nullable: false),
                    Link = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    SourceName = table.Column<string>(type: "TEXT", nullable: false),
                    Notified = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedSearchHits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedSearchRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Keywords = table.Column<string>(type: "TEXT", nullable: false),
                    Tags = table.Column<string>(type: "TEXT", nullable: false),
                    Sources = table.Column<string>(type: "TEXT", nullable: false),
                    AlertEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    WebhookEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    AlertsSinceUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastAlertUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedSearchRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UserProductivitySettings",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    DigestOptIn = table.Column<bool>(type: "INTEGER", nullable: false),
                    DigestLastSentUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DigestNonce = table.Column<string>(type: "TEXT", nullable: false),
                    OnboardingDismissed = table.Column<bool>(type: "INTEGER", nullable: false),
                    OnboardingManualSteps = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserProductivitySettings", x => x.UserId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BookmarkAnnotations_User_Link",
                table: "BookmarkAnnotations",
                columns: new[] { "UserId", "Link" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BookmarkCollectionEntries_Collection_Link",
                table: "BookmarkCollectionEntries",
                columns: new[] { "CollectionId", "Link" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BookmarkCollectionEntries_UserId",
                table: "BookmarkCollectionEntries",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_BookmarkCollections_UserId",
                table: "BookmarkCollections",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SavedSearchHits_Rule_Link",
                table: "SavedSearchHits",
                columns: new[] { "RuleId", "LinkHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SavedSearchHits_User_Created",
                table: "SavedSearchHits",
                columns: new[] { "UserId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SavedSearchRules_UserId",
                table: "SavedSearchRules",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BookmarkAnnotations");

            migrationBuilder.DropTable(
                name: "BookmarkCollectionEntries");

            migrationBuilder.DropTable(
                name: "BookmarkCollections");

            migrationBuilder.DropTable(
                name: "SavedSearchHits");

            migrationBuilder.DropTable(
                name: "SavedSearchRules");

            migrationBuilder.DropTable(
                name: "UserProductivitySettings");
        }
    }
}
