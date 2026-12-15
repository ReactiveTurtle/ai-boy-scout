using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskContextAndStageTitles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InitialDescription",
                table: "project_tasks",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ParentBranch",
                table: "project_tasks",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TaskNumber",
                table: "project_tasks",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorktreeBranch",
                table: "project_tasks",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorktreePath",
                table: "project_tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "process_stages",
                type: "TEXT",
                maxLength: 256,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "process_stage_snapshots",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.Sql("UPDATE project_tasks SET InitialDescription = Description WHERE InitialDescription = '';");
            migrationBuilder.Sql("UPDATE process_stages SET Title = 'Этап ' || (Position + 1) WHERE Title = '';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InitialDescription",
                table: "project_tasks");

            migrationBuilder.DropColumn(
                name: "ParentBranch",
                table: "project_tasks");

            migrationBuilder.DropColumn(
                name: "TaskNumber",
                table: "project_tasks");

            migrationBuilder.DropColumn(
                name: "WorktreeBranch",
                table: "project_tasks");

            migrationBuilder.DropColumn(
                name: "WorktreePath",
                table: "project_tasks");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "process_stages");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "process_stage_snapshots");
        }
    }
}
