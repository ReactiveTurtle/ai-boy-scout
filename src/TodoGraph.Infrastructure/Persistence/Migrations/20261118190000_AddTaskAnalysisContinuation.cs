using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskAnalysisContinuation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ContinuationOfId",
                table: "task_analyses",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_task_analyses_ContinuationOfId",
                table: "task_analyses",
                column: "ContinuationOfId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_task_analyses_ContinuationOfId",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "ContinuationOfId",
                table: "task_analyses");
        }
    }
}
