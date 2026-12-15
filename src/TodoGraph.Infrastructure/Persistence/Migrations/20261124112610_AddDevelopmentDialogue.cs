using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDevelopmentDialogue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "RunId",
                table: "task_supplements",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<bool>(
                name: "DialogueChatCreationStarted",
                table: "task_supplements",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "DialogueModel",
                table: "task_supplements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DialogueStageExecutionId",
                table: "task_supplements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DialogueSubmitted",
                table: "task_supplements",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "DialogueVariant",
                table: "task_supplements",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ControlAction",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ControlRequestId",
                table: "development_assignments",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DialogueChatCreationStarted",
                table: "task_supplements");

            migrationBuilder.DropColumn(
                name: "DialogueModel",
                table: "task_supplements");

            migrationBuilder.DropColumn(
                name: "DialogueStageExecutionId",
                table: "task_supplements");

            migrationBuilder.DropColumn(
                name: "DialogueSubmitted",
                table: "task_supplements");

            migrationBuilder.DropColumn(
                name: "DialogueVariant",
                table: "task_supplements");

            migrationBuilder.DropColumn(
                name: "ControlAction",
                table: "development_assignments");

            migrationBuilder.DropColumn(
                name: "ControlRequestId",
                table: "development_assignments");

            migrationBuilder.AlterColumn<Guid>(
                name: "RunId",
                table: "task_supplements",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
