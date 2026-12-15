using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261118170000_AddArtifactRoles")]
public sealed class AddArtifactRoles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("Role", "process_artifacts", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("Role", "project_task_images", type: "TEXT", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The preceding generated target model already contains Role. An EF rebuild would retain it
        // while deleting this migration's history entry, causing duplicate columns on re-upgrade.
        migrationBuilder.Sql("ALTER TABLE process_artifacts DROP COLUMN Role");
        migrationBuilder.Sql("ALTER TABLE project_task_images DROP COLUMN Role");
    }
}
