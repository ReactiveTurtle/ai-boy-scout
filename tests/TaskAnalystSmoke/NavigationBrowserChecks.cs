using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class NavigationBrowserChecks
{
    public static void MapEndpoints(WebApplication app)
    {
        app.MapPost("/fixture/navigation/{id:long}/step", async (long id, IServiceProvider services, CancellationToken ct) =>
        { await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(id, ct); return Results.Ok(); });
    }
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Wire wire, Guid project, Guid task, Guid run, long completed, long active, string output, CancellationToken ct)
    {
        long archive, secondaryArchive;
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(), Status = "Paused", Cumulative = true,
                CreatedAt = DateTimeOffset.UtcNow.AddDays(-1), Report = "# Архивный отчёт\nИсторические результаты сохранены, но не управляют новым сценарием." };
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(ct); archive = row.Id;
            for (var i = 0; i < 780; i++) db.TaskAnalysisPasses.Add(new() { AnalysisId = archive, Kind = "Historical", Status = "Completed", CreatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow, Conclusion = "Архивный вывод №" + i + ": не требуется обобщать перед новым исследованием.", SourcesJson = "{}" });
            await db.SaveChangesAsync(ct);
            var secondary = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(), Status = "Paused", Cumulative = true, CreatedAt = DateTimeOffset.UtcNow.AddDays(-2) };
            db.TaskAnalyses.Add(secondary); await db.SaveChangesAsync(ct); secondaryArchive = secondary.Id;
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.NavigationHandler = async (_, _, token) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); return "never"; };
        var running = ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(active, ct); await entered.Task.WaitAsync(ct);
        var fixture = Path.Combine(output, "navigation-browser-fixture.json");
        await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { url = http.BaseAddress + $"projects/{project}/tasks/{task}?panel=analysis", completedId = completed,
            activeId = active, archiveId = archive, secondaryArchiveId = secondaryArchive, output }), ct);
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        start.ArgumentList.Add("tests/TaskAnalystSmoke/navigation-browser.cjs"); start.ArgumentList.Add(fixture);
        using var process = Process.Start(start)!;
        try { await process.WaitForExitAsync(ct); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        if (process.ExitCode != 0) throw new Exception("Visible Chrome navigation scenario failed.");
        await running;
        using var s = services.CreateScope(); var saved = await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.AsNoTracking().SingleAsync(a => a.Id == active, ct);
        if (saved.Status != "Paused") throw new Exception("Browser pause did not drain runtime.");
    }
}
