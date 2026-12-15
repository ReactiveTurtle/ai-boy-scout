using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261116160000_AddTaskAnalysisComment")]
public sealed class AddTaskAnalysisComment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("Comment", "task_analyses", "TEXT", maxLength: 4000, nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE task_analyses DROP COLUMN Comment");
}
