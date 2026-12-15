using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStageExecutionAndTaskLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CurrentStageExecutionId",
                table: "process_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "process_run_stage_executions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    BlockId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StageId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    ExecutionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    OpenCodeSessionId = table.Column<string>(type: "TEXT", nullable: true),
                    OpenCodeChatUrl = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_run_stage_executions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_run_stage_executions_process_run_stages_ProcessRunId_BlockId_StageId",
                        columns: x => new { x.ProcessRunId, x.BlockId, x.StageId },
                        principalTable: "process_run_stages",
                        principalColumns: new[] { "ProcessRunId", "BlockId", "StageId" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_process_run_stage_executions_process_runs_ProcessRunId",
                        column: x => x.ProcessRunId,
                        principalTable: "process_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_run_log_entries",
                columns: table => new
                {
                    ProcessRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    StageExecutionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StageId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExecutionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_run_log_entries", x => new { x.ProcessRunId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_process_run_log_entries_process_run_stage_executions_StageExecutionId",
                        column: x => x.StageExecutionId,
                        principalTable: "process_run_stage_executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_process_run_log_entries_StageExecutionId",
                table: "process_run_log_entries",
                column: "StageExecutionId");

            migrationBuilder.CreateIndex(
                name: "IX_process_run_stage_executions_ProcessRunId_BlockId_StageId",
                table: "process_run_stage_executions",
                columns: new[] { "ProcessRunId", "BlockId", "StageId" });

            migrationBuilder.CreateIndex(
                name: "IX_process_run_stage_executions_ProcessRunId_Sequence",
                table: "process_run_stage_executions",
                columns: new[] { "ProcessRunId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_run_stage_executions_ProcessRunId_StageId_ExecutionNumber",
                table: "process_run_stage_executions",
                columns: new[] { "ProcessRunId", "StageId", "ExecutionNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "process_run_log_entries");

            migrationBuilder.DropTable(
                name: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "CurrentStageExecutionId",
                table: "process_runs");
        }
    }
}
