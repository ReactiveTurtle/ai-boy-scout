using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261118130000_AddAgentContextImages")]
public sealed class AddAgentContextImages : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("agent_context_images", table => new
        {
            Id = table.Column<Guid>("TEXT", nullable: false),
            TaskSupplementId = table.Column<long>("INTEGER", nullable: false),
            Position = table.Column<int>("INTEGER", nullable: false),
            FileName = table.Column<string>("TEXT", nullable: false),
            ContentType = table.Column<string>("TEXT", nullable: false),
            Content = table.Column<byte[]>("BLOB", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_agent_context_images", item => item.Id);
            table.ForeignKey("FK_agent_context_images_task_supplements_TaskSupplementId", item => item.TaskSupplementId,
                "task_supplements", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_agent_context_images_TaskSupplementId_Position", "agent_context_images",
            new[] { "TaskSupplementId", "Position" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("agent_context_images");
}
