using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PinRunProjectStageRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProjectStageRulesSha256",
                table: "process_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "process_run_project_stage_rules",
                columns: table => new
                {
                    ProcessRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_run_project_stage_rules", x => x.ProcessRunId);
                    table.ForeignKey(
                        name: "FK_process_run_project_stage_rules_process_runs_ProcessRunId",
                        column: x => x.ProcessRunId,
                        principalTable: "process_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "process_run_project_stage_rules");

            migrationBuilder.DropColumn(
                name: "ProjectStageRulesSha256",
                table: "process_runs");
        }
    }
}
