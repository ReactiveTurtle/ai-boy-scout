using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StampRuleReviewSourceVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DecisionEventsJson",
                table: "rule_review_generations",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<Guid>(
                name: "RuleSetId",
                table: "rule_review_generations",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql("UPDATE rule_review_generations SET RuleSetId = (SELECT RuleSetId FROM task_rule_reviews WHERE task_rule_reviews.TaskId = rule_review_generations.TaskId)");

            migrationBuilder.CreateIndex(
                name: "IX_rule_review_generations_RuleSetId",
                table: "rule_review_generations",
                column: "RuleSetId");

            migrationBuilder.AddForeignKey(
                name: "FK_rule_review_generations_project_rule_sets_RuleSetId",
                table: "rule_review_generations",
                column: "RuleSetId",
                principalTable: "project_rule_sets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_rule_review_generations_project_rule_sets_RuleSetId",
                table: "rule_review_generations");

            migrationBuilder.DropIndex(
                name: "IX_rule_review_generations_RuleSetId",
                table: "rule_review_generations");

            migrationBuilder.DropColumn(
                name: "DecisionEventsJson",
                table: "rule_review_generations");

            migrationBuilder.DropColumn(
                name: "RuleSetId",
                table: "rule_review_generations");
        }
    }
}
