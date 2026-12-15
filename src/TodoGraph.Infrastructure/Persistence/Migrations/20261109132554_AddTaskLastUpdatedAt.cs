using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskLastUpdatedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAt",
                table: "project_tasks",
                type: "TEXT",
                nullable: true);
            migrationBuilder.Sql("""
                UPDATE project_tasks SET UpdatedAt = (
                    SELECT observed FROM (
                        SELECT artifact.CreatedAt AS observed
                        FROM process_artifacts AS artifact
                        JOIN process_runs AS run ON run.Id = artifact.ProcessRunId
                        WHERE run.ProjectTaskId = project_tasks.Id
                        UNION ALL
                        SELECT execution.StartedAt AS observed
                        FROM process_run_stage_executions AS execution
                        JOIN process_runs AS run ON run.Id = execution.ProcessRunId
                        WHERE run.ProjectTaskId = project_tasks.Id AND execution.StartedAt IS NOT NULL
                    ) ORDER BY julianday(observed) DESC LIMIT 1
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "project_tasks");
        }
    }
}
