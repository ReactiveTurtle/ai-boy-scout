using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBuiltInDefaultProcess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsBuiltInDefault",
                table: "processes",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_processes_IsBuiltInDefault",
                table: "processes",
                column: "IsBuiltInDefault",
                unique: true,
                filter: "\"IsBuiltInDefault\" = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_processes_IsBuiltInDefault",
                table: "processes");

            migrationBuilder.DropColumn(
                name: "IsBuiltInDefault",
                table: "processes");
        }
    }
}
