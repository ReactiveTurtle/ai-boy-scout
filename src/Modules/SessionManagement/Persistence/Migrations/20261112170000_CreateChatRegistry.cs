using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261112170000_CreateChatRegistry")]
public sealed class CreateChatRegistry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("chats", columns: table => new
        {
            ChatId = table.Column<Guid>(type: "TEXT", nullable: false),
            OpenCodeSessionId = table.Column<string>(type: "TEXT", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_chats", item => item.ChatId));
        migrationBuilder.CreateIndex("IX_chats_OpenCodeSessionId", "chats", "OpenCodeSessionId", unique: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("chats");
}
