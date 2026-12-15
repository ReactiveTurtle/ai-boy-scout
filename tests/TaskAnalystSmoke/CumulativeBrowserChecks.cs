using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;

static class CumulativeBrowserChecks
{
    private static readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static void MapEndpoints(WebApplication app)
    {
        app.MapPost("/fixture/cumulative-release", () => { release.TrySetResult(); return Results.Ok(); });
        app.MapGet("/fixture/cumulative-entered", async (CancellationToken ct) => { await entered.Task.WaitAsync(ct); return Results.Ok(); });
    }

    public static async Task RunAsync(IServiceProvider services, HttpClient http, Wire wire, Guid project, Guid task, string path, string root, CancellationToken token)
    {
        var policy = services.GetRequiredService<TaskAnalysisPolicy>(); policy.PassLimit = 1; policy.ProjectionVersion = 3;
        await using (var fixtureScope = services.CreateAsyncScope())
        {
            var db = fixtureScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var process = await db.Processes.SingleAsync(token);
            process.SetOpenCodeProfile("openai/gpt-6.1-sol", process.OpenCodePrompt!, process.OpenCodeVariant);
            var artifact = await db.ProcessArtifacts.SingleAsync(item => item.Name == "Large unique evidence fixture", token);
            artifact.Content += string.Concat(Enumerable.Range(0, 3000).Select(index => Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("browser-v3-" + index)))));
            await db.SaveChangesAsync(token);
        }
        using var response = await http.PostAsJsonAsync(path, new RequestTaskAnalysis(Guid.NewGuid(), "Проверить повторное согласование удаления кнопки по точным решениям пользователя, а не по старой сводке."), token);
        response.EnsureSuccessStatusCode(); var analysis = (await response.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
        var runner = ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services);
        await runner.ProcessAsync(analysis.Id, token);
        await using (var scope = services.CreateAsyncScope())
        {
            var queued = (await scope.ServiceProvider.GetRequiredService<TaskAnalysisQueue>().GetAsync(project, task, analysis.Id, token))!;
            var store = services.GetRequiredService<MaterialSnapshotStore>();
            await scope.ServiceProvider.GetRequiredService<MaterialSnapshotCollector>().CollectAsync((await store.GetAsync(project, task, queued.Analysis.SnapshotId!.Value, token))!, token);
        }
        long completedId, legacyId; const int initialNotes = 29;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            // UI-only evidence: enough persisted notes for more than one real API page, with distinct kinds.
            for (var index = 0; index < 24; index++) db.TaskAnalysisPasses.Add(new() { AnalysisId = analysis.Id, Kind = "Historical", Status = "Completed",
                CreatedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow, SourcesJson = "{}",
                Conclusion = $"## Исторический вывод {index + 1}\n\nСохранённое наблюдение прежнего прохода: повторное согласование не является доказанным фактом. Полный текст и происхождение должны быть доступны без нового запуска." });
            db.TaskAnalysisPasses.Add(new() { AnalysisId = analysis.Id, Kind = "Synthesis", Status = "Completed",
                CreatedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow, SourcesJson = "[]",
                Conclusion = "## Обобщение предыдущих наблюдений\n\nЭто сохранённое обобщение, не итоговый отчёт незавершённого анализа. Длинная русская подпись проверяет переносы и доступность полного текста." });
            var snapshotId = await db.TaskAnalyses.Where(x => x.Id == analysis.Id).Select(x => x.SnapshotId!.Value).SingleAsync(token);
            var pinned = (await services.GetRequiredService<MaterialSnapshotStore>().GetAsync(project, task, snapshotId, token))!.Files.First(x => x.Path == "todograph.json");
            for (var index = 0; index < 3; index++) db.TaskAnalysisPasses.Add(new() { AnalysisId = analysis.Id, Kind = "Review", Status = "Completed",
                CreatedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow, ProcessingMilliseconds = 5000 + index * 1000,
                SourcesJson = JsonSerializer.Serialize(new[] { new TaskAnalysisSlice(1, snapshotId, pinned.Path, pinned.Sha256,
                    new string('A', 64), 0, 10000, 10000) }, TaskAnalysisEvidence.Json),
                Conclusion = "## Контрольная заметка скорости\n\nТолько fixture: заданная длительность пакета проверяет отображение динамической оценки, а не качество или скорость реальной модели." });
            await db.SaveChangesAsync(token);
            completedId = await db.TaskAnalyses.Where(x => x.TaskId == task && x.Cumulative && x.Status == "Completed").OrderBy(x => x.Id).Select(x => x.Id).FirstAsync(token);
            legacyId = await db.TaskAnalyses.Where(x => x.TaskId == task && !x.Cumulative && x.Status == "Partial").Select(x => x.Id).FirstAsync(token);
        }
        // Historical imports precede the queued live packets, as in production; do not insert them behind an already prepared packet cursor.
        await runner.ProcessAsync(analysis.Id, token); await runner.ProcessAsync(analysis.Id, token);
        wire.CumulativeHandler = async (context, session, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return JsonSerializer.Serialize(new { conclusion = "## Сохранённый вывод после возобновления\n\nДлинное русское описание: прочитанный пакет связан с неизменным снимком задачи. Остальные материалы продолжает проверять аналитик, а не пользователь.", blockedReason = (string?)null });
        };
        var fixture = Path.Combine(root, "cumulative-browser-fixture.json");
        await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { url = http.BaseAddress + $"projects/{project}/tasks/{task}", analysisId = analysis.Id,
            completedId, legacyId, initialNotes, output = root }), token);
        using var worker = ActivatorUtilities.CreateInstance<TaskAnalysisWorker>(services); await worker.StartAsync(token);
        try
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            start.ArgumentList.Add("tests/TaskAnalystSmoke/cumulative-browser.cjs"); start.ArgumentList.Add(fixture);
            using var browser = Process.Start(start)!;
            try { await browser.WaitForExitAsync(token); }
            finally { if (!browser.HasExited) browser.Kill(entireProcessTree: true); }
            if (browser.ExitCode != 0) throw new Exception("Visible Chrome cumulative analysis scenario failed.");
        }
        finally { release.TrySetResult(); await worker.StopAsync(token); }
    }
}
