using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261119121000_AddSessionCompletionReplies")]
public sealed class AddSessionCompletionReplies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("ReplyText", "session_completions", "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("ReplyMessageId", "session_completions", "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>("RepliedAt", "session_completions", "INTEGER", nullable: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("ReplyText", "session_completions");
        migrationBuilder.DropColumn("ReplyMessageId", "session_completions");
        migrationBuilder.DropColumn("RepliedAt", "session_completions");
    }
}
