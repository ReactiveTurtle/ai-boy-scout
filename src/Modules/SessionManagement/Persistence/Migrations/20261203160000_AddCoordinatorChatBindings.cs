using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261203160000_AddCoordinatorChatBindings")]
public sealed class AddCoordinatorChatBindings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("coordinator_chat_bindings", columns: table => new
        {
            OwnerId = table.Column<Guid>("TEXT", nullable: false), ProjectId = table.Column<Guid>("TEXT", nullable: false),
            Consumer = table.Column<string>("TEXT", nullable: false),
            RequestId = table.Column<Guid>("TEXT", nullable: false), ChatId = table.Column<Guid>("TEXT", nullable: false),
            LinkId = table.Column<Guid>("TEXT", nullable: false), SessionId = table.Column<string>("TEXT", nullable: false),
            Directory = table.Column<string>("TEXT", nullable: false), Title = table.Column<string>("TEXT", nullable: false),
            OriginalPermissions = table.Column<string>("TEXT", nullable: false), State = table.Column<string>("TEXT", nullable: false),
            HistoryThroughId = table.Column<string>("TEXT", nullable: true),
            InstructionKey = table.Column<string>("TEXT", nullable: false), Instructions = table.Column<string>("TEXT", nullable: false),
            Error = table.Column<string>("TEXT", nullable: true), DecisionId = table.Column<long>("INTEGER", nullable: true),
            DecisionGeneration = table.Column<int>("INTEGER", nullable: false),
            DecisionUndelivered = table.Column<bool>("INTEGER", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_coordinator_chat_bindings", row => row.OwnerId));
        migrationBuilder.CreateIndex("IX_coordinator_chat_bindings_SessionId", "coordinator_chat_bindings", "SessionId", unique: true);
        migrationBuilder.CreateIndex("IX_coordinator_chat_bindings_RequestId", "coordinator_chat_bindings", "RequestId", unique: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("coordinator_chat_bindings");
}
