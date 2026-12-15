using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskAnalysisEntryProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "task_analysis_entries",
                columns: table => new
                {
                    AnalysisId = table.Column<long>(type: "INTEGER", nullable: false),
                    FileId = table.Column<int>(type: "INTEGER", nullable: false),
                    Section = table.Column<string>(type: "TEXT", nullable: false),
                    Index = table.Column<int>(type: "INTEGER", nullable: false),
                    SourcePointer = table.Column<string>(type: "TEXT", nullable: false),
                    Representation = table.Column<string>(type: "TEXT", nullable: false),
                    RepresentationSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Characters = table.Column<int>(type: "INTEGER", nullable: false),
                    ReadThrough = table.Column<int>(type: "INTEGER", nullable: false),
                    ReviewStatus = table.Column<string>(type: "TEXT", nullable: false),
                    ReviewNote = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_analysis_entries", x => new { x.AnalysisId, x.FileId, x.Section, x.Index });
                    table.ForeignKey(
                        name: "FK_task_analysis_entries_task_analysis_files_AnalysisId_FileId",
                        columns: x => new { x.AnalysisId, x.FileId },
                        principalTable: "task_analysis_files",
                        principalColumns: new[] { "AnalysisId", "FileId" },
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "task_analysis_entries");
        }
    }
}
