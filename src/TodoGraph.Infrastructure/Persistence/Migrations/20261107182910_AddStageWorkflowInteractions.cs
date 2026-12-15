using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStageWorkflowInteractions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Workflow",
                table: "process_stages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkflowJson",
                table: "process_stage_snapshots",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastUserActionJson",
                table: "process_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PendingInteractionId",
                table: "process_runs",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Workflow",
                table: "process_stages");

            migrationBuilder.DropColumn(
                name: "WorkflowJson",
                table: "process_stage_snapshots");

            migrationBuilder.DropColumn(
                name: "LastUserActionJson",
                table: "process_runs");

            migrationBuilder.DropColumn(
                name: "PendingInteractionId",
                table: "process_runs");
        }
    }
}
