using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RecordStageRuleFixClaims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stage_rule_fix_claim_heads",
                columns: table => new
                {
                    SourceAttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FindingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    LastClaimSha256 = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_fix_claim_heads", x => new { x.SourceAttemptId, x.FindingId });
                    table.ForeignKey(
                        name: "FK_stage_rule_fix_claim_heads_stage_rule_report_validations_SourceAttemptId",
                        column: x => x.SourceAttemptId,
                        principalTable: "stage_rule_report_validations",
                        principalColumn: "AttemptId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_rule_fix_claims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceAttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FindingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TargetRoundId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ContractVersion = table.Column<string>(type: "TEXT", nullable: false),
                    SourceValidationSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    SourceDecisionEventSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                    PreviousClaimSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    ClaimSha256 = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_fix_claims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_rule_fix_claims_stage_rule_attempt_rounds_TargetRoundId",
                        column: x => x.TargetRoundId,
                         principalTable: "stage_rule_attempt_rounds",
                         principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_stage_rule_fix_claims_stage_rule_fix_claim_heads_SourceAttemptId_FindingId",
                        columns: x => new { x.SourceAttemptId, x.FindingId },
                        principalTable: "stage_rule_fix_claim_heads",
                        principalColumns: new[] { "SourceAttemptId", "FindingId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_fix_claims_RequestId",
                table: "stage_rule_fix_claims",
                column: "RequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_fix_claims_SourceAttemptId_FindingId_Revision",
                table: "stage_rule_fix_claims",
                columns: new[] { "SourceAttemptId", "FindingId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_fix_claims_TargetRoundId",
                table: "stage_rule_fix_claims",
                column: "TargetRoundId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stage_rule_fix_claims");

            migrationBuilder.DropTable(
                name: "stage_rule_fix_claim_heads");
        }
    }
}
