using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompactTaskAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(name: "CycleStartedAt", table: "task_analysis_passes", type: "TEXT", nullable: true);
            migrationBuilder.AddColumn<long>(
                name: "ProcessingMilliseconds",
                table: "task_analysis_passes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProjectionVersion",
                table: "task_analyses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "CycleStartedAt", table: "task_analysis_passes");
            migrationBuilder.DropColumn(
                name: "ProcessingMilliseconds",
                table: "task_analysis_passes");

            migrationBuilder.DropColumn(
                name: "ProjectionVersion",
                table: "task_analyses");
        }
    }
}
