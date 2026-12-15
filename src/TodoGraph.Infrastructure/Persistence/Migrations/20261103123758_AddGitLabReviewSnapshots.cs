using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGitLabReviewSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "gitlab_approvals",
                columns: table => new
                {
                    ProjectTaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<long>(type: "INTEGER", nullable: false),
                    Username = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gitlab_approvals", x => new { x.ProjectTaskId, x.UserId });
                });

            migrationBuilder.CreateTable(
                name: "gitlab_merge_request_reviews",
                columns: table => new
                {
                    ProjectTaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    MergeRequestUrl = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    ApprovalsRequired = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSynchronizedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gitlab_merge_request_reviews", x => x.ProjectTaskId);
                });

            migrationBuilder.CreateTable(
                name: "gitlab_review_threads",
                columns: table => new
                {
                    ProjectTaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DiscussionId = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    IsResolvedInGitLab = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastSynchronizedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gitlab_review_threads", x => new { x.ProjectTaskId, x.DiscussionId });
                });

            migrationBuilder.CreateTable(
                name: "gitlab_review_thread_entries",
                columns: table => new
                {
                    ProjectTaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DiscussionId = table.Column<string>(type: "TEXT", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    GitLabNoteId = table.Column<string>(type: "TEXT", nullable: true),
                    AuthorUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gitlab_review_thread_entries", x => new { x.ProjectTaskId, x.DiscussionId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_gitlab_review_thread_entries_gitlab_review_threads_ProjectTaskId_DiscussionId",
                        columns: x => new { x.ProjectTaskId, x.DiscussionId },
                        principalTable: "gitlab_review_threads",
                        principalColumns: new[] { "ProjectTaskId", "DiscussionId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_gitlab_review_thread_entries_ProjectTaskId_GitLabNoteId",
                table: "gitlab_review_thread_entries",
                columns: new[] { "ProjectTaskId", "GitLabNoteId" },
                unique: true,
                filter: "\"GitLabNoteId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "gitlab_approvals");

            migrationBuilder.DropTable(
                name: "gitlab_merge_request_reviews");

            migrationBuilder.DropTable(
                name: "gitlab_review_thread_entries");

            migrationBuilder.DropTable(
                name: "gitlab_review_threads");
        }
    }
}
