using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261113120000_AddRecoveryAuthorizations")]
public sealed class AddRecoveryAuthorizations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("process_recovery_authorizations", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            AssessmentId = table.Column<Guid>(type: "TEXT", nullable: false),
            TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
            RunId = table.Column<Guid>(type: "TEXT", nullable: false),
            ExecutionId = table.Column<Guid>(type: "TEXT", nullable: false),
            InteractionId = table.Column<Guid>(type: "TEXT", nullable: false),
            ContinuationJson = table.Column<string>(type: "TEXT", nullable: false),
            Status = table.Column<string>(type: "TEXT", nullable: false),
            EnvelopeJson = table.Column<string>(type: "TEXT", nullable: true),
            Error = table.Column<string>(type: "TEXT", nullable: true),
            CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_process_recovery_authorizations", item => item.Id);
            table.ForeignKey("FK_process_recovery_authorizations_process_recovery_assessments_AssessmentId", item => item.AssessmentId,
                "process_recovery_assessments", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_process_recovery_authorizations_AssessmentId", "process_recovery_authorizations", "AssessmentId", unique: true);
        migrationBuilder.CreateIndex("IX_process_recovery_authorizations_RunId_ExecutionId_InteractionId", "process_recovery_authorizations",
            new[] { "RunId", "ExecutionId", "InteractionId" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("process_recovery_authorizations");
}
