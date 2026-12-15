using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261116120000_AddTaskSupplements")]
public sealed class AddTaskSupplements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("task_supplements", columns: table => new
        {
            Id = table.Column<long>("INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            RequestId = table.Column<Guid>("TEXT", nullable: false),
            ProjectId = table.Column<Guid>("TEXT", nullable: false),
            TaskId = table.Column<Guid>("TEXT", nullable: false),
            RunId = table.Column<Guid>("TEXT", nullable: false),
            Text = table.Column<string>("TEXT", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false),
            Status = table.Column<string>("TEXT", nullable: false),
            Reason = table.Column<string>("TEXT", nullable: true),
            Assignment = table.Column<string>("TEXT", nullable: true),
            Error = table.Column<string>("TEXT", nullable: true),
            ChatId = table.Column<Guid>("TEXT", nullable: true),
            TurnId = table.Column<Guid>("TEXT", nullable: false),
            ThroughId = table.Column<long>("INTEGER", nullable: false),
            ContextJson = table.Column<string>("TEXT", nullable: true),
            StateRevision = table.Column<string>("TEXT", nullable: true),
            TargetRunId = table.Column<Guid>("TEXT", nullable: true),
            DecisionAction = table.Column<string>("TEXT", nullable: true),
            BlocksExecution = table.Column<bool>("INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_task_supplements", item => item.Id);
            table.ForeignKey("FK_task_supplements_process_runs_RunId", item => item.RunId, "process_runs", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_task_supplements_RunId", "task_supplements", "RunId");
        migrationBuilder.CreateIndex("IX_task_supplements_TaskId_Id", "task_supplements", new[] { "TaskId", "Id" });
        migrationBuilder.CreateIndex("IX_task_supplements_TaskId_RequestId", "task_supplements", new[] { "TaskId", "RequestId" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("task_supplements");
}
