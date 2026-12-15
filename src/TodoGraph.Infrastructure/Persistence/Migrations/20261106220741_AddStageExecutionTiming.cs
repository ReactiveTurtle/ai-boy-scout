using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStageExecutionTiming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "OpenCodeWaiting",
                table: "process_run_stage_executions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "ProcessingMilliseconds",
                table: "process_run_stage_executions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<bool>(
                name: "ProcessingRequested",
                table: "process_run_stage_executions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartedAt",
                table: "process_run_stage_executions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimingState",
                table: "process_run_stage_executions",
                type: "TEXT",
                nullable: false,
                defaultValue: "Paused");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TimingUpdatedAt",
                table: "process_run_stage_executions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TimingVersion",
                table: "process_run_stage_executions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "WaitingMilliseconds",
                table: "process_run_stage_executions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OpenCodeWaiting",
                table: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "ProcessingMilliseconds",
                table: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "ProcessingRequested",
                table: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "StartedAt",
                table: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "TimingState",
                table: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "TimingUpdatedAt",
                table: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "TimingVersion",
                table: "process_run_stage_executions");

            migrationBuilder.DropColumn(
                name: "WaitingMilliseconds",
                table: "process_run_stage_executions");
        }
    }
}
