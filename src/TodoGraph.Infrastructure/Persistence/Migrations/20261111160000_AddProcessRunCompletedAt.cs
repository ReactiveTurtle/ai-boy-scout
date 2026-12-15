using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261111160000_AddProcessRunCompletedAt")]
public sealed class AddProcessRunCompletedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>("CompletedAt", "process_runs", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("CompletionTimeSource", "process_runs", type: "TEXT", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("CompletedAt", "process_runs");
        migrationBuilder.DropColumn("CompletionTimeSource", "process_runs");
    }
}
