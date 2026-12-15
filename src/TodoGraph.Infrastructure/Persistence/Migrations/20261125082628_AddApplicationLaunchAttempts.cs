using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationLaunchAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "application_launch_attempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RuntimeId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PluginId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    BindingRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    ProfileVersion = table.Column<string>(type: "TEXT", nullable: false),
                    WorktreePath = table.Column<string>(type: "TEXT", nullable: false),
                    IntentJson = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ReceivedHandles = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_application_launch_attempts", x => x.Id);
                    table.CheckConstraint("CK_application_launch_attempts_Revisions", "Revision > 0 AND BindingRevision > 0 AND ReceivedHandles >= 0");
                    table.CheckConstraint("CK_application_launch_attempts_State", "State IN ('Reserved', 'Dispatching', 'Starting', 'Managed', 'Closing', 'Completed', 'Cancelled', 'Unknown')");
                    table.ForeignKey(
                        name: "FK_application_launch_attempts_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_application_launch_attempts_ActiveOwner",
                table: "application_launch_attempts",
                columns: new[] { "ProjectId", "TaskId" },
                unique: true,
                filter: "State NOT IN ('Completed', 'Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "application_launch_attempts");
        }
    }
}
