using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261112120000_AddProcessRefreshProgress")]
public sealed class AddProcessRefreshProgress : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("ProgressJson", "process_refresh_operations", type: "TEXT", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        // The preceding hand-written migration has no TargetModel for EF's table-rebuild path.
        // Our bundled SQLite supports native DROP COLUMN; no other table data is affected.
        migrationBuilder.Sql("ALTER TABLE process_refresh_operations DROP COLUMN ProgressJson;");
}
