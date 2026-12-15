using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261116140000_AddTaskAnalyst")]
public sealed class AddTaskAnalyst : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>("StartedAt", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>("CompletedAt", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<Guid>("SnapshotId", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<Guid>("ChatId", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("InputJson", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("Report", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("Error", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("LeaseOwner", "task_analyses", "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>("LeaseUntil", "task_analyses", "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.CreateTable("task_analysis_files", columns: table => new
        {
            AnalysisId = table.Column<long>("INTEGER", nullable: false),
            FileId = table.Column<int>("INTEGER", nullable: false),
            SnapshotId = table.Column<Guid>("TEXT", nullable: false),
            Path = table.Column<string>("TEXT", nullable: false),
            Sha256 = table.Column<string>("TEXT", nullable: false),
            Characters = table.Column<int>("INTEGER", nullable: false),
            ReadThrough = table.Column<int>("INTEGER", nullable: false),
            ReviewStatus = table.Column<string>("TEXT", nullable: false),
            ReviewNote = table.Column<string>("TEXT", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_task_analysis_files", item => new { item.AnalysisId, item.FileId });
            table.ForeignKey("FK_task_analysis_files_task_analyses_AnalysisId", item => item.AnalysisId, "task_analyses", "Id", onDelete: ReferentialAction.Cascade);
        });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("task_analysis_files");
        // This hand-authored SQLite migration has no generated target-model designer.
        // Native DROP COLUMN avoids EF's unsupported model-rebuild path for these unconstrained additive columns.
        foreach (var name in new[] { "StartedAt", "CompletedAt", "SnapshotId", "ChatId", "InputJson", "Report", "Error", "LeaseOwner", "LeaseUntil" })
            migrationBuilder.Sql($"ALTER TABLE task_analyses DROP COLUMN \"{name}\"");
    }
}
