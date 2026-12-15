using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskFileComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "task_file_comments",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: false),
                    TargetJson = table.Column<string>(type: "TEXT", nullable: false),
                    Patch = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_file_comments", x => x.Sequence);
                    table.ForeignKey(
                        name: "FK_task_file_comments_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_task_file_comments_Id",
                table: "task_file_comments",
                column: "Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_task_file_comments_ProjectId",
                table: "task_file_comments",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_task_file_comments_TaskId_RequestId",
                table: "task_file_comments",
                columns: new[] { "TaskId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_task_file_comments_TaskId_Sequence",
                table: "task_file_comments",
                columns: new[] { "TaskId", "Sequence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "task_file_comments");
        }
    }
}
