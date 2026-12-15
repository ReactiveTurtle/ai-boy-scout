using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskAnalysisOutputRepair : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OriginalAnswer",
                table: "task_analysis_passes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalAnswerAttempt",
                table: "task_analysis_passes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OutputRepairChatId",
                table: "task_analysis_passes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutputRepairError",
                table: "task_analysis_passes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutputRepairInputJson",
                table: "task_analysis_passes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutputRepairState",
                table: "task_analysis_passes",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OriginalAnswer",
                table: "task_analysis_passes");

            migrationBuilder.DropColumn(
                name: "OriginalAnswerAttempt",
                table: "task_analysis_passes");

            migrationBuilder.DropColumn(
                name: "OutputRepairChatId",
                table: "task_analysis_passes");

            migrationBuilder.DropColumn(
                name: "OutputRepairError",
                table: "task_analysis_passes");

            migrationBuilder.DropColumn(
                name: "OutputRepairInputJson",
                table: "task_analysis_passes");

            migrationBuilder.DropColumn(
                name: "OutputRepairState",
                table: "task_analysis_passes");
        }
    }
}
