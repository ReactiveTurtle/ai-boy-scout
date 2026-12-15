using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationPanelPreparation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "application_panel_preparations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DecisionId = table.Column<string>(type: "TEXT", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    ProcessRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    PanelRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    ProfileVersion = table.Column<string>(type: "TEXT", nullable: false),
                    FeedbackThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    Assignment = table.Column<string>(type: "TEXT", nullable: false),
                    BaseSource = table.Column<string>(type: "TEXT", nullable: false),
                    DraftSource = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    CreationAttempted = table.Column<bool>(type: "INTEGER", nullable: false),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    Report = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    PublishedRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    PublishedDecisionId = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_application_panel_preparations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_application_panel_preparations_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_application_panel_preparations_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_application_panel_preparations_ProcessId",
                table: "application_panel_preparations",
                column: "ProcessId",
                unique: true,
                filter: "Status IN ('DraftQueued', 'Editing', 'Reporting', 'Ready')");

            migrationBuilder.CreateIndex(
                name: "IX_application_panel_preparations_ProcessId_DecisionId",
                table: "application_panel_preparations",
                columns: new[] { "ProcessId", "DecisionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_application_panel_preparations_ProjectId",
                table: "application_panel_preparations",
                column: "ProjectId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "application_panel_preparations");
        }
    }
}
