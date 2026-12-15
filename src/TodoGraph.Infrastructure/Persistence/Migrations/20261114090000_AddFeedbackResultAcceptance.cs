using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261114090000_AddFeedbackResultAcceptance")]
public sealed class AddFeedbackResultAcceptance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "RequiresCoordinatorAcceptance", table: "process_feedback_follow_ups", type: "INTEGER", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<string>(name: "ContinuationKind", table: "process_feedback_follow_ups", type: "TEXT", nullable: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "RequiresCoordinatorAcceptance", table: "process_feedback_follow_ups");
        migrationBuilder.DropColumn(name: "ContinuationKind", table: "process_feedback_follow_ups");
    }
}
