using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261125080000_AddUserChatCreations")]
public sealed class AddUserChatCreations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("user_chat_creations", columns: table => new
        {
            RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
            Consumer = table.Column<string>(type: "TEXT", nullable: false),
            ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
            Title = table.Column<string>(type: "TEXT", nullable: false),
            Directory = table.Column<string>(type: "TEXT", nullable: false),
            Model = table.Column<string>(type: "TEXT", nullable: false),
            Variant = table.Column<string>(type: "TEXT", nullable: true),
            NativeId = table.Column<string>(type: "TEXT", nullable: false),
            ChatId = table.Column<Guid>(type: "TEXT", nullable: true),
            State = table.Column<string>(type: "TEXT", nullable: false),
            Error = table.Column<string>(type: "TEXT", nullable: true),
            DecisionGeneration = table.Column<int>(type: "INTEGER", nullable: false),
            DecisionId = table.Column<long>(type: "INTEGER", nullable: true),
            DecisionUndelivered = table.Column<bool>(type: "INTEGER", nullable: false),
            DecisionResolved = table.Column<bool>(type: "INTEGER", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_user_chat_creations", item => item.RequestId));
        migrationBuilder.CreateIndex("IX_user_chat_creations_NativeId", "user_chat_creations", "NativeId", unique: true);
        migrationBuilder.CreateIndex("IX_user_chat_creations_ChatId", "user_chat_creations", "ChatId", unique: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("user_chat_creations");
}
