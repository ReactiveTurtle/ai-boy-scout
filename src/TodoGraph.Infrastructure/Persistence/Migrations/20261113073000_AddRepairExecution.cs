using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261113073000_AddRepairExecution")]
public sealed class AddRepairExecution : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("Attempt", "process_feedback_follow_ups", type: "INTEGER", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<Guid>("ChatId", "process_feedback_follow_ups", type: "TEXT", nullable: true);
        foreach (var name in new[] { "ProfileId", "ProfileRevision", "WorkReport", "VerificationResult", "Error" })
            migrationBuilder.AddColumn<string>(name, "process_feedback_follow_ups", type: "TEXT", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var name in new[] { "Attempt", "ChatId", "ProfileId", "ProfileRevision", "WorkReport", "VerificationResult", "Error" })
            migrationBuilder.DropColumn(name, "process_feedback_follow_ups");
    }
}
