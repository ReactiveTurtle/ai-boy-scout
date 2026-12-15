using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PrepareStageRuleFindingRechecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stage_rule_finding_rechecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ClaimId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ContractVersion = table.Column<string>(type: "TEXT", nullable: false),
                    InputContractVersion = table.Column<string>(type: "TEXT", nullable: false),
                    ReportContractVersion = table.Column<string>(type: "TEXT", nullable: false),
                    InputsSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                    JobSha256 = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_finding_rechecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_rule_finding_rechecks_stage_rule_fix_claims_ClaimId",
                        column: x => x.ClaimId,
                        principalTable: "stage_rule_fix_claims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_finding_rechecks_ClaimId",
                table: "stage_rule_finding_rechecks",
                column: "ClaimId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_finding_rechecks_RequestId",
                table: "stage_rule_finding_rechecks",
                column: "RequestId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stage_rule_finding_rechecks");
        }
    }
}
