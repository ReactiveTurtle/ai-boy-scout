using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRepositoryWorkspaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ProjectTaskId",
                table: "process_runs",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "WorkspaceId",
                table: "process_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "repository_workspaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RepositoryPath = table.Column<string>(type: "TEXT", nullable: false),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    WorktreePath = table.Column<string>(type: "TEXT", nullable: false),
                    WorktreeBranch = table.Column<string>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", nullable: true),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    InitialDescription = table.Column<string>(type: "TEXT", nullable: false),
                    RefinedDescription = table.Column<string>(type: "TEXT", nullable: true),
                    TaskNumber = table.Column<string>(type: "TEXT", nullable: true),
                    ParentBranch = table.Column<string>(type: "TEXT", nullable: true),
                    GitLabMergeRequestUrl = table.Column<string>(type: "TEXT", nullable: true),
                    IsArchived = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_workspaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_repository_workspaces_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "repository_workspace_commands",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: false),
                    Receipt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_workspace_commands", x => new { x.ProjectId, x.RequestId });
                    table.ForeignKey(
                        name: "FK_repository_workspace_commands_repository_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "repository_workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_process_runs_WorkspaceId",
                table: "process_runs",
                column: "WorkspaceId",
                unique: true,
                filter: "\"Status\" <> 'Superseded'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_process_runs_owner",
                table: "process_runs",
                sql: "(\"ProjectTaskId\" IS NULL) <> (\"WorkspaceId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_repository_workspace_commands_WorkspaceId",
                table: "repository_workspace_commands",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_repository_workspaces_ProjectId_Scope",
                table: "repository_workspaces",
                columns: new[] { "ProjectId", "Scope" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_process_runs_repository_workspaces_WorkspaceId",
                table: "process_runs",
                column: "WorkspaceId",
                principalTable: "repository_workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never turn a workspace-owned run into an invented legacy task or drop saved context.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE __workspace_rollback_guard (Value INTEGER CONSTRAINT rollback_would_lose_workspace_history CHECK (Value = 0));
                INSERT INTO __workspace_rollback_guard SELECT COUNT(*) FROM repository_workspaces;
                DROP TABLE __workspace_rollback_guard;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_process_runs_repository_workspaces_WorkspaceId",
                table: "process_runs");

            migrationBuilder.DropTable(
                name: "repository_workspace_commands");

            migrationBuilder.DropTable(
                name: "repository_workspaces");

            migrationBuilder.DropIndex(
                name: "IX_process_runs_WorkspaceId",
                table: "process_runs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_process_runs_owner",
                table: "process_runs");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "process_runs");

            migrationBuilder.AlterColumn<Guid>(
                name: "ProjectTaskId",
                table: "process_runs",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
