using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261203090000_AddExternalChatLinks")]
public sealed class AddExternalChatLinks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("external_chat_links", columns: table => new
        {
            Id = table.Column<Guid>("TEXT", nullable: false), Consumer = table.Column<string>("TEXT", nullable: false),
            ProjectId = table.Column<Guid>("TEXT", nullable: false), Directory = table.Column<string>("TEXT", nullable: false),
            DirectoryKey = table.Column<string>("TEXT", nullable: false), SessionId = table.Column<string>("TEXT", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_external_chat_links", row => row.Id));
        migrationBuilder.CreateIndex("IX_external_chat_links_Consumer_ProjectId_DirectoryKey_SessionId", "external_chat_links", new[] { "Consumer", "ProjectId", "DirectoryKey", "SessionId" }, unique: true);
        migrationBuilder.CreateTable("external_chat_sends", columns: table => new
        {
            RequestId = table.Column<Guid>("TEXT", nullable: false), LinkId = table.Column<Guid>("TEXT", nullable: false),
            Text = table.Column<string>("TEXT", nullable: false), State = table.Column<string>("TEXT", nullable: false),
            Error = table.Column<string>("TEXT", nullable: true), DecisionGeneration = table.Column<int>("INTEGER", nullable: false),
            DecisionId = table.Column<long>("INTEGER", nullable: true), DecisionUndelivered = table.Column<bool>("INTEGER", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_external_chat_sends", row => row.RequestId));
        migrationBuilder.CreateIndex("IX_external_chat_sends_LinkId", "external_chat_sends", "LinkId");
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("external_chat_sends"); migrationBuilder.DropTable("external_chat_links");
    }
}
