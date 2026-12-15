using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261118120000_AddBlockedRepairReviews")]
public sealed class AddBlockedRepairReviews : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("blocked_repair_reviews", table => new
        {
            Id = table.Column<long>("INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
            RequestId = table.Column<Guid>("TEXT", nullable: false),
            WorkId = table.Column<long>("INTEGER", nullable: false),
            Attempt = table.Column<int>("INTEGER", nullable: false),
            RepairRevision = table.Column<int>("INTEGER", nullable: false),
            Comment = table.Column<string>("TEXT", nullable: true),
            EvidenceJson = table.Column<string>("TEXT", nullable: false),
            Status = table.Column<string>("TEXT", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false),
            StartedAt = table.Column<DateTimeOffset>("TEXT", nullable: true),
            FinishedAt = table.Column<DateTimeOffset>("TEXT", nullable: true),
            Conclusion = table.Column<string>("TEXT", nullable: true),
            NextStep = table.Column<string>("TEXT", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_blocked_repair_reviews", item => item.Id);
            table.ForeignKey("FK_blocked_repair_reviews_process_feedback_follow_ups_WorkId", item => item.WorkId,
                "process_feedback_follow_ups", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_blocked_repair_reviews_WorkId_RequestId", "blocked_repair_reviews", new[] { "WorkId", "RequestId" }, unique: true);
        migrationBuilder.CreateIndex("IX_blocked_repair_reviews_WorkId_Attempt", "blocked_repair_reviews", new[] { "WorkId", "Attempt" }, unique: true,
            filter: "\"Status\" IN ('Queued', 'Running')");
        migrationBuilder.CreateIndex("IX_blocked_repair_reviews_Status_Id", "blocked_repair_reviews", new[] { "Status", "Id" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("blocked_repair_reviews");
}
