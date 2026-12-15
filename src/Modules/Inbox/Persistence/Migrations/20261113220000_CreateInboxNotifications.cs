using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inbox.Persistence.Migrations;

[DbContext(typeof(InboxDbContext))]
[Migration("20261113220000_CreateInboxNotifications")]
public sealed class CreateInboxNotifications : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("inbox_notifications", columns: table => new
        {
            Sequence = table.Column<long>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            Source = table.Column<string>(type: "TEXT", nullable: false),
            ExternalId = table.Column<string>(type: "TEXT", nullable: false),
            Title = table.Column<string>(type: "TEXT", nullable: false),
            Message = table.Column<string>(type: "TEXT", nullable: false),
            SessionId = table.Column<string>(type: "TEXT", nullable: true),
            CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
            ReadAt = table.Column<long>(type: "INTEGER", nullable: true),
        }, constraints: table => table.PrimaryKey("PK_inbox_notifications", item => item.Sequence));
        migrationBuilder.CreateIndex("IX_inbox_notifications_Id", "inbox_notifications", "Id", unique: true);
        migrationBuilder.CreateIndex("IX_inbox_notifications_Source_ExternalId", "inbox_notifications", new[] { "Source", "ExternalId" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("inbox_notifications");
}
