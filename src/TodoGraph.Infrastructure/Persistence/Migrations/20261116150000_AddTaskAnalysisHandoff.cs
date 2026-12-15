using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261116150000_AddTaskAnalysisHandoff")]
public sealed class AddTaskAnalysisHandoff : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("HandoffStatus", "task_analyses", "TEXT", nullable: false, defaultValue: "NotRequested");
        migrationBuilder.AddColumn<string>("HandoffError", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>("FeedbackId", "task_analyses", "INTEGER", nullable: true);
        migrationBuilder.AddColumn<Guid>("FeedbackProcessId", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>("HandedAt", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>("TaskAnalysisId", "process_feedback", "INTEGER", nullable: true);
        migrationBuilder.CreateIndex("IX_process_feedback_TaskAnalysisId", "process_feedback", "TaskAnalysisId", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_process_feedback_TaskAnalysisId", "process_feedback");
        migrationBuilder.Sql("ALTER TABLE process_feedback DROP COLUMN TaskAnalysisId");
        // Native SQLite additive-column rollback: no generated target-model rebuild is needed.
        foreach (var name in new[] { "HandoffStatus", "HandoffError", "FeedbackId", "FeedbackProcessId", "HandedAt" })
            migrationBuilder.Sql($"ALTER TABLE task_analyses DROP COLUMN \"{name}\"");
    }
}
