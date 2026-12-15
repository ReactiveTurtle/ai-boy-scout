using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskAnalysisRanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ConcurrencyLimit",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<long>(
                name: "ExecutionEpoch",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "ExecutionVersion",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "task_analysis_ranges",
                columns: table => new
                {
                    AnalysisId = table.Column<long>(type: "INTEGER", nullable: false),
                    FileId = table.Column<int>(type: "INTEGER", nullable: false),
                    Offset = table.Column<int>(type: "INTEGER", nullable: false),
                    End = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalCharacters = table.Column<int>(type: "INTEGER", nullable: false),
                    PassId = table.Column<long>(type: "INTEGER", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ProjectionSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_analysis_ranges", x => new { x.AnalysisId, x.FileId, x.Offset });
                    table.CheckConstraint("CK_analysis_range_bounds", "\"Offset\" >= 0 AND \"End\" > \"Offset\" AND \"End\" <= \"TotalCharacters\"");
                    table.ForeignKey(
                        name: "FK_task_analysis_ranges_task_analysis_files_AnalysisId_FileId",
                        columns: x => new { x.AnalysisId, x.FileId },
                        principalTable: "task_analysis_files",
                        principalColumns: new[] { "AnalysisId", "FileId" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_task_analysis_ranges_task_analysis_passes_PassId",
                        column: x => x.PassId,
                        principalTable: "task_analysis_passes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "task_analysis_receipts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AnalysisId = table.Column<long>(type: "INTEGER", nullable: false),
                    PassId = table.Column<long>(type: "INTEGER", nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    InputSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_analysis_receipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_task_analysis_receipts_task_analyses_AnalysisId",
                        column: x => x.AnalysisId,
                        principalTable: "task_analyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_task_analysis_receipts_task_analysis_passes_PassId",
                        column: x => x.PassId,
                        principalTable: "task_analysis_passes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_task_analysis_ranges_PassId",
                table: "task_analysis_ranges",
                column: "PassId");

            migrationBuilder.CreateIndex(
                name: "IX_task_analysis_receipts_AnalysisId_Id",
                table: "task_analysis_receipts",
                columns: new[] { "AnalysisId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_task_analysis_receipts_PassId",
                table: "task_analysis_receipts",
                column: "PassId",
                unique: true);
            migrationBuilder.Sql("""
                CREATE TRIGGER task_analysis_range_pin BEFORE INSERT ON task_analysis_ranges BEGIN
                  SELECT CASE WHEN NOT EXISTS (
                    SELECT 1 FROM task_analysis_passes p JOIN task_analysis_files f ON f.AnalysisId=p.AnalysisId
                    WHERE p.Id=NEW.PassId AND p.AnalysisId=NEW.AnalysisId AND p.Kind='Review' AND f.FileId=NEW.FileId
                    AND f.SnapshotId=NEW.SnapshotId AND f.Sha256=NEW.SourceSha256
                    AND f.ProjectionSha256=NEW.ProjectionSha256 AND f.ProjectionCharacters=NEW.TotalCharacters)
                    THEN RAISE(ABORT,'Range source/pass binding changed') END;
                  SELECT CASE WHEN EXISTS (SELECT 1 FROM task_analysis_ranges r WHERE r.AnalysisId=NEW.AnalysisId
                    AND r.FileId=NEW.FileId AND r.Offset<NEW.End AND r.End>NEW.Offset)
                    THEN RAISE(ABORT,'Overlapping analysis ranges') END;
                END;
                CREATE TRIGGER task_analysis_range_immutable BEFORE UPDATE ON task_analysis_ranges BEGIN
                  SELECT RAISE(ABORT,'Analysis range bindings are immutable');
                END;
                CREATE TRIGGER task_analysis_receipt_pin BEFORE INSERT ON task_analysis_receipts BEGIN
                  SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM task_analysis_passes p
                    WHERE p.Id=NEW.PassId AND p.AnalysisId=NEW.AnalysisId AND p.Attempt=NEW.Attempt
                    AND p.Status='Completed' AND length(p.Conclusion)>0)
                    THEN RAISE(ABORT,'Receipt requires the exact completed pass') END;
                  SELECT CASE WHEN EXISTS (SELECT 1 FROM task_analysis_ranges r JOIN task_analysis_files f
                    ON f.AnalysisId=r.AnalysisId AND f.FileId=r.FileId WHERE r.PassId=NEW.PassId
                    AND (r.SnapshotId<>f.SnapshotId OR r.SourceSha256<>f.Sha256
                    OR r.ProjectionSha256<>f.ProjectionSha256 OR r.TotalCharacters<>f.ProjectionCharacters))
                    THEN RAISE(ABORT,'Receipt source pins changed') END;
                END;
                CREATE TRIGGER task_analysis_receipt_immutable BEFORE UPDATE ON task_analysis_receipts BEGIN
                  SELECT RAISE(ABORT,'Analysis receipts are immutable');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "task_analysis_ranges");

            migrationBuilder.DropTable(
                name: "task_analysis_receipts");

            migrationBuilder.DropColumn(
                name: "ConcurrencyLimit",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "ExecutionEpoch",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "ExecutionVersion",
                table: "task_analyses");
        }
    }
}
