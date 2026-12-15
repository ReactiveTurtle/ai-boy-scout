using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "process_feedback",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ExecutionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_feedback", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_feedback_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_feedback_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Role = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_feedback_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_feedback_events_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_feedback_workspaces",
                columns: table => new
                {
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Paused = table.Column<bool>(type: "INTEGER", nullable: false),
                    CoordinatorStatus = table.Column<string>(type: "TEXT", nullable: false),
                    CoordinatorSummary = table.Column<string>(type: "TEXT", nullable: false),
                    CoordinatorSessionId = table.Column<string>(type: "TEXT", nullable: true),
                    CoordinatorPromptId = table.Column<string>(type: "TEXT", nullable: true),
                    CoordinatorContext = table.Column<string>(type: "TEXT", nullable: true),
                    ReviewedThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    CompletedThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    WorkerStatus = table.Column<string>(type: "TEXT", nullable: false),
                    WorkerSessionId = table.Column<string>(type: "TEXT", nullable: true),
                    Assignment = table.Column<string>(type: "TEXT", nullable: true),
                    BaseRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    BaseSource = table.Column<string>(type: "TEXT", nullable: true),
                    DraftSource = table.Column<string>(type: "TEXT", nullable: true),
                    WorkerSummary = table.Column<string>(type: "TEXT", nullable: true),
                    AppliedRevision = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_feedback_workspaces", x => x.ProcessId);
                    table.ForeignKey(
                        name: "FK_process_feedback_workspaces_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_ProcessId_Id",
                table: "process_feedback",
                columns: new[] { "ProcessId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_events_ProcessId_Id",
                table: "process_feedback_events",
                columns: new[] { "ProcessId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "process_feedback");

            migrationBuilder.DropTable(
                name: "process_feedback_events");

            migrationBuilder.DropTable(
                name: "process_feedback_workspaces");
        }
    }
}
