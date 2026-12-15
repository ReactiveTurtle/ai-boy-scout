using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessRunRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_process_runs_ProjectTaskId",
                table: "process_runs");

            migrationBuilder.CreateIndex(
                name: "IX_process_runs_ProjectTaskId",
                table: "process_runs",
                column: "ProjectTaskId",
                unique: true,
                filter: "\"Status\" <> 'Superseded'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_process_runs_ProjectTaskId",
                table: "process_runs");

            migrationBuilder.CreateIndex(
                name: "IX_process_runs_ProjectTaskId",
                table: "process_runs",
                column: "ProjectTaskId",
                unique: true);
        }
    }
}
