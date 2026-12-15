using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261112180000_AddFeedbackFollowUps")]
public sealed class AddFeedbackFollowUps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("process_feedback_follow_ups", table => new
        {
            Id = table.Column<long>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
            DecisionId = table.Column<string>(type: "TEXT", nullable: false),
            Position = table.Column<int>(type: "INTEGER", nullable: false),
            Kind = table.Column<string>(type: "TEXT", nullable: false),
            Assignment = table.Column<string>(type: "TEXT", nullable: false),
            AcceptanceCriteria = table.Column<string>(type: "TEXT", nullable: false),
            Status = table.Column<string>(type: "TEXT", nullable: false),
            SourceContext = table.Column<string>(type: "TEXT", nullable: false),
            ProcessRevision = table.Column<int>(type: "INTEGER", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_process_feedback_follow_ups", item => item.Id);
            table.ForeignKey("FK_process_feedback_follow_ups_processes_ProcessId", item => item.ProcessId,
                "processes", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_process_feedback_follow_ups_ProcessId_Id", "process_feedback_follow_ups", new[] { "ProcessId", "Id" });
        migrationBuilder.CreateIndex("IX_process_feedback_follow_ups_ProcessId_DecisionId_Position", "process_feedback_follow_ups",
            new[] { "ProcessId", "DecisionId", "Position" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("process_feedback_follow_ups");
}
