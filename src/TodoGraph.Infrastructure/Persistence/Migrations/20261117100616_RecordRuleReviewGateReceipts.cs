using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RecordRuleReviewGateReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rule_review_gate_receipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceExecutionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TargetStageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    GenerationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GenerationRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    RequirementRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    InputFingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    AllowedWithExceptions = table.Column<bool>(type: "INTEGER", nullable: false),
                    CheckedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rule_review_gate_receipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_rule_review_gate_receipts_rule_review_generations_GenerationId",
                        column: x => x.GenerationId,
                        principalTable: "rule_review_generations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rule_review_gate_receipts_GenerationId",
                table: "rule_review_gate_receipts",
                column: "GenerationId");

            migrationBuilder.CreateIndex(
                name: "IX_rule_review_gate_receipts_TaskId_CheckedAt",
                table: "rule_review_gate_receipts",
                columns: new[] { "TaskId", "CheckedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rule_review_gate_receipts");
        }
    }
}
