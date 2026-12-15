using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramInboxNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "telegram_deliveries",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_deliveries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "telegram_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    ProtectedBotToken = table.Column<string>(type: "TEXT", nullable: true),
                    BotUsername = table.Column<string>(type: "TEXT", nullable: true),
                    ChatId = table.Column<long>(type: "INTEGER", nullable: true),
                    ChatName = table.Column<string>(type: "TEXT", nullable: true),
                    BindingCode = table.Column<string>(type: "TEXT", nullable: true),
                    BindingExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    UpdateOffset = table.Column<long>(type: "INTEGER", nullable: true),
                    AppUrl = table.Column<string>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_settings", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "telegram_deliveries");

            migrationBuilder.DropTable(
                name: "telegram_settings");
        }
    }
}
