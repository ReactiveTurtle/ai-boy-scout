using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DispatchStageRuleCheckers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stage_rule_dispatch_rounds",
                columns: table => new
                {
                    RoundId = table.Column<Guid>(type: "TEXT", nullable: false),
                    BatchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    IsCurrent = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ContractVersion = table.Column<string>(type: "TEXT", nullable: false),
                    InputsSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    AssignmentsSha256 = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_dispatch_rounds", x => x.RoundId);
                    table.ForeignKey(
                        name: "FK_stage_rule_dispatch_rounds_stage_rule_attempt_rounds_RoundId",
                        column: x => x.RoundId,
                        principalTable: "stage_rule_attempt_rounds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_stage_rule_dispatch_rounds_stage_rule_check_batches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "stage_rule_check_batches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_rule_attempt_dispatches",
                columns: table => new
                {
                    AttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RoundId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Phase = table.Column<string>(type: "TEXT", nullable: false),
                    ChatId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LeaseOwner = table.Column<string>(type: "TEXT", nullable: true),
                    LeaseUntil = table.Column<long>(type: "INTEGER", nullable: false),
                    Epoch = table.Column<long>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    AnswerText = table.Column<string>(type: "TEXT", nullable: true),
                    AnswerSha256 = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_rule_attempt_dispatches", x => x.AttemptId);
                    table.ForeignKey(
                        name: "FK_stage_rule_attempt_dispatches_stage_rule_check_attempts_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "stage_rule_check_attempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_stage_rule_attempt_dispatches_stage_rule_dispatch_rounds_RoundId",
                        column: x => x.RoundId,
                        principalTable: "stage_rule_dispatch_rounds",
                        principalColumn: "RoundId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_attempt_dispatches_ChatId",
                table: "stage_rule_attempt_dispatches",
                column: "ChatId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_attempt_dispatches_RoundId",
                table: "stage_rule_attempt_dispatches",
                column: "RoundId");

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_dispatch_rounds_BatchId",
                table: "stage_rule_dispatch_rounds",
                column: "BatchId",
                unique: true,
                filter: "\"IsCurrent\" = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stage_rule_attempt_dispatches");

            migrationBuilder.DropTable(
                name: "stage_rule_dispatch_rounds");
        }
    }
}
