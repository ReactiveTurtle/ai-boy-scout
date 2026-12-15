using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectStageRuleBindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_stage_rule_versions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Number = table.Column<int>(type: "INTEGER", nullable: false),
                    CollectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CollectionRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    InputFingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ApprovalJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_stage_rule_versions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_project_stage_rule_versions_project_rule_collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "project_rule_collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_project_stage_rule_versions_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_stage_rule_bindings",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    VersionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_stage_rule_bindings", x => new { x.ProjectId, x.ProcessId });
                    table.ForeignKey(
                        name: "FK_project_stage_rule_bindings_project_stage_rule_versions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "project_stage_rule_versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_project_stage_rule_bindings_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_stage_rule_bindings_VersionId",
                table: "project_stage_rule_bindings",
                column: "VersionId");

            migrationBuilder.CreateIndex(
                name: "IX_project_stage_rule_versions_CollectionId",
                table: "project_stage_rule_versions",
                column: "CollectionId");

            migrationBuilder.CreateIndex(
                name: "IX_project_stage_rule_versions_ProjectId_ProcessId_Number",
                table: "project_stage_rule_versions",
                columns: new[] { "ProjectId", "ProcessId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_stage_rule_versions_ProjectId_RequestId",
                table: "project_stage_rule_versions",
                columns: new[] { "ProjectId", "RequestId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_stage_rule_bindings");

            migrationBuilder.DropTable(
                name: "project_stage_rule_versions");
        }
    }
}
