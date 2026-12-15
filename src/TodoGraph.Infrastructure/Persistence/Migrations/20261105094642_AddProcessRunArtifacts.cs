using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessRunArtifacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CurrentArtifactId",
                table: "process_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "process_artifacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", nullable: false),
                    Content = table.Column<string>(type: "TEXT", nullable: false),
                    SourceSystem = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SourceId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    SourceGroupId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    AuthorUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    StageExecutionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SourceArtifactId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_artifacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_artifacts_process_artifacts_SourceArtifactId",
                        column: x => x.SourceArtifactId,
                        principalTable: "process_artifacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_process_artifacts_process_run_stage_executions_StageExecutionId",
                        column: x => x.StageExecutionId,
                        principalTable: "process_run_stage_executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_process_artifacts_process_runs_ProcessRunId",
                        column: x => x.ProcessRunId,
                        principalTable: "process_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql(
                "WITH legacy_comments AS (" +
                " SELECT lower(hex(randomblob(16))) AS generated_id, r.Id AS process_run_id, e.DiscussionId AS discussion_id, " +
                " e.GitLabNoteId AS note_id, e.AuthorUserId AS author_id, e.Text AS comment_text, e.OccurredAt AS occurred_at, " +
                " CASE WHEN e.Sequence <= t.LastProcessedSequence THEN 'Processed' ELSE 'Pending' END AS artifact_status " +
                " FROM gitlab_review_thread_entries e " +
                " INNER JOIN process_runs r ON r.ProjectTaskId = e.ProjectTaskId " +
                " INNER JOIN gitlab_review_threads t ON t.ProjectTaskId = e.ProjectTaskId AND t.DiscussionId = e.DiscussionId " +
                " WHERE e.Kind = 'ReviewerComment' AND e.GitLabNoteId IS NOT NULL" +
                ") " +
                "INSERT INTO process_artifacts (Id, ProcessRunId, Kind, Name, ContentType, Content, SourceSystem, SourceId, SourceGroupId, AuthorUserId, StageExecutionId, SourceArtifactId, Status, CreatedAt, CompletedAt) " +
                "SELECT substr(generated_id,1,8)||'-'||substr(generated_id,9,4)||'-'||substr(generated_id,13,4)||'-'||substr(generated_id,17,4)||'-'||substr(generated_id,21,12), " +
                " process_run_id, 'GitLabReviewComment', 'GitLab note '||note_id, 'text/plain', comment_text, 'GitLab', note_id, discussion_id, author_id, NULL, NULL, artifact_status, occurred_at, " +
                " CASE WHEN artifact_status = 'Processed' THEN occurred_at ELSE NULL END FROM legacy_comments;");

            migrationBuilder.CreateIndex(
                name: "IX_process_artifacts_ProcessRunId_Kind_SourceSystem_SourceId",
                table: "process_artifacts",
                columns: new[] { "ProcessRunId", "Kind", "SourceSystem", "SourceId" },
                unique: true,
                filter: "\"SourceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_process_artifacts_SourceArtifactId",
                table: "process_artifacts",
                column: "SourceArtifactId");

            migrationBuilder.CreateIndex(
                name: "IX_process_artifacts_StageExecutionId",
                table: "process_artifacts",
                column: "StageExecutionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "process_artifacts");

            migrationBuilder.DropColumn(
                name: "CurrentArtifactId",
                table: "process_runs");
        }
    }
}
