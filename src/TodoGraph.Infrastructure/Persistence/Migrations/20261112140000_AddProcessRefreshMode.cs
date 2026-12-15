using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261112140000_AddProcessRefreshMode")]
public sealed class AddProcessRefreshMode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Existing queued/interrupted assessments must keep their original AI semantics.
        migrationBuilder.AddColumn<string>("Mode", "process_refresh_operations", type: "TEXT", maxLength: 32,
            nullable: false, defaultValue: "Ai");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE process_refresh_operations DROP COLUMN Mode;");
}
