using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TodoGraph.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TodoGraphDbContext))]
[Migration("20261123132000_BackfillWorkspaceHistoryOwnership")]
public sealed class BackfillWorkspaceHistoryOwnership : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE process_run_history
        SET WorkspaceId = (SELECT WorkspaceId FROM process_runs WHERE process_runs.Id = process_run_history.ProcessRunId), ProjectTaskId = NULL
        WHERE ProcessRunId IN (SELECT Id FROM process_runs WHERE WorkspaceId IS NOT NULL);
        """);

    // Never turn ownership into an invented ProjectTask. The preceding migration guards destructive rollback.
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
