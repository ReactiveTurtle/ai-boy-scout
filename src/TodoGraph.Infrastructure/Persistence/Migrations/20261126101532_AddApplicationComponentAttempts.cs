using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationComponentAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_application_launch_attempts_ActiveOwner",
                table: "application_launch_attempts");

            migrationBuilder.AddColumn<string>(
                name: "ComponentKey",
                table: "application_launch_attempts",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                collation: "NOCASE");

            migrationBuilder.CreateIndex(
                name: "UX_application_launch_attempts_ActiveOwner",
                table: "application_launch_attempts",
                columns: new[] { "ProjectId", "TaskId", "ComponentKey" },
                unique: true,
                filter: "State NOT IN ('Completed', 'Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_application_launch_attempts_ActiveOwner",
                table: "application_launch_attempts");

            migrationBuilder.DropColumn(
                name: "ComponentKey",
                table: "application_launch_attempts");

            migrationBuilder.CreateIndex(
                name: "UX_application_launch_attempts_ActiveOwner",
                table: "application_launch_attempts",
                columns: new[] { "ProjectId", "TaskId" },
                unique: true,
                filter: "State NOT IN ('Completed', 'Cancelled')");
        }
    }
}
