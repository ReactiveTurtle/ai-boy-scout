using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GitWorkspaces.Persistence.Migrations;

[DbContext(typeof(GitRegistryDbContext))]
[Migration("20261119140000_CreateGitConnectionRegistry")]
public sealed class CreateGitConnectionRegistry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("git_workspace_connections", columns: table => new
        {
            Id = table.Column<Guid>("TEXT", nullable: false),
            RepositoryKey = table.Column<string>("TEXT", nullable: false),
            ConsumerReference = table.Column<string>("TEXT", nullable: false),
            Kind = table.Column<string>("TEXT", nullable: false),
            ResourceKey = table.Column<string>("TEXT", nullable: false),
            Name = table.Column<string>("TEXT", nullable: false),
            ObservedHead = table.Column<string>("TEXT", nullable: true),
            ConnectedAt = table.Column<long>("INTEGER", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_git_workspace_connections", item => item.Id));
        migrationBuilder.CreateIndex("IX_git_workspace_connections_RepositoryKey_ConsumerReference_Kind_ResourceKey",
            "git_workspace_connections", ["RepositoryKey", "ConsumerReference", "Kind", "ResourceKey"], unique: true);
        migrationBuilder.CreateTable("git_workspace_connection_events", columns: table => new
        {
            Sequence = table.Column<long>("INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            RepositoryKey = table.Column<string>("TEXT", nullable: false),
            ConsumerReference = table.Column<string>("TEXT", nullable: false),
            RequestId = table.Column<Guid>("TEXT", nullable: false),
            ConnectionId = table.Column<Guid>("TEXT", nullable: false),
            RecordedAt = table.Column<long>("INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_git_workspace_connection_events", item => item.Sequence);
            table.ForeignKey("FK_git_workspace_connection_events_git_workspace_connections_ConnectionId",
                item => item.ConnectionId, "git_workspace_connections", "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_git_workspace_connection_events_ConnectionId", "git_workspace_connection_events", "ConnectionId");
        migrationBuilder.CreateIndex("IX_git_workspace_connection_events_RepositoryKey_ConsumerReference_RequestId",
            "git_workspace_connection_events", ["RepositoryKey", "ConsumerReference", "RequestId"], unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("git_workspace_connection_events");
        migrationBuilder.DropTable("git_workspace_connections");
    }
}
