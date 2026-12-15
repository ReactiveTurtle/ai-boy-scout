using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261116130000_AddTaskAnalysisQueue")]
public sealed class AddTaskAnalysisQueue : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("task_analyses", columns: table => new
        {
            Id = table.Column<long>("INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            RequestId = table.Column<Guid>("TEXT", nullable: false),
            ProjectId = table.Column<Guid>("TEXT", nullable: false),
            TaskId = table.Column<Guid>("TEXT", nullable: false),
            RunId = table.Column<Guid>("TEXT", nullable: false),
            AutomaticCompletionRunId = table.Column<Guid>("TEXT", nullable: true),
            ActiveTaskId = table.Column<Guid>("TEXT", nullable: true),
            Source = table.Column<string>("TEXT", nullable: false),
            Status = table.Column<string>("TEXT", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_task_analyses", item => item.Id);
            table.ForeignKey("FK_task_analyses_process_runs_RunId", item => item.RunId, "process_runs", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_task_analyses_RunId", "task_analyses", "RunId");
        migrationBuilder.CreateIndex("IX_task_analyses_TaskId_Id", "task_analyses", new[] { "TaskId", "Id" });
        migrationBuilder.CreateIndex("IX_task_analyses_TaskId_RequestId", "task_analyses", new[] { "TaskId", "RequestId" }, unique: true);
        migrationBuilder.CreateIndex("IX_task_analyses_ActiveTaskId", "task_analyses", "ActiveTaskId", unique: true);
        migrationBuilder.CreateIndex("IX_task_analyses_AutomaticCompletionRunId", "task_analyses", "AutomaticCompletionRunId", unique: true);
        migrationBuilder.CreateTable("task_analysis_schedule", columns: table => new
        {
            Id = table.Column<int>("INTEGER", nullable: false),
            EnabledAt = table.Column<DateTimeOffset>("TEXT", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_task_analysis_schedule", item => item.Id));
        // Pin activation before hosted workers can complete a task; first polling must not lose that window.
        migrationBuilder.Sql("INSERT INTO task_analysis_schedule (Id, EnabledAt) VALUES (1, strftime('%Y-%m-%d %H:%M:%f+00:00', 'now'))");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("task_analyses");
        migrationBuilder.DropTable("task_analysis_schedule");
    }
}
