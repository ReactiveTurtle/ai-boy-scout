using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStageRuleCheckAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stage_rule_check_batches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlanHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ContractVersion = table.Column<string>(type: "TEXT", nullable: false),
                    AssignmentsSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_check_batches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_rule_check_batches_process_run_stage_executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalTable: "process_run_stage_executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_stage_rule_check_batches_process_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "process_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_rule_check_jobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BatchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequirementKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_check_jobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_rule_check_jobs_stage_rule_check_batches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "stage_rule_check_batches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_check_batches_ExecutionId",
                table: "stage_rule_check_batches",
                column: "ExecutionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_check_batches_RunId",
                table: "stage_rule_check_batches",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_check_jobs_BatchId_RequirementKey",
                table: "stage_rule_check_jobs",
                columns: new[] { "BatchId", "RequirementKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stage_rule_check_jobs");

            migrationBuilder.DropTable(
                name: "stage_rule_check_batches");
        }
    }
}
