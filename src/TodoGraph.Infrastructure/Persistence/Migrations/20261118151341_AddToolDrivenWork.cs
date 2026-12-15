using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddToolDrivenWork : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tool_work_runs",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CoordinatorModel = table.Column<string>(type: "TEXT", nullable: false),
                    CoordinatorVariant = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_work_runs", x => x.RunId);
                    table.ForeignKey(
                        name: "FK_tool_work_runs_process_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "process_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tool_work_turns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResumeSequence = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    SourceRevision = table.Column<string>(type: "TEXT", nullable: false),
                    CoordinatorChatId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ExecutorChatId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CoordinatorChatCreationStarted = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExecutorChatCreationStarted = table.Column<bool>(type: "INTEGER", nullable: false),
                    CoordinatorSubmitted = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExecutorSubmitted = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReviewSubmitted = table.Column<bool>(type: "INTEGER", nullable: false),
                    AssignmentJson = table.Column<string>(type: "TEXT", nullable: true),
                    ReadThroughJson = table.Column<string>(type: "TEXT", nullable: false),
                    CoordinatorReadThroughJson = table.Column<string>(type: "TEXT", nullable: false),
                    ExecutorResult = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_work_turns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_tool_work_turns_tool_work_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "tool_work_runs",
                        principalColumn: "RunId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tool_work_actions",
                columns: table => new
                {
                    TurnId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    InputSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    ResultJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_work_actions", x => new { x.TurnId, x.RequestId });
                    table.ForeignKey(
                        name: "FK_tool_work_actions_tool_work_turns_TurnId",
                        column: x => x.TurnId,
                        principalTable: "tool_work_turns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_tool_work_actions_RunId_Sequence",
                table: "tool_work_actions",
                columns: new[] { "RunId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tool_work_runs_TaskId_RequestId",
                table: "tool_work_runs",
                columns: new[] { "TaskId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tool_work_turns_RunId_ExecutionId_ResumeSequence",
                table: "tool_work_turns",
                columns: new[] { "RunId", "ExecutionId", "ResumeSequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tool_work_actions");

            migrationBuilder.DropTable(
                name: "tool_work_turns");

            migrationBuilder.DropTable(
                name: "tool_work_runs");
        }
    }
}
