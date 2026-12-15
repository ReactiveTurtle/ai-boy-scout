using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261116170000_AddRepairWorkDependencies")]
public sealed class AddRepairWorkDependencies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("Revision", "process_feedback_follow_ups", "INTEGER", nullable: false, defaultValue: 0);
        migrationBuilder.Sql("ALTER TABLE process_feedback_follow_ups ADD COLUMN DependsOnWorkId INTEGER NULL REFERENCES process_feedback_follow_ups(Id) ON DELETE NO ACTION");
        migrationBuilder.CreateIndex("IX_process_feedback_follow_ups_DependsOnWorkId", "process_feedback_follow_ups", "DependsOnWorkId");
        migrationBuilder.Sql("ALTER TABLE process_feedback_follow_ups ADD COLUMN SupersededByWorkId INTEGER NULL REFERENCES process_feedback_follow_ups(Id) ON DELETE NO ACTION");
        migrationBuilder.CreateIndex("IX_process_feedback_follow_ups_SupersededByWorkId", "process_feedback_follow_ups", "SupersededByWorkId");
        migrationBuilder.AddColumn<string>("DependencyResultFingerprint", "process_feedback_follow_ups", "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("DecisionId", "process_feedback_events", "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("RequestSha256", "process_feedback_events", "TEXT", nullable: true);
        migrationBuilder.CreateIndex("IX_process_feedback_events_ProcessId_DecisionId", "process_feedback_events", new[] { "ProcessId", "DecisionId" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_process_feedback_events_ProcessId_DecisionId", "process_feedback_events");
        migrationBuilder.DropIndex("IX_process_feedback_follow_ups_DependsOnWorkId", "process_feedback_follow_ups");
        migrationBuilder.DropIndex("IX_process_feedback_follow_ups_SupersededByWorkId", "process_feedback_follow_ups");
        migrationBuilder.Sql("ALTER TABLE process_feedback_events DROP COLUMN DecisionId");
        migrationBuilder.Sql("ALTER TABLE process_feedback_events DROP COLUMN RequestSha256");
        foreach (var column in new[] { "Revision", "DependsOnWorkId", "DependencyResultFingerprint", "SupersededByWorkId" })
            migrationBuilder.Sql($"ALTER TABLE process_feedback_follow_ups DROP COLUMN {column}");
    }
}
