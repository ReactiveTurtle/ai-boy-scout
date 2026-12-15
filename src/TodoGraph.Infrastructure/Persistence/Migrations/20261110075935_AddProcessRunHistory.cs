using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessRunHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "process_run_history",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProjectTaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PreviousRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Historical = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_run_history", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_run_history_process_runs_ProcessRunId",
                        column: x => x.ProcessRunId,
                        principalTable: "process_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_process_run_history_ProcessRunId",
                table: "process_run_history",
                column: "ProcessRunId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_run_history_ProjectTaskId_Id",
                table: "process_run_history",
                columns: new[] { "ProjectTaskId", "Id" });

            // Historical runs have no creation timestamp or predecessor link. Preserve known
            // execution/publication order where possible, with insertion order only as a fallback.
            // Mark every imported boundary so consumers never mistake this for an exact audit trail.
            migrationBuilder.Sql("""
                INSERT INTO process_run_history (ProjectTaskId, ProcessRunId, Kind, Historical)
                SELECT run.ProjectTaskId, run.Id, 'HistoricalRun', 1
                FROM process_runs AS run
                ORDER BY run.ProjectTaskId,
                         CASE WHEN run.Status = 'Superseded' THEN 0 ELSE 1 END,
                         COALESCE((SELECT MIN(execution.StartedAt) FROM process_run_stage_executions AS execution
                                   WHERE execution.ProcessRunId = run.Id),
                                  (SELECT MIN(artifact.CreatedAt) FROM process_artifacts AS artifact
                                   WHERE artifact.ProcessRunId = run.Id), ''),
                         run.rowid;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "process_run_history");
        }
    }
}
