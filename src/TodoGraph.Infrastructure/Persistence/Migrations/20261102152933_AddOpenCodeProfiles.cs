using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOpenCodeProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OpenCodeModel",
                table: "processes",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OpenCodePrompt",
                table: "processes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OpenCodeModelOverride",
                table: "process_stages",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BasePrompt",
                table: "process_stage_snapshots",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "process_stage_snapshots",
                type: "TEXT",
                maxLength: 256,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OpenCodeModel",
                table: "processes");

            migrationBuilder.DropColumn(
                name: "OpenCodePrompt",
                table: "processes");

            migrationBuilder.DropColumn(
                name: "OpenCodeModelOverride",
                table: "process_stages");

            migrationBuilder.DropColumn(
                name: "BasePrompt",
                table: "process_stage_snapshots");

            migrationBuilder.DropColumn(
                name: "Model",
                table: "process_stage_snapshots");
        }
    }
}
