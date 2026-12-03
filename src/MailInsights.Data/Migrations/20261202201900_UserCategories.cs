using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MailInsights.Data.Migrations
{
    /// <summary>
    /// Categories become user-defined rows. Creates only the system category Other and resets every existing
    /// classification to Other + Pending review (reasons CategoryReset and CategoryReset:&lt;old name&gt;).
    /// Down is one-way: all rows map back to the old Other value.
    /// </summary>
    public partial class UserCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    CategorySetupChoice = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    CategorySetupAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Categories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false, collation: "NOCASE"),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Color = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExtractionType = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    IsSystem = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Categories", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "AppStates",
                columns: new[] { "Id", "CategorySetupAt", "CategorySetupChoice" },
                values: new object[] { 1, null, null });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Id", "Color", "CreatedAt", "DeletedAt", "Description", "ExtractionType", "IsActive", "IsSystem", "Name", "SortOrder", "UpdatedAt" },
                values: new object[] { 1, "#6b7280", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), null, "Anything that fits no other category: personal mail, notifications, phishing and spam that match none of the categories above.", "None", true, true, "Other", 0, new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) });

            migrationBuilder.AddColumn<int>(
                name: "CategoryId",
                table: "Classifications",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "OriginalCategoryId",
                table: "Classifications",
                type: "INTEGER",
                nullable: true);

            // Every classification made before categories became user-defined moves to Other and to the review
            // queue, with its old category as a hint ("CategoryReset:Purchases"). Only Other exists afterwards:
            // nothing else is created without the user's choice. Purchase and Statement rows are kept, so a
            // correction to a category with that extraction starts from the extracted values.
            migrationBuilder.Sql(
                """
                UPDATE "Classifications"
                SET "CategoryId" = 1,
                    "OriginalCategoryId" = NULL,
                    "ReviewReasons" = json_insert(
                        json_insert(COALESCE(NULLIF("ReviewReasons", ''), '[]'), '$[#]', 'CategoryReset'),
                        '$[#]', 'CategoryReset:' || "Category"),
                    "NeedsReview" = 1,
                    "ReviewStatus" = 'Pending',
                    "ReviewedAt" = NULL,
                    "Version" = "Version" + 1;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Classifications_Category_NeedsReview",
                table: "Classifications");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "Classifications");

            migrationBuilder.DropColumn(
                name: "OriginalCategory",
                table: "Classifications");

            migrationBuilder.CreateIndex(
                name: "IX_Classifications_CategoryId_NeedsReview",
                table: "Classifications",
                columns: new[] { "CategoryId", "NeedsReview" });

            migrationBuilder.CreateIndex(
                name: "IX_Classifications_OriginalCategoryId",
                table: "Classifications",
                column: "OriginalCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_IsActive_SortOrder",
                table: "Categories",
                columns: new[] { "IsActive", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_Categories_Name",
                table: "Categories",
                column: "Name",
                unique: true,
                filter: "\"DeletedAt\" IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Classifications_Categories_CategoryId",
                table: "Classifications",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Classifications_Categories_OriginalCategoryId",
                table: "Classifications",
                column: "OriginalCategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // One-way: user categories have no enum value, so every row goes back to the old "Other".
            // Written as SQL because EF's SQLite table rebuild would run after dropping Categories, which the
            // foreign keys forbid. Classifications is rebuilt first (it is the child), then Categories is dropped.
            migrationBuilder.Sql(
                """
                CREATE TABLE "ef_temp_Classifications" (
                    "EmailId" TEXT NOT NULL CONSTRAINT "PK_Classifications" PRIMARY KEY,
                    "Category" TEXT NOT NULL,
                    "ClassifiedAt" TEXT NOT NULL,
                    "Confidence" REAL NOT NULL,
                    "MatchedRules" TEXT NOT NULL,
                    "ModelName" TEXT NULL,
                    "NeedsReview" INTEGER NOT NULL,
                    "OriginalCategory" TEXT NULL,
                    "PromptVersion" TEXT NULL,
                    "ReviewReasons" TEXT NOT NULL,
                    "ReviewStatus" TEXT NOT NULL,
                    "ReviewedAt" TEXT NULL,
                    "Source" TEXT NOT NULL,
                    "Version" INTEGER NOT NULL,
                    CONSTRAINT "FK_Classifications_Emails_EmailId" FOREIGN KEY ("EmailId") REFERENCES "Emails" ("Id") ON DELETE CASCADE
                );
                INSERT INTO "ef_temp_Classifications" ("EmailId", "Category", "ClassifiedAt", "Confidence", "MatchedRules", "ModelName", "NeedsReview", "OriginalCategory", "PromptVersion", "ReviewReasons", "ReviewStatus", "ReviewedAt", "Source", "Version")
                SELECT "EmailId", 'Other', "ClassifiedAt", "Confidence", "MatchedRules", "ModelName", "NeedsReview", NULL, "PromptVersion", "ReviewReasons", "ReviewStatus", "ReviewedAt", "Source", "Version"
                FROM "Classifications";
                DROP TABLE "Classifications";
                ALTER TABLE "ef_temp_Classifications" RENAME TO "Classifications";
                CREATE INDEX "IX_Classifications_Category_NeedsReview" ON "Classifications" ("Category", "NeedsReview");
                CREATE INDEX "IX_Classifications_ReviewStatus" ON "Classifications" ("ReviewStatus");
                DROP TABLE "AppStates";
                DROP TABLE "Categories";
                """);
        }
    }
}
