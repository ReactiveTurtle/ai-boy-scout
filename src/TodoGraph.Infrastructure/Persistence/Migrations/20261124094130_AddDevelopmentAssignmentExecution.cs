using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDevelopmentAssignmentExecution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ChatCreationStarted",
                table: "development_assignments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ContextJson",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContextRevision",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ContextRunId",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Contract",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Directory",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DispatchRequestId",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Error",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExecutorChatId",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResultJson",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "development_assignments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "State",
                table: "development_assignments",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Recorded");

            migrationBuilder.AddColumn<bool>(
                name: "SubmissionStarted",
                table: "development_assignments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Variant",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_development_assignments_State_Id",
                table: "development_assignments",
                columns: new[] { "State", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_development_assignments_State_Id",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "ChatCreationStarted",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "ContextJson",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "ContextRevision",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "ContextRunId",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "Contract",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "Directory",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "DispatchRequestId",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "Error",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "ExecutorChatId",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "Model",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "ResultJson",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "State",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "SubmissionStarted",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "Variant",
                table: "development_assignments");
        }
    }
}
