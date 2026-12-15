using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessRefreshOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "process_refresh_operations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectTaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    ChatUrl = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_refresh_operations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_refresh_operations_process_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "process_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_process_refresh_operations_ProjectTaskId",
                table: "process_refresh_operations",
                column: "ProjectTaskId",
                unique: true,
                filter: "\"Status\" IN ('Queued', 'Assessing')");

            migrationBuilder.CreateIndex(
                name: "IX_process_refresh_operations_ProjectTaskId_Id",
                table: "process_refresh_operations",
                columns: new[] { "ProjectTaskId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_process_refresh_operations_RunId",
                table: "process_refresh_operations",
                column: "RunId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "process_refresh_operations");
        }
    }
}
