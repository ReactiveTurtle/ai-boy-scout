using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261113093000_AddRecoveryAssessments")]
public sealed class AddRecoveryAssessments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("process_recovery_assessments", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            WorkId = table.Column<long>(type: "INTEGER", nullable: false),
            ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
            TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
            RunId = table.Column<Guid>(type: "TEXT", nullable: false),
            RequestId = table.Column<string>(type: "TEXT", nullable: false),
            InputRevision = table.Column<string>(type: "TEXT", nullable: false),
            ContextJson = table.Column<string>(type: "TEXT", nullable: false),
            Status = table.Column<string>(type: "TEXT", nullable: false),
            ChatId = table.Column<Guid>(type: "TEXT", nullable: true),
            DecisionJson = table.Column<string>(type: "TEXT", nullable: true),
            Error = table.Column<string>(type: "TEXT", nullable: true),
            CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_process_recovery_assessments", item => item.Id);
            table.ForeignKey("FK_process_recovery_assessments_process_feedback_follow_ups_WorkId", item => item.WorkId,
                "process_feedback_follow_ups", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_process_recovery_assessments_WorkId_RequestId_InputRevision", "process_recovery_assessments",
            new[] { "WorkId", "RequestId", "InputRevision" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("process_recovery_assessments");
}
