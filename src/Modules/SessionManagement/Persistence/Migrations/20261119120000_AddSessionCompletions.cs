using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261119120000_AddSessionCompletions")]
public sealed class AddSessionCompletions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("session_completions", table => new
        {
            Id = table.Column<Guid>("TEXT", nullable: false),
            SessionId = table.Column<string>("TEXT", nullable: false),
            IdleMessageId = table.Column<string>("TEXT", nullable: false),
            Title = table.Column<string>("TEXT", nullable: false),
            Directory = table.Column<string>("TEXT", nullable: false),
            Outcome = table.Column<string>("TEXT", nullable: false),
            Message = table.Column<string>("TEXT", nullable: false),
            CompletedAt = table.Column<long>("INTEGER", nullable: false),
            NotificationId = table.Column<Guid>("TEXT", nullable: true),
        }, constraints: table => table.PrimaryKey("PK_session_completions", item => item.Id));
        migrationBuilder.CreateIndex("IX_session_completions_SessionId_IdleMessageId", "session_completions", new[] { "SessionId", "IdleMessageId" }, unique: true);
        migrationBuilder.CreateIndex("IX_session_completions_NotificationId", "session_completions", "NotificationId", unique: true);
        migrationBuilder.CreateTable("session_completion_checkpoint", table => new
        {
            Id = table.Column<int>("INTEGER", nullable: false),
            ScannedAt = table.Column<long>("INTEGER", nullable: false),
            EnabledAt = table.Column<long>("INTEGER", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_session_completion_checkpoint", item => item.Id));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("session_completions");
        migrationBuilder.DropTable("session_completion_checkpoint");
    }
}
