using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261118140000_AddTaskAnalysisContextImages")]
public sealed class AddTaskAnalysisContextImages : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE agent_context_images_new (
            Id TEXT NOT NULL PRIMARY KEY,
            TaskSupplementId INTEGER REFERENCES task_supplements (Id) ON DELETE CASCADE,
            TaskAnalysisId INTEGER REFERENCES task_analyses (Id) ON DELETE CASCADE,
            Position INTEGER NOT NULL, FileName TEXT NOT NULL, ContentType TEXT NOT NULL, Content BLOB NOT NULL,
            CONSTRAINT CK_agent_context_images_owner CHECK ((TaskSupplementId IS NULL) <> (TaskAnalysisId IS NULL))
        );
        INSERT INTO agent_context_images_new (Id, TaskSupplementId, Position, FileName, ContentType, Content)
          SELECT Id, TaskSupplementId, Position, FileName, ContentType, Content FROM agent_context_images;
        DROP TABLE agent_context_images;
        ALTER TABLE agent_context_images_new RENAME TO agent_context_images;
        CREATE UNIQUE INDEX IX_agent_context_images_TaskSupplementId_Position ON agent_context_images (TaskSupplementId, Position);
        CREATE UNIQUE INDEX IX_agent_context_images_TaskAnalysisId_Position ON agent_context_images (TaskAnalysisId, Position);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE agent_context_images_previous (
            Id TEXT NOT NULL PRIMARY KEY,
            TaskSupplementId INTEGER NOT NULL REFERENCES task_supplements (Id) ON DELETE CASCADE,
            Position INTEGER NOT NULL, FileName TEXT NOT NULL, ContentType TEXT NOT NULL, Content BLOB NOT NULL
        );
        INSERT INTO agent_context_images_previous (Id, TaskSupplementId, Position, FileName, ContentType, Content)
          SELECT Id, TaskSupplementId, Position, FileName, ContentType, Content FROM agent_context_images WHERE TaskSupplementId IS NOT NULL;
        DROP TABLE agent_context_images;
        ALTER TABLE agent_context_images_previous RENAME TO agent_context_images;
        CREATE UNIQUE INDEX IX_agent_context_images_TaskSupplementId_Position ON agent_context_images (TaskSupplementId, Position);
        """);
}
