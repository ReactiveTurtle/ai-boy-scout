using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

internal static class MigrationChecks
{
    public static async Task RunAsync(string output, CancellationToken token)
    {
        await using var services = new ServiceCollection().AddLogging().AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "upgrade.db")).BuildServiceProvider();
        Guid taskId, runId, interactionId, artifactId;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            var project = Project.Create("Legacy migration fixture", Path.Combine(output, "legacy-address")); var task = project.CreateTask("Исходный текст прежней задачи", []); taskId = task.Id;
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
            var definition = TodoGraph.Domain.Processes.Process.Create("Legacy helper", "Ask before continuing"); definition.SetOpenCodeProfile("fixture/legacy", "Keep history", null);
            task.StartProcess(definition); var run = task.CurrentProcessRun!; runId = run.Id;
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_preserved_legacy", "http://127.0.0.1/legacy-chat");
            task.CompleteCurrentProcessStage(new(null, null, "Настоящий старый вопрос", "Требуется ответ человека", null) { Artifacts = [new("Старый документ", "# Не потерять\n\nИсходная версия") { DocumentType = ArtifactDocumentType.Requirements }] });
            interactionId = run.PendingInteractionId!.Value; artifactId = run.Artifacts.Single().Id;
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, run, token);
        }
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.GetService<IMigrator>().MigrateAsync("20261123115709_AddRepositoryReviews", token);
            await db.Database.MigrateAsync(token);
            var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token);
            if (run?.Id != runId || run.Status != ProcessRunStatus.WaitingForUser || run.PendingInteractionId != interactionId || run.CurrentUserPrompt != "Настоящий старый вопрос" ||
                run.CurrentStageExecution?.OpenCodeChat?.SessionId != "ses_preserved_legacy" || run.Artifacts.Single().Id != artifactId || !run.Artifacts.Single().Content.Contains("Исходная версия"))
                throw new Exception("Workspace migration changed an active legacy wait, native chat or document");
            var row = await db.ProcessRuns.AsNoTracking().SingleAsync(token);
            if (row.ProjectTaskId != taskId || row.WorkspaceId is not null || await db.RepositoryWorkspaces.AnyAsync(token)) throw new Exception("Legacy ownership was silently migrated");
            if (db.Database.HasPendingModelChanges()) throw new Exception("Migration snapshot drift");
        }
        // An intermediate-schema fixture verifies that data SQL runs AFTER SQLite's nullable-column table rebuild.
        Guid workspaceId;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.GetService<IMigrator>().MigrateAsync("20261123125139_AddRepositoryWorkspaces", token);
            var project = await db.Projects.SingleAsync(token);
            var workspace = RepositoryWorkspace.Create(project.Id, project.FullPath, project.FullPath, "intermediate-fixture", null); workspaceId = workspace.Id;
            db.RepositoryWorkspaces.Add(workspace); await db.SaveChangesAsync(token);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE process_runs SET ProjectTaskId = NULL, WorkspaceId = {workspaceId} WHERE Id = {runId}", token);
            await db.Database.MigrateAsync(token);
            var history = await db.ProcessRunHistory.AsNoTracking().SingleAsync(token);
            if (history.ProjectTaskId is not null || history.WorkspaceId != workspaceId || history.ProcessRunId != runId) throw new Exception("Exact-parent workspace history backfill failed");
            try
            {
                await db.GetService<IMigrator>().MigrateAsync("20261123125139_AddRepositoryWorkspaces", token);
                throw new Exception("Destructive workspace history rollback was accepted");
            }
            catch (Microsoft.Data.Sqlite.SqliteException error) when (error.Message.Contains("rollback_would_lose_workspace_history", StringComparison.Ordinal)) { }
        }
        Console.WriteLine("PASS workspace migration: active legacy wait/run/chat/interaction/document IDs and content preserved; no path-based conversion or fabricated workspace; model matches snapshot.");
    }
}
