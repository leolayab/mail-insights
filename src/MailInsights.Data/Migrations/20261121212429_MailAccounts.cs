using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MailInsights.Data.Migrations
{
    /// <inheritdoc />
    public partial class MailAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AccountId",
                table: "Emails",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MailAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    EncryptedAddress = table.Column<string>(type: "TEXT", nullable: true),
                    EncryptedRefreshToken = table.Column<string>(type: "TEXT", nullable: true),
                    Scopes = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConnectedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastSuccessfulReadAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ExpiredAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MailAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RunAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    ProcessedFrom = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ProcessedTo = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ProcessedToEmailId = table.Column<string>(type: "TEXT", nullable: true),
                    EmailsRead = table.Column<int>(type: "INTEGER", nullable: false),
                    EmailsProcessed = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunAccounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RunAccounts_MailAccounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "MailAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RunAccounts_Runs_RunId",
                        column: x => x.RunId,
                        principalTable: "Runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "MailAccounts",
                columns: new[] { "Id", "ConnectedAt", "CreatedAt", "DisplayName", "Enabled", "EncryptedAddress", "EncryptedRefreshToken", "ExpiredAt", "LastSuccessfulReadAt", "Provider", "Scopes" },
                values: new object[] { new Guid("00000000-0000-0000-0000-00000000de30"), null, new DateTime(2026, 11, 21, 0, 0, 0, 0, DateTimeKind.Utc), "Demo mailbox (Json)", true, null, null, null, null, "json", null });

            migrationBuilder.CreateIndex(
                name: "IX_Emails_AccountId",
                table: "Emails",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_MailAccounts_Provider",
                table: "MailAccounts",
                column: "Provider");

            migrationBuilder.CreateIndex(
                name: "IX_RunAccounts_AccountId_Status",
                table: "RunAccounts",
                columns: new[] { "AccountId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_RunAccounts_RunId",
                table: "RunAccounts",
                column: "RunId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RunAccounts");

            migrationBuilder.DropTable(
                name: "MailAccounts");

            migrationBuilder.DropIndex(
                name: "IX_Emails_AccountId",
                table: "Emails");

            migrationBuilder.DropColumn(
                name: "AccountId",
                table: "Emails");
        }
    }
}
