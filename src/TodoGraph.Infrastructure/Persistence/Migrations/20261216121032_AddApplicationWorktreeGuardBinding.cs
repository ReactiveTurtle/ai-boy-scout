using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationWorktreeGuardBinding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WorktreeGuardContract",
                table: "project_application_launch_bindings",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorktreeGuardRepository",
                table: "project_application_launch_bindings",
                type: "TEXT",
                maxLength: 4096,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WorktreeGuardContract",
                table: "project_application_launch_bindings");

            migrationBuilder.DropColumn(
                name: "WorktreeGuardRepository",
                table: "project_application_launch_bindings");
        }
    }
}
