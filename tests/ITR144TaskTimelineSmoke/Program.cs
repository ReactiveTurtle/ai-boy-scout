using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine(args[0], $"task-timeline-{Guid.NewGuid():N}")).FullName;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "timeline.db"));
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new TimelineTransport(root);
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.MapProcessRunEndpoints();
    var originalDefinition = Definition.Create("Первоначальный процесс", "Исходные инструкции");
    originalDefinition.SetOpenCodeProfile("fixture/model", "Base instructions", null);
    for (var i = 2; i <= 52; i++) originalDefinition.Blocks[0].AddStage($"Этап {i}", $"Старые инструкции {i}");
    var targetDefinition = Definition.Create("Новый процесс", "Подготовка");
    targetDefinition.SetOpenCodeProfile("fixture/model", "New base instructions", null);
    targetDefinition.Blocks[0].AddStage("Самоулучшение", "Используй всю историю задачи и затраченное время");
    var project = Project.Create("Timeline smoke", root);
    var task = project.CreateTask("Единая история", []);
    var emptyTask = project.CreateTask("Без запусков", []);
    task.StartProcess(originalDefinition);
    var original = task.CurrentProcessRun!;
    Guid refreshedId, targetId;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync();
        Check(!db.Database.HasPendingModelChanges(), "Migration snapshot differs from runtime model.");
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(originalDefinition, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(targetDefinition, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, original, default);
        // Keep the first user's question/answer and every old document edition as historical facts.
        task.CompleteCurrentProcessStage(new(null, null, "Выберите подход", "Нужно уточнение", null)
            { Artifacts = [new("draft.md", "Исходная редакция документа")] });
        var draftId = original.Artifacts.Single().Id;
        task.SubmitProcessUserResponse("Выбран подход А");
        original.EnsurePendingUserCommentLogged();
        for (var i = 1; i <= 52; i++)
        {
            task.CompleteCurrentProcessStage(new(null, null, null, $"Старое решение {i}", null)
                { Artifacts = [new($"old-{i}.md", $"Старый документ {i}", i == 1 ? draftId : null)] });
            await runs.SaveAsync(task.Id, original, default);
        }
        await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().AddAsync(original.Id,
            original.Artifacts.First().Id, "Старое замечание пользователя", null, default);
        // An immutable measured historical execution plus genuinely unknown older measurements.
        var oldExecutionId = original.StageExecutions.First().Id;
        await db.ProcessRunStageExecutions.Where(item => item.Id == oldExecutionId).ExecuteUpdateAsync(update => update
            .SetProperty(item => item.StartedAt, DateTimeOffset.UtcNow.AddMinutes(-3))
            .SetProperty(item => item.TimingUpdatedAt, DateTimeOffset.UtcNow)
            .SetProperty(item => item.ProcessingMilliseconds, 123400L)
            .SetProperty(item => item.WaitingMilliseconds, 56700L)
            .SetProperty(item => item.TimingState, ProcessStageTimingState.Finished));
        db.ChangeTracker.Clear();
        // Roll back only the new migration and reapply it to populated pre-journal storage.
        var migrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var journalMigration = Array.FindIndex(migrations, item => item.EndsWith("AddProcessRunHistory"));
        await db.GetService<IMigrator>().MigrateAsync(migrations[journalMigration - 1]);
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync();
        Check((await db.ProcessRunHistory.SingleAsync()).Historical, "Legacy boundary was not marked historical.");
        var restoredProject = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, default))!;
        task = restoredProject.Tasks.Single(item => item.Id == task.Id);
        task.RestoreProcessRun((await runs.GetForProjectTaskAsync(task.Id, default))!);
        originalDefinition.Blocks[0].UpdateStageInstructions(originalDefinition.Blocks[0].Stages[0].Id, "Обновлённые инструкции");
        task.RestartProcess(originalDefinition.CaptureSnapshot(), originalDefinition.Blocks[0].Stages[0].Id, "Fixture-selected continuation Stage");
        var refreshed = task.CurrentProcessRun!;
        refreshedId = refreshed.Id;
        await runs.ReplaceAsync(task.Id, original.Id, refreshed, default);
        task.CompleteCurrentProcessStage(new(null, null, null, "Решение после обновления", null));
        refreshed.RequestStop();
        refreshed.RecordStopResult(null);
        await runs.SaveAsync(task.Id, refreshed, default);
        task.ChangeProcess(targetDefinition.CaptureSnapshot());
        targetId = task.CurrentProcessRun!.Id;
        await runs.ReplaceAsync(task.Id, refreshed.Id, task.CurrentProcessRun, default);
        await runs.SaveAsync(task.Id, task.CurrentProcessRun, default);
        Check(await db.ProcessRunHistory.CountAsync() == 3, "Save duplicated a process boundary.");
        db.ProcessArtifacts.Add(new()
        {
            Id = Guid.NewGuid(), ProcessRunId = original.Id, Kind = ProcessArtifactKind.GitLabReviewComment,
            Name = "Legacy unassigned comment", ContentType = "text/plain", Content = "Комментарий без выполнения этапа",
            CreatedAt = DateTimeOffset.UtcNow, Status = ProcessArtifactStatus.Pending,
        });
        await db.SaveChangesAsync();
        var boundary = await db.ProcessRunHistory.AsNoTracking().SingleAsync(item => item.ProcessRunId == targetId);
        Check(boundary.Kind == "ProcessSwitched" && boundary.PreviousRunId == refreshed.Id && boundary.OccurredAt != null, "Switch lost its predecessor/time.");
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var timelineUrl = $"/api/projects/{project.Id}/tasks/{task.Id}/timeline";
    var first = await Read(null, 5);
    Check(first.Items.Count == 5 && first.NextCursor != null && first.Items[0].RunId == targetId, "First page is not bounded/newest first.");
    Check(first.Items.Any(item => item.Kind == "ProcessSwitched") && first.Items.Any(item => item.Kind == "ProcessUpdated"), "Lifecycle events are absent from the shared line.");
    Check(first.Timing.ProcessingMilliseconds == 123400 && first.Timing.WaitingMilliseconds == 56700 && first.Timing.UnmeasuredExecutions > 0,
        "Historical work/wait totals or unknown measurement count are wrong.");
    var beforeNewStage = new List<TaskTimelineEntryDto>(first.Items);
    // Add a new execution between page requests. Cursor must not shift older pages.
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var restoredProject = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, default))!;
        var currentTask = restoredProject.Tasks.Single(item => item.Id == task.Id);
        currentTask.RestoreProcessRun((await runs.GetForProjectTaskAsync(task.Id, default))!);
        currentTask.CompleteCurrentProcessStage(new(null, null, null, "Новое решение перед самоулучшением", null));
        await runs.SaveAsync(task.Id, currentTask.CurrentProcessRun!, default);
    }
    var cursor = first.NextCursor;
    while (cursor != null)
    {
        var page = await Read(cursor, 5);
        Check(page.Items.Count <= 5, "Page limit exceeded.");
        beforeNewStage.AddRange(page.Items);
        cursor = page.NextCursor;
    }
    Check(beforeNewStage.Select(item => item.Id).Distinct().Count() == beforeNewStage.Count, "New stage caused duplicate page entries.");
    Check(beforeNewStage.Count(item => item.Kind == "StageExecution" && item.RunId == original.Id) == 52, "Older pages lost prior-run stages.");
    var earliest = beforeNewStage.Last();
    Check(earliest.Kind == "HistoricalRun" && earliest.OccurredAt == null && earliest.Historical, "Historical data fabricated exact start metadata.");
    var oldFirst = beforeNewStage.Single(item => item.RunId == original.Id && item.Execution?.Sequence == 1);
    Check(oldFirst.Decisions.Any(item => item.Text == "Выбран подход А") && oldFirst.Artifacts.Any(item => item.Artifact.Content == "Старый документ 1"), "Old answer/document lost attribution.");
    Check(oldFirst.Artifacts.Single(item => item.Artifact.Name == "draft.md").IsReplaced &&
          oldFirst.Artifacts.Single(item => item.Artifact.Name == "old-1.md").SourceName == "draft.md", "Edition/source metadata did not survive pagination.");
    Check(beforeNewStage.Single(item => item.Kind == "Unassigned").Artifacts.Single().Artifact.Content == "Комментарий без выполнения этапа", "Unassigned historical artifact was dropped or attributed to a guessed stage.");
    Check((await caller.GetAsync(timelineUrl + "?cursor=invalid")).StatusCode == HttpStatusCode.BadRequest, "Invalid cursor accepted.");
    Check((await caller.GetAsync(timelineUrl + "?pageSize=0")).StatusCode == HttpStatusCode.BadRequest, "Invalid size accepted.");
    Check((await caller.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{task.Id}/timeline")).StatusCode == HttpStatusCode.NotFound, "Cross-project read accepted.");
    Check((await caller.GetFromJsonAsync<TaskTimelinePageDto>($"/api/projects/{project.Id}/tasks/{emptyTask.Id}/timeline", json))!.Items.Count == 0, "Unstarted task has invented events.");
    Console.WriteLine("PASS: populated migration, persisted refresh/switch boundaries, bounded HTTP pages, stable cursor under new writes, old answers/documents, unknown timing and separate cross-run work/wait totals.");

    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(default);
    try
    {
        await Until(() => transport.Contexts.Any(text => text.Contains("Complete task chronology")));
        var contextMessage = transport.Contexts.Single(text => text.Contains("Complete task chronology"));
        var serialized = contextMessage.Split('\n').Single(line => line.StartsWith("{\"Events\""));
        var context = JsonSerializer.Deserialize<TaskTimelineContextDto>(serialized, json)!;
        Check(context.Events.Count > 50 && context.Events.Any(item => item.Kind == "ProcessUpdated") && context.Events.Any(item => item.Kind == "ProcessSwitched"), "Final Stage received only a page/current run.");
        Check(context.Events.Select(item => item.RunId).Distinct().Count() == 3, "Final Stage lost prior runs.");
        Check(context.Events.First().Kind == "HistoricalRun" && context.Events.Last().Execution?.StageTitle == "Самоулучшение", "Agent context is not oldest first.");
        Check(context.Events.SelectMany(item => item.Decisions).Any(item => item.Text == "Выбран подход А") &&
              context.Events.SelectMany(item => item.Artifacts).Any(item => item.Artifact.Content == "Старый документ 52"), "Agent did not receive old task facts.");
        Check(context.Definitions.Any(item => item.RunId == original.Id && item.Instructions == "Исходные инструкции") &&
              context.Definitions.Any(item => item.RunId == refreshedId && item.Instructions == "Обновлённые инструкции"), "Process snapshot changes were lost.");
        Check(context.Comments.Any(item => item.Comment.Text == "Старое замечание пользователя"), "Historical review comments missing.");
        Check(context.Timing.ProcessingMilliseconds >= 123400 && context.Timing.WaitingMilliseconds == 56700 && context.Timing.UnmeasuredExecutions > 0 &&
              contextMessage.Contains("partial snapshot"), "Final Stage did not receive honest separate timing measurements.");
        Console.WriteLine("PASS: actual worker sent complete cross-run chronology, saved definitions, comments, old artifacts/answers and measured time to the final Stage via OpenCode HTTP context message.");
    }
    finally { await worker.StopAsync(default); }
    await app.StopAsync();

    async Task<TaskTimelinePageDto> Read(string? cursor, int size) => (await caller.GetFromJsonAsync<TaskTimelinePageDto>(
        timelineUrl + $"?pageSize={size}" + (cursor == null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), json))!;
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<bool> predicate)
{
    var timeout = Stopwatch.StartNew();
    while (!predicate())
    {
        if (timeout.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Worker fixture timed out.");
        await Task.Delay(50);
    }
}

sealed class TimelineTransport(string directory) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    public readonly ConcurrentBag<string> Contexts = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post) return Json(new { id = "ses_" + Guid.NewGuid().ToString("N"), directory });
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status") return Json(new { });
        var sessionId = path.Split('/')[2];
        var sessionMessages = messages.GetOrAdd(sessionId, _ => []);
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) return Json(sessionMessages.ToArray());
        if (request.Method == HttpMethod.Get) return Json(new { id = sessionId, directory, title = "Timeline fixture" });
        using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var payload = document.RootElement;
        var id = payload.GetProperty("messageID").GetString()!;
        var parts = payload.GetProperty("parts").Clone();
        sessionMessages.Add(new { info = new { id, role = "user" }, parts });
        if (path.EndsWith("/message")) Contexts.Add(parts[0].GetProperty("text").GetString()!);
        if (path.EndsWith("/prompt_async"))
            sessionMessages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                parts = new[] { new { type = "text", text = JsonSerializer.Serialize(new { title = (string?)null, description = (string?)null,
                    userPrompt = "Подтвердите самоулучшение", conclusion = "Разобрана вся история", repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null }) } } });
        return Json(new { });
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
