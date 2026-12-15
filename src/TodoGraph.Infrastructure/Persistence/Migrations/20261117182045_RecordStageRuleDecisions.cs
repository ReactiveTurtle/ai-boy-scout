using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RecordStageRuleDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stage_rule_decision_heads",
                columns: table => new
                {
                    AttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    LastEventSha256 = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_decision_heads", x => x.AttemptId);
                    table.ForeignKey(
                        name: "FK_stage_rule_decision_heads_stage_rule_report_validations_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "stage_rule_report_validations",
                        principalColumn: "AttemptId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_rule_decision_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    FindingId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ValidationSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                    PreviousEventSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    EventSha256 = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_decision_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_rule_decision_events_stage_rule_decision_heads_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "stage_rule_decision_heads",
                        principalColumn: "AttemptId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_decision_events_AttemptId_Revision",
                table: "stage_rule_decision_events",
                columns: new[] { "AttemptId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_decision_events_RequestId",
                table: "stage_rule_decision_events",
                column: "RequestId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stage_rule_decision_events");

            migrationBuilder.DropTable(
                name: "stage_rule_decision_heads");
        }
    }
}
