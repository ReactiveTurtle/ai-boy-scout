using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOpenCodeVariants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OpenCodeVariant",
                table: "processes",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OpenCodeVariantOverride",
                table: "process_stages",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Variant",
                table: "process_stage_snapshots",
                type: "TEXT",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OpenCodeVariant",
                table: "processes");

            migrationBuilder.DropColumn(
                name: "OpenCodeVariantOverride",
                table: "process_stages");

            migrationBuilder.DropColumn(
                name: "Variant",
                table: "process_stage_snapshots");
        }
    }
}
