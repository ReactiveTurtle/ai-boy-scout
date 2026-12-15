using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PinStageRuleAttemptInputs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stage_rule_attempt_rounds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BatchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                    InputsJson = table.Column<string>(type: "TEXT", nullable: false),
                    InputsSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    RoundSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_attempt_rounds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_rule_attempt_rounds_stage_rule_check_batches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "stage_rule_check_batches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_rule_check_attempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RoundId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CheckId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_check_attempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_rule_check_attempts_stage_rule_attempt_rounds_RoundId",
                        column: x => x.RoundId,
                        principalTable: "stage_rule_attempt_rounds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_stage_rule_check_attempts_stage_rule_check_jobs_CheckId",
                        column: x => x.CheckId,
                        principalTable: "stage_rule_check_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_attempt_rounds_BatchId",
                table: "stage_rule_attempt_rounds",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_attempt_rounds_RequestId",
                table: "stage_rule_attempt_rounds",
                column: "RequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_check_attempts_CheckId",
                table: "stage_rule_check_attempts",
                column: "CheckId");

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_check_attempts_RoundId_CheckId",
                table: "stage_rule_check_attempts",
                columns: new[] { "RoundId", "CheckId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stage_rule_check_attempts");

            migrationBuilder.DropTable(
                name: "stage_rule_attempt_rounds");
        }
    }
}
