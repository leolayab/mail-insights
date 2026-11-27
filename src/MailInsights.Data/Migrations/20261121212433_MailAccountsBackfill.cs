using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MailInsights.Data.Migrations
{
    /// <inheritdoc />
    public partial class MailAccountsBackfill : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Rows saved before Phase 6b all came from the Json demo mailbox: attach them to it, and copy each
            // NewEmails run's watermark into a per-account row so the demo mailbox continues where it stopped.
            migrationBuilder.Sql(
                """
                UPDATE "Emails" SET "AccountId" = (SELECT "Id" FROM "MailAccounts" WHERE "Provider" = 'json') WHERE "AccountId" IS NULL;
                INSERT INTO "RunAccounts" ("Id", "RunId", "AccountId", "Provider", "Status", "ProcessedFrom", "ProcessedTo", "ProcessedToEmailId", "EmailsRead", "EmailsProcessed", "ErrorMessage", "FinishedAt")
                SELECT "Id", "Id", (SELECT "Id" FROM "MailAccounts" WHERE "Provider" = 'json'), 'json', "Status", "ProcessedFrom", "ProcessedTo", "ProcessedToEmailId", "EmailsRead", "EmailsProcessed", "ErrorMessage", "FinishedAt"
                FROM "Runs" WHERE "Kind" = 'NewEmails';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DELETE FROM "RunAccounts" WHERE "Id" IN (SELECT "Id" FROM "Runs");""");
        }
    }
}
