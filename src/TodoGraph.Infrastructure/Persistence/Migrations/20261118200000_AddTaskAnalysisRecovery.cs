using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskAnalysisRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AgentReport",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AgentTurn",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "AgentTurnState",
                table: "task_analyses",
                type: "TEXT",
                nullable: false,
                defaultValue: "Ready");

            // An old in-flight turn may already be running without the API-owned tools.
            // Historical terminal reports are intentionally untouched.
            migrationBuilder.Sql("UPDATE task_analyses SET AgentTurnState = 'Running' WHERE Status = 'Analyzing' AND ActiveTaskId IS NOT NULL AND ChatId IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AgentReport",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "AgentTurn",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "AgentTurnState",
                table: "task_analyses");
        }
    }
}
