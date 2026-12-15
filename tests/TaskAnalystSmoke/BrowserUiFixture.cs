using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

sealed class BrowserUiFixture(string root, Wire wire)
{
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void MapEndpoints(WebApplication app)
    {
        app.MapGet("/api/health", () => new { status = "ok" });
        app.MapGet("/api/projects", async (IProjectRepository projects) => await projects.ListAsync(default));
        app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}", async (Guid project, Guid task, IProjectRepository projects) =>
            ProjectTaskDto.From(project, (await projects.GetByIdAsync(project, default))!.Tasks.Single(item => item.Id == task)));
        app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/process-run", async (Guid project, Guid task, ProcessRunHandler handler) => await handler.GetAsync(project, task, default));
        app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/process-run/history", async (Guid project, Guid task, ProcessRunHandler handler) => await handler.ListHistoryAsync(project, task, default));
        app.MapGet("/api/processes", async (ProcessCatalogHandler catalog) => await catalog.ListAsync(default));
        app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/timeline", async (Guid project, Guid task, string? cursor, ITaskTimelineReader reader) => await reader.ReadPageAsync(project, task, cursor, 10, default));
        app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/supplements", () => new { items = Array.Empty<object>(), nextCursor = (long?)null });
        app.MapGet("/api/inbox/entries", () => new { available = true, items = Array.Empty<object>(), error = (string?)null, nextNotificationsBefore = (long?)null });
        app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/application", () => Results.Problem("Application runtime is outside this isolated analysis fixture.", statusCode: 503));
        app.MapPost("/fixture/analysis-release", () => { release.TrySetResult(); return Results.Ok(); });
        app.MapGet("/api/{**rest}", () => Results.Json(Array.Empty<object>()));
        var uiRoot = Path.GetFullPath(Environment.GetEnvironmentVariable("TODOGRAPH_SMOKE_UI") ?? "src/TodoGraph.Api/wwwroot");
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(uiRoot) });
        app.MapFallback(() => Results.File(Path.Combine(uiRoot, "index.html"), "text/html"));
    }

    public async Task RunAsync(IServiceProvider services, string origin, Guid projectId, Guid processId, CancellationToken token)
    {
        Guid taskId, noRunId, runId; long partialId, failedId, oldestId; const int historyCount = 25;
        string originalRun;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!;
            var process = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processId, token))!;
            var task = project.CreateTask("UI fixture: независимый разбор задержек не изменяет настоящий ожидающий вопрос пользователя", []); taskId = task.Id;
            noRunId = project.CreateTask("UI fixture: процесс ещё не запускался", []).Id;
            task.StartProcess(process); var run = task.CurrentProcessRun!; runId = run.Id;
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_stage", "http://fixture/chat");
            task.CompleteCurrentProcessStage(new(null, null, "Выберите бизнес-правило: этот вопрос анализатор не должен закрывать", "Подготовленная работа сохранена", null));
            await projects.SaveChangesAsync(token);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, run, token);
            originalRun = JsonSerializer.Serialize(await db.ProcessRuns.AsNoTracking().SingleAsync(row => row.Id == runId, token));
            var profile = new ProcessDto(processId, process.Name, false, "fixture/analyst-model", null, null, []);
            var input = new TaskAnalysisInput(profile, root, DateTimeOffset.UtcNow.AddDays(-1).AddHours(-2), true,
                [new("task-supplements", "missing", "Длинная русская подпись: дополнения и чаты координатора не включены в этот исторический набор. Поэтому полнота исследования не подтверждена.")]);
            var history = new List<TaskAnalysisRecord>();
            for (var index = 0; index < historyCount; index++)
                history.Add(new() { ProjectId = projectId, TaskId = taskId, RunId = runId, RequestId = Guid.NewGuid(),
                     Source = index == 0 ? "Automatic" : "Manual", Status = index == 1 ? "Failed" : "Partial",
                     Comment = index == 0 ? null : "Укажите конкретную неполадку: после обновления этап повторно просит пользователя назвать внутренний API передачи привязки.\nНужно проверить доставку актуального документа и не подменять эту проверку новым согласованием.",
                    CreatedAt = DateTimeOffset.UtcNow.AddDays(-2).AddMinutes(index), CompletedAt = DateTimeOffset.UtcNow.AddDays(-1),
                    InputJson = JsonSerializer.Serialize(input with { IsInterim = index != 0 }, TaskAnalysisEvidence.Json),
                    Error = index == 1 ? "Fixture: ошибка прежнего анализа сохранена, исходная задача не изменялась." : null,
                    Report = index == 1 ? null : "# Сохранённый отчёт\n\nЧастичный разбор: чтение не доказывает понимание, а ожидание решения человека не считается автоматически потерей времени.\n\n## Доказательство\nИсточник недоступен; нужен отдельный эксперимент без изменения исходной задачи.\n\n<script>window.__analysisInjected=true</script>\n\n[Опасная ссылка](javascript:window.__analysisInjected=true)" });
            db.TaskAnalyses.AddRange(history); await db.SaveChangesAsync(token);
            oldestId = history[0].Id; failedId = history[1].Id; partialId = history[^1].Id;
            db.TaskAnalysisFiles.Add(new() { AnalysisId = partialId, FileId = 1, SnapshotId = Guid.NewGuid(),
                Path = "sessions/ses_историческая_длинная_подпись_для_проверки_переноса_без_обрезания_русского_текста/transcript.json",
                Sha256 = new string('A', 64), Characters = 1234, ReadThrough = 200, ReviewStatus = "Blocked",
                ReviewNote = "Разбор заблокирован: исходный журнал отсутствует. Частично прочитанный материал не выдаётся за содержательно изученный." });
            await db.SaveChangesAsync(token);
        }
        long continuableId;
        await using (var scope = services.CreateAsyncScope())
            continuableId = (await scope.ServiceProvider.GetRequiredService<TaskAnalysisQueue>().RequestAsync(projectId, taskId, Guid.NewGuid(),
                "Сохранённый фокус анализа: повторная передача документа не должна подменять проверку результата новым согласованием пользователя.", token))!.Id;
        var runner = ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services);
        await runner.ProcessAsync(continuableId, token);
        await using (var scope = services.CreateAsyncScope())
        {
            var queued = (await scope.ServiceProvider.GetRequiredService<TaskAnalysisQueue>().GetAsync(projectId, taskId, continuableId, token))!;
            var store = services.GetRequiredService<MaterialSnapshotStore>();
            await scope.ServiceProvider.GetRequiredService<MaterialSnapshotCollector>().CollectAsync((await store.GetAsync(projectId, taskId, queued.Analysis.SnapshotId!.Value, token))!, token);
        }
        const string progressNote = "Fixture: сохранённый вывод об исходном исполнении. Ожидание человека само по себе не доказывает потерю времени.";
        wire.Handler = async (peer, session, ct) =>
        {
            var file = Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, ct))["files"]![0]!;
            var id = file["fileId"]!.GetValue<int>();
            var entry = Wire.Payload(await peer.Tool("analysis_entries", new() { ["fileId"] = id, ["section"] = "executions", ["executionId"] = "",
                ["index"] = 0, ["offset"] = 0, ["length"] = 16384 }, session, ct))["page"]!["entry"]!;
            Wire.Payload(await peer.Tool("analysis_entry_review", new() { ["fileId"] = id, ["section"] = "executions", ["index"] = entry["index"]!.GetValue<int>(),
                ["status"] = "Reviewed", ["note"] = progressNote }, session, ct));
            return "# Исходный частичный отчёт\nПроверен один источник. Остальная история не разобрана; старые выводы и точный срез должны сохраниться.";
        };
        await runner.ProcessAsync(continuableId, token);
        wire.Handler = async (peer, session, ct) =>
        {
            using var data = JsonDocument.Parse(wire.AnalystContexts.Last());
            if (data.RootElement.GetProperty("previousPass").ValueKind != JsonValueKind.Null)
            {
                if (data.RootElement.GetProperty("previousPass").GetProperty("analysisId").GetInt64() != continuableId) throw new Exception("Wrong UI continuation parent.");
                var progress = Wire.Payload(await peer.Tool("analysis_progress", new() { ["fileId"] = 1, ["section"] = "executions", ["after"] = -1 }, session, ct));
                if (!progress["entries"]!.AsArray().Any(row => row?["reviewNote"]?.GetValue<string>() == progressNote)) throw new Exception("UI continuation lost analytical note.");
                return "# Продолжение частичного отчёта\nСохранённый вывод переиспользован без повторного чтения. Остальная история и новые события после снимка не проверены.";
            }
            await release.Task.WaitAsync(ct); return await wire.ReviewAll(peer, session, ct);
        };
        var fixture = Path.Combine(root, "browser-fixture.json");
        await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { url = origin + $"/projects/{projectId}/tasks/{taskId}",
            noRunUrl = origin + $"/projects/{projectId}/tasks/{noRunId}", output = root, partialId, failedId, oldestId, continuableId, historyCount = historyCount + 1 }), token);
        using var analystWorker = ActivatorUtilities.CreateInstance<TaskAnalysisWorker>(services);
        using var materialWorker = ActivatorUtilities.CreateInstance<MaterialSnapshotWorker>(services);
        await analystWorker.StartAsync(token); await materialWorker.StartAsync(token);
        try
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            start.ArgumentList.Add("tests/TaskAnalystSmoke/browser.cjs"); start.ArgumentList.Add(fixture);
            using var browser = Process.Start(start)!;
            try { await browser.WaitForExitAsync(token); }
            finally { if (!browser.HasExited) browser.Kill(entireProcessTree: true); }
            if (browser.ExitCode != 0) throw new Exception("Visible Chrome analysis scenario failed.");
        }
        finally
        {
            release.TrySetResult(); await analystWorker.StopAsync(token); await materialWorker.StopAsync(token); wire.Handler = null;
        }
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var actualRun = JsonSerializer.Serialize(await db.ProcessRuns.AsNoTracking().SingleAsync(row => row.Id == runId, token));
            if (originalRun != actualRun) throw new Exception("Browser analysis changed task question/interaction/state.");
            if (await db.TaskAnalyses.CountAsync(row => row.TaskId == taskId, token) != historyCount + 4)
                throw new Exception("Browser lost-response retry created an extra analysis.");
            if (await db.TaskAnalyses.CountAsync(row => row.ContinuationOfId == continuableId, token) != 1)
                throw new Exception("UI continuation retry branched the source report.");
        }
    }
}
