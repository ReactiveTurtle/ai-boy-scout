using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GitWorkspaces.Persistence.Migrations;

[DbContext(typeof(GitRegistryDbContext))]
[Migration("20261119150000_AddGitCreationReceipts")]
public sealed class AddGitCreationReceipts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("git_workspace_creations", columns: table => new
        {
            Sequence = table.Column<long>("INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            Id = table.Column<Guid>("TEXT", nullable: false),
            RepositoryKey = table.Column<string>("TEXT", nullable: false),
            ConsumerReference = table.Column<string>("TEXT", nullable: false),
            RequestId = table.Column<Guid>("TEXT", nullable: false),
            Branch = table.Column<string>("TEXT", nullable: false),
            DirectoryName = table.Column<string>("TEXT", nullable: false),
            WorktreePath = table.Column<string>("TEXT", nullable: false),
            WorktreeKey = table.Column<string>("TEXT", nullable: false),
            StartCommit = table.Column<string>("TEXT", nullable: false),
            State = table.Column<string>("TEXT", nullable: false),
            Message = table.Column<string>("TEXT", nullable: true),
            RecordedAt = table.Column<long>("INTEGER", nullable: false),
            ConfirmedAt = table.Column<long>("INTEGER", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_git_workspace_creations", item => item.Sequence);
            table.UniqueConstraint("AK_git_workspace_creations_Id", item => item.Id);
        });
        migrationBuilder.CreateIndex("IX_git_workspace_creations_RepositoryKey_ConsumerReference_RequestId", "git_workspace_creations",
            ["RepositoryKey", "ConsumerReference", "RequestId"], unique: true);
        migrationBuilder.CreateIndex("IX_git_workspace_creations_RepositoryKey_State", "git_workspace_creations", ["RepositoryKey", "State"]);
        migrationBuilder.CreateTable("git_workspace_creation_evidence", columns: table => new
        {
            RepositoryKey = table.Column<string>("TEXT", nullable: false),
            Kind = table.Column<string>("TEXT", nullable: false),
            ResourceKey = table.Column<string>("TEXT", nullable: false),
            Name = table.Column<string>("TEXT", nullable: false),
            OperationId = table.Column<Guid>("TEXT", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_git_workspace_creation_evidence", item => new { item.RepositoryKey, item.Kind, item.ResourceKey });
            table.ForeignKey("FK_git_workspace_creation_evidence_git_workspace_creations_OperationId", item => item.OperationId,
                "git_workspace_creations", "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_git_workspace_creation_evidence_OperationId", "git_workspace_creation_evidence", "OperationId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("git_workspace_creation_evidence");
        migrationBuilder.DropTable("git_workspace_creations");
    }
}
