using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCumulativeTaskAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AnalysisThrough",
                table: "task_analysis_files",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ProjectionCharacters",
                table: "task_analysis_files",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProjectionSha256",
                table: "task_analysis_files",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BudgetPasses",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BudgetStartedAt",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ControlAction",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ControlRequestId",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Cumulative",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CumulativeInitialized",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "MinuteLimit",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PassLimit",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PauseReason",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PauseRequested",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "task_analysis_passes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AnalysisId = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    InputJson = table.Column<string>(type: "TEXT", nullable: false),
                    SourcesJson = table.Column<string>(type: "TEXT", nullable: false),
                    Conclusion = table.Column<string>(type: "TEXT", nullable: true),
                    BlockedReason = table.Column<string>(type: "TEXT", nullable: true),
                    ChatId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    ParentPassId = table.Column<long>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_analysis_passes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_task_analysis_passes_task_analyses_AnalysisId",
                        column: x => x.AnalysisId,
                        principalTable: "task_analyses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_task_analysis_passes_AnalysisId_Id",
                table: "task_analysis_passes",
                columns: new[] { "AnalysisId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "task_analysis_passes");

            migrationBuilder.DropColumn(
                name: "AnalysisThrough",
                table: "task_analysis_files");

            migrationBuilder.DropColumn(
                name: "ProjectionCharacters",
                table: "task_analysis_files");

            migrationBuilder.DropColumn(
                name: "ProjectionSha256",
                table: "task_analysis_files");

            migrationBuilder.DropColumn(
                name: "BudgetPasses",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "BudgetStartedAt",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "ControlAction",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "ControlRequestId",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "Cumulative",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "CumulativeInitialized",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "MinuteLimit",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "PassLimit",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "PauseReason",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "PauseRequested",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "task_analyses");
        }
    }
}
