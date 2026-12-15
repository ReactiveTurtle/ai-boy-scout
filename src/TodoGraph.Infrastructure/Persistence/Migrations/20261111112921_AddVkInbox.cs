using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVkInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "vk_deliveries",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vk_deliveries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "vk_interactions",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ConnectionId = table.Column<string>(type: "TEXT", nullable: false),
                    PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                    MessageId = table.Column<long>(type: "INTEGER", nullable: false),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                    StateJson = table.Column<string>(type: "TEXT", nullable: false),
                    LastMessageId = table.Column<long>(type: "INTEGER", nullable: true),
                    Completed = table.Column<bool>(type: "INTEGER", nullable: false),
                    NeedsPrompt = table.Column<bool>(type: "INTEGER", nullable: false),
                    NeedsEdit = table.Column<bool>(type: "INTEGER", nullable: false),
                    ResolutionSynced = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vk_interactions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "vk_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    ProtectedToken = table.Column<string>(type: "TEXT", nullable: false),
                    GroupId = table.Column<long>(type: "INTEGER", nullable: false),
                    GroupName = table.Column<string>(type: "TEXT", nullable: false),
                    PeerId = table.Column<long>(type: "INTEGER", nullable: true),
                    BindingCode = table.Column<string>(type: "TEXT", nullable: true),
                    BindingExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LongPollTs = table.Column<string>(type: "TEXT", nullable: true),
                    AppUrl = table.Column<string>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", nullable: true),
                    ConnectionId = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vk_settings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_vk_interactions_ConnectionId_PeerId_MessageId",
                table: "vk_interactions",
                columns: new[] { "ConnectionId", "PeerId", "MessageId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vk_deliveries");

            migrationBuilder.DropTable(
                name: "vk_interactions");

            migrationBuilder.DropTable(
                name: "vk_settings");
        }
    }
}
