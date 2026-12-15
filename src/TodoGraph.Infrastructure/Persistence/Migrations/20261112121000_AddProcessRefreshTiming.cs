using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261112121000_AddProcessRefreshTiming")]
public sealed class AddProcessRefreshTiming : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>("TimingUpdatedAt", "process_refresh_operations", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>("ProcessingMilliseconds", "process_refresh_operations", type: "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<long>("WaitingMilliseconds", "process_refresh_operations", type: "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<int>("AfterExecutionSequence", "process_refresh_operations", type: "INTEGER", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE process_refresh_operations DROP COLUMN TimingUpdatedAt;");
        migrationBuilder.Sql("ALTER TABLE process_refresh_operations DROP COLUMN ProcessingMilliseconds;");
        migrationBuilder.Sql("ALTER TABLE process_refresh_operations DROP COLUMN WaitingMilliseconds;");
        migrationBuilder.Sql("ALTER TABLE process_refresh_operations DROP COLUMN AfterExecutionSequence;");
    }
}
