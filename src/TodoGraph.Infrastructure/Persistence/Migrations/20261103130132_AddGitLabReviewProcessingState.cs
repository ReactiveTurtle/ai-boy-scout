using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGitLabReviewProcessingState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CurrentGitLabDiscussionId",
                table: "process_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CurrentGitLabDiscussionThroughSequence",
                table: "process_runs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastProcessedSequence",
                table: "gitlab_review_threads",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CurrentGitLabDiscussionId",
                table: "process_runs");

            migrationBuilder.DropColumn(
                name: "CurrentGitLabDiscussionThroughSequence",
                table: "process_runs");

            migrationBuilder.DropColumn(
                name: "LastProcessedSequence",
                table: "gitlab_review_threads");
        }
    }
}
