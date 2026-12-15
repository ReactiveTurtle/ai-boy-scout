using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStagePromptPhases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AfterInstructions",
                table: "process_stages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BeforeInstructions",
                table: "process_stages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AfterInstructions",
                table: "process_stage_snapshots",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BeforeInstructions",
                table: "process_stage_snapshots",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AfterInstructions",
                table: "process_stages");

            migrationBuilder.DropColumn(
                name: "BeforeInstructions",
                table: "process_stages");

            migrationBuilder.DropColumn(
                name: "AfterInstructions",
                table: "process_stage_snapshots");

            migrationBuilder.DropColumn(
                name: "BeforeInstructions",
                table: "process_stage_snapshots");
        }
    }
}
