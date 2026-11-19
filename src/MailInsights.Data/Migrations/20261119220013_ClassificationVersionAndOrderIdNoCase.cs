using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MailInsights.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClassificationVersionAndOrderIdNoCase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Order ids become case-insensitive. Rows that only differ in case would break the unique index while the
            // table is rebuilt, so the later copy of each such order is flagged as a duplicate first (it stops counting).
            migrationBuilder.Sql(
                """
                UPDATE "Purchases" SET "IsDuplicate" = 1
                WHERE "OrderId" IS NOT NULL AND "IsDuplicate" = 0
                  AND EXISTS (
                    SELECT 1 FROM "Purchases" AS p2
                    WHERE p2."IsDuplicate" = 0 AND p2."OrderId" IS NOT NULL AND p2."Id" < "Purchases"."Id"
                      AND p2."Merchant" = "Purchases"."Merchant" COLLATE NOCASE
                      AND p2."OrderId" = "Purchases"."OrderId" COLLATE NOCASE);
                """);

            migrationBuilder.AlterColumn<string>(
                name: "OrderId",
                table: "Purchases",
                type: "TEXT",
                nullable: true,
                collation: "NOCASE",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldNullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "Classifications",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Version",
                table: "Classifications");

            migrationBuilder.AlterColumn<string>(
                name: "OrderId",
                table: "Purchases",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldNullable: true,
                oldCollation: "NOCASE");
        }
    }
}
