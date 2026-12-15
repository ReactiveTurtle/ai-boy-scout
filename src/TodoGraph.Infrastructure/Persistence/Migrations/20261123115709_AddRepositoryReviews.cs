using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRepositoryReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "repository_review_comments",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    RepositoryPath = table.Column<string>(type: "TEXT", nullable: false),
                    Directory = table.Column<string>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    TargetJson = table.Column<string>(type: "TEXT", nullable: false),
                    Patch = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Resolved = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_review_comments", x => x.Sequence);
                    table.UniqueConstraint("AK_repository_review_comments_Id", x => x.Id);
                    table.ForeignKey(
                        name: "FK_repository_review_comments_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "repository_review_jobs",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    ActiveScope = table.Column<string>(type: "TEXT", nullable: true),
                    Directory = table.Column<string>(type: "TEXT", nullable: false),
                    Model = table.Column<string>(type: "TEXT", nullable: false),
                    Variant = table.Column<string>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    LeaseOwner = table.Column<string>(type: "TEXT", nullable: true),
                    LeaseUntil = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_review_jobs", x => x.Sequence);
                    table.UniqueConstraint("AK_repository_review_jobs_Id", x => x.Id);
                    table.ForeignKey(
                        name: "FK_repository_review_jobs_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "repository_review_decisions",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CommentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExpectedRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    Resolved = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_review_decisions", x => new { x.ProjectId, x.RequestId });
                    table.ForeignKey(
                        name: "FK_repository_review_decisions_repository_review_comments_CommentId",
                        column: x => x.CommentId,
                        principalTable: "repository_review_comments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "repository_review_items",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JobId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CommentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CommentRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    ContextJson = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    ChatId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Reply = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_review_items", x => x.Sequence);
                    table.ForeignKey(
                        name: "FK_repository_review_items_repository_review_comments_CommentId",
                        column: x => x.CommentId,
                        principalTable: "repository_review_comments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_repository_review_items_repository_review_jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "repository_review_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_comments_ProjectId_RequestId",
                table: "repository_review_comments",
                columns: new[] { "ProjectId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_comments_ProjectId_Scope_Sequence",
                table: "repository_review_comments",
                columns: new[] { "ProjectId", "Scope", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_decisions_CommentId",
                table: "repository_review_decisions",
                column: "CommentId");

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_items_CommentId_Sequence",
                table: "repository_review_items",
                columns: new[] { "CommentId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_items_Id",
                table: "repository_review_items",
                column: "Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_items_JobId_CommentId",
                table: "repository_review_items",
                columns: new[] { "JobId", "CommentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_jobs_ProjectId_ActiveScope",
                table: "repository_review_jobs",
                columns: new[] { "ProjectId", "ActiveScope" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_jobs_ProjectId_RequestId",
                table: "repository_review_jobs",
                columns: new[] { "ProjectId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repository_review_jobs_ProjectId_Scope_Sequence",
                table: "repository_review_jobs",
                columns: new[] { "ProjectId", "Scope", "Sequence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "repository_review_decisions");

            migrationBuilder.DropTable(
                name: "repository_review_items");

            migrationBuilder.DropTable(
                name: "repository_review_comments");

            migrationBuilder.DropTable(
                name: "repository_review_jobs");
        }
    }
}
