using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentPurposesAndLineComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DocumentType",
                table: "process_artifacts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EndLine",
                table: "artifact_comments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuotedText",
                table: "artifact_comments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StartLine",
                table: "artifact_comments",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DocumentType",
                table: "process_artifacts");

            migrationBuilder.DropColumn(
                name: "EndLine",
                table: "artifact_comments");

            migrationBuilder.DropColumn(
                name: "QuotedText",
                table: "artifact_comments");

            migrationBuilder.DropColumn(
                name: "StartLine",
                table: "artifact_comments");
        }
    }
}
