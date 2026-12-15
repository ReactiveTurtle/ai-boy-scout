using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261113130000_AddRecoveryScheduling")]
public sealed class AddRecoveryScheduling : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("process_recovery_scans", table => new
        {
            WorkId = table.Column<long>(type: "INTEGER", nullable: false),
            Cursor = table.Column<string>(type: "TEXT", nullable: true),
            NextScanAt = table.Column<long>(type: "INTEGER", nullable: false),
            Error = table.Column<string>(type: "TEXT", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_process_recovery_scans", item => item.WorkId);
            table.ForeignKey("FK_process_recovery_scans_process_feedback_follow_ups_WorkId", item => item.WorkId, "process_feedback_follow_ups", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateTable("process_recovery_candidates", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            WorkId = table.Column<long>(type: "INTEGER", nullable: false),
            RequestId = table.Column<string>(type: "TEXT", nullable: false),
            ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
            TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
            RunId = table.Column<Guid>(type: "TEXT", nullable: false),
            Status = table.Column<string>(type: "TEXT", nullable: false),
            AssessmentId = table.Column<Guid>(type: "TEXT", nullable: true),
            AuthorizationId = table.Column<Guid>(type: "TEXT", nullable: true),
            LeaseId = table.Column<Guid>(type: "TEXT", nullable: true),
            LeaseUntil = table.Column<long>(type: "INTEGER", nullable: false),
            Attempts = table.Column<int>(type: "INTEGER", nullable: false),
            Error = table.Column<string>(type: "TEXT", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_process_recovery_candidates", item => item.Id);
            table.ForeignKey("FK_process_recovery_candidates_process_feedback_follow_ups_WorkId", item => item.WorkId, "process_feedback_follow_ups", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_process_recovery_candidates_WorkId_RequestId", "process_recovery_candidates", new[] { "WorkId", "RequestId" }, unique: true);
        migrationBuilder.CreateIndex("IX_process_recovery_candidates_Status_LeaseUntil", "process_recovery_candidates", new[] { "Status", "LeaseUntil" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("process_recovery_candidates");
        migrationBuilder.DropTable("process_recovery_scans");
    }
}
