using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DispatchStageRuleFindingRechecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stage_rule_finding_recheck_dispatches",
                columns: table => new
                {
                    RecheckId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ContractVersion = table.Column<string>(type: "TEXT", nullable: false),
                    InputsSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    DispatchSha256 = table.Column<string>(type: "TEXT", nullable: false),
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
                    table.PrimaryKey("PK_stage_rule_finding_recheck_dispatches", x => x.RecheckId);
                    table.ForeignKey(
                        name: "FK_stage_rule_finding_recheck_dispatches_stage_rule_finding_rechecks_RecheckId",
                        column: x => x.RecheckId,
                        principalTable: "stage_rule_finding_rechecks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stage_rule_finding_recheck_dispatches_ChatId",
                table: "stage_rule_finding_recheck_dispatches",
                column: "ChatId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stage_rule_finding_recheck_dispatches");
        }
    }
}
