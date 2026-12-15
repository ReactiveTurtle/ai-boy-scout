using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceRunHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ProjectTaskId",
                table: "process_run_history",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "WorkspaceId",
                table: "process_run_history",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_run_history_WorkspaceId_Id",
                table: "process_run_history",
                columns: new[] { "WorkspaceId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE __workspace_history_rollback_guard (Value INTEGER CONSTRAINT rollback_would_lose_workspace_history CHECK (Value = 0));
                INSERT INTO __workspace_history_rollback_guard SELECT COUNT(*) FROM process_run_history WHERE WorkspaceId IS NOT NULL;
                DROP TABLE __workspace_history_rollback_guard;
                """);
            migrationBuilder.DropIndex(
                name: "IX_process_run_history_WorkspaceId_Id",
                table: "process_run_history");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "process_run_history");

            migrationBuilder.AlterColumn<Guid>(
                name: "ProjectTaskId",
                table: "process_run_history",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
