using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261118150000_AddArtifactCommentImages")]
public sealed class AddArtifactCommentImages : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => Rebuild(migrationBuilder, includeComments: true);
    protected override void Down(MigrationBuilder migrationBuilder) => Rebuild(migrationBuilder, includeComments: false);

    private static void Rebuild(MigrationBuilder migrationBuilder, bool includeComments)
    {
        var commentColumn = includeComments ? "ArtifactCommentId TEXT REFERENCES artifact_comments (Id) ON DELETE CASCADE," : "";
        var ownerCheck = includeComments
            ? "(TaskSupplementId IS NOT NULL) + (TaskAnalysisId IS NOT NULL) + (ArtifactCommentId IS NOT NULL) = 1"
            : "(TaskSupplementId IS NULL) <> (TaskAnalysisId IS NULL)";
        var copyFilter = includeComments ? "" : " WHERE ArtifactCommentId IS NULL";
        migrationBuilder.Sql($"""
            CREATE TABLE agent_context_images_new (
                Id TEXT NOT NULL PRIMARY KEY,
                TaskSupplementId INTEGER REFERENCES task_supplements (Id) ON DELETE CASCADE,
                TaskAnalysisId INTEGER REFERENCES task_analyses (Id) ON DELETE CASCADE,
                {commentColumn}
                Position INTEGER NOT NULL, FileName TEXT NOT NULL, ContentType TEXT NOT NULL, Content BLOB NOT NULL,
                CONSTRAINT CK_agent_context_images_owner CHECK ({ownerCheck})
            );
            INSERT INTO agent_context_images_new (Id, TaskSupplementId, TaskAnalysisId, Position, FileName, ContentType, Content)
              SELECT Id, TaskSupplementId, TaskAnalysisId, Position, FileName, ContentType, Content FROM agent_context_images{copyFilter};
            DROP TABLE agent_context_images;
            ALTER TABLE agent_context_images_new RENAME TO agent_context_images;
            CREATE UNIQUE INDEX IX_agent_context_images_TaskSupplementId_Position ON agent_context_images (TaskSupplementId, Position);
            CREATE UNIQUE INDEX IX_agent_context_images_TaskAnalysisId_Position ON agent_context_images (TaskAnalysisId, Position);
            """);
        if (includeComments)
            migrationBuilder.CreateIndex("IX_agent_context_images_ArtifactCommentId_Position", "agent_context_images", ["ArtifactCommentId", "Position"], unique: true);
    }
}
