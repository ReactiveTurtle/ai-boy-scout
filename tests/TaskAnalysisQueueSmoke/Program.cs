using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "task-analysis-queue", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
var dbPath = Path.Combine(root, "test.db");
var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
Register(builder.Services);
await using var app = builder.Build(); app.MapTaskAnalysisEndpoints();
Guid projectId, taskId, noRunId, oldTaskId, finalTaskId, stoppedTaskId, waitingTaskId;
DateTimeOffset enabledAt;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    // Upgrade an existing DB rather than relying on EnsureCreated.
    await db.GetService<IMigrator>().MigrateAsync("20261116120000_AddTaskSupplements", token);
    await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "Migration snapshot matches runtime model");
    var process = TodoGraph.Domain.Processes.Process.Create("Изолированный процесс", "Реальная задача, не анализатор");
    process.SetOpenCodeProfile("fixture/model", "Без вызова модели в queue smoke", null);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
    var project = Project.Create("Изолированный анализ", root); projectId = project.Id;
    taskId = project.CreateTask("Текущая задача", []).Id;
    noRunId = project.CreateTask("Задача до начала процесса", []).Id;
    oldTaskId = project.CreateTask("Старая завершённая задача", []).Id;
    finalTaskId = project.CreateTask("Новая завершённая задача", []).Id;
    stoppedTaskId = project.CreateTask("Остановленная задача", []).Id;
    waitingTaskId = project.CreateTask("Этап ответил, но задача ещё ждёт человека", []).Id;
    foreach (var task in project.Tasks.Where(item => item.Id != noRunId)) task.StartProcess(process);
    project.Tasks.Single(item => item.Id == waitingTaskId).CompleteCurrentProcessStage(
        new(null, null, "Нужно настоящее решение человека", "Этап подготовил результат", null));
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    foreach (var task in project.Tasks.Where(item => item.CurrentProcessRun is not null))
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
    var old = await db.ProcessRuns.SingleAsync(item => item.ProjectTaskId == oldTaskId, token);
    old.Status = ProcessRunStatus.Completed; old.CompletedAt = DateTimeOffset.UtcNow.AddDays(-10);
    var stopped = await db.ProcessRuns.SingleAsync(item => item.ProjectTaskId == stoppedTaskId, token);
    stopped.Status = ProcessRunStatus.Stopped;
    await db.SaveChangesAsync(token);
    enabledAt = (await db.TaskAnalysisSchedule.SingleAsync(token)).EnabledAt;
    await scope.ServiceProvider.GetRequiredService<TaskAnalysisScheduler>().ScheduleAsync(token);
    Check(!await db.TaskAnalyses.AnyAsync(token), "No backfill of old tasks, running stages or manual stops");
}
await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
string PathFor(Guid task, Guid? project = null) => $"/api/projects/{project ?? projectId}/tasks/{task}/analyses";
async Task<TaskAnalysisRecord> Submit(Guid task, Guid request, string? comment = null)
{
    using var response = await http.PostAsJsonAsync(PathFor(task), new RequestTaskAnalysis(request, comment), token);
    Check(response.StatusCode == HttpStatusCode.Accepted, "POST accepts request: " + await response.Content.ReadAsStringAsync(token));
    return (await response.Content.ReadFromJsonAsync<TaskAnalysisRecord>(cancellationToken: token))!;
}
async Task<TaskAnalysisPage> List(Guid task) => (await http.GetFromJsonAsync<TaskAnalysisPage>(PathFor(task), token))!;
async Task Tick()
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<TaskAnalysisScheduler>().ScheduleAsync(token);
}
async Task CompleteFixture(Guid task)
{
    await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var run = await db.ProcessRuns.SingleAsync(item => item.ProjectTaskId == task, token);
    run.Status = ProcessRunStatus.Completed; run.CompletedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(token);
}
async Task FinishAnalysisFixture(long id)
{
    // This queue-only smoke deliberately does not run the analyst. Simulate the consumer's terminal receipt.
    await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var row = await db.TaskAnalyses.SingleAsync(item => item.Id == id, token);
    row.Status = "Completed"; row.ActiveTaskId = null; await db.SaveChangesAsync(token);
}

// GET is side-effect-free, even on a task that has no process yet.
Check((await List(noRunId)).Items.Count == 0 && (await List(taskId)).Items.Count == 0, "GET never schedules analysis");
using (var wrong = await http.PostAsJsonAsync(PathFor(taskId, Guid.NewGuid()), new RequestTaskAnalysis(Guid.NewGuid(), null), token))
    Check(wrong.StatusCode == HttpStatusCode.NotFound, "Wrong project rejected");
using (var missing = await http.PostAsJsonAsync(PathFor(noRunId), new RequestTaskAnalysis(Guid.NewGuid(), null), token))
    Check(missing.StatusCode == HttpStatusCode.BadRequest, "No process history rejected");
using (var invalid = await http.PostAsJsonAsync(PathFor(taskId), new RequestTaskAnalysis(Guid.Empty, null), token))
    Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Empty request identity rejected");
using (var invalidCursor = await http.GetAsync(PathFor(taskId) + "?before=0", token))
    Check(invalidCursor.StatusCode == HttpStatusCode.BadRequest, "Invalid cursor rejected");

var request = Guid.NewGuid();
var simultaneous = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Submit(taskId, Guid.NewGuid())));
Check(simultaneous.Select(item => item.Id).Distinct().Count() == 1, "Independent HTTP scopes race into one active request");
var first = simultaneous[0];
Check(first.Status == "Queued" && first.Source == "Manual" && first.ActiveTaskId == taskId, "Durable manual request, no fake model activity");
Check((await Submit(taskId, request)).Id == first.Id, "Repeated click opens active analysis");
using (var conflict = await http.PostAsJsonAsync(PathFor(taskId), new RequestTaskAnalysis(Guid.NewGuid(), "Не терять новый комментарий"), token))
    Check(conflict.StatusCode == HttpStatusCode.Conflict, "A new comment cannot silently disappear into an unrelated active analysis");
using (var oversized = await http.PostAsJsonAsync(PathFor(taskId), new RequestTaskAnalysis(Guid.NewGuid(), new string('я', 4001)), token))
    Check(oversized.StatusCode == HttpStatusCode.BadRequest, "Oversized comment is rejected without truncation");
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var run = await db.ProcessRuns.AsNoTracking().SingleAsync(item => item.ProjectTaskId == taskId, token);
    Check(run.Status == ProcessRunStatus.Running, "Analysis does not change task status");
    var logCount = await db.ProcessRunLogEntries.CountAsync(token);
    await Tick();
    Check(await db.ProcessRunLogEntries.CountAsync(token) == logCount, "Scheduler creates no stage results or task answers");
}

await CompleteFixture(taskId);
await Tick();
Check((await List(taskId)).Items.Count == 1, "Manual in-flight analysis defers, does not replace final automatic analysis");
await FinishAnalysisFixture(first.Id);
await Tick(); await Tick();
var final = (await List(taskId)).Items;
Check(final.Count == 2 && final[0].Source == "Automatic" && final[0].AutomaticCompletionRunId == first.RunId && final[0].Comment is null,
    "One separate final automatic request after manual intermediate analysis");
await FinishAnalysisFixture(final[0].Id); await Tick();
Check((await List(taskId)).Items.Count == 2, "Completed automatic identity is not requeued each tick");
Check((await Submit(taskId, first.RequestId)).Id == first.Id, "Original request stays idempotent after completion");
const string comment = "После обновления этап снова спрашивает API.\nПроверьте передачу привязки, а не наличие change. <script>not executable</script>";
var repeat = await Submit(taskId, Guid.NewGuid(), comment);
Check(repeat.Id != first.Id && repeat.Source == "Manual", "Explicit new manual analysis preserves former reports/requests");
Check(repeat.Comment == comment && (await List(taskId)).Items[0].Comment == comment, "Manual comment round-trips through POST/list/SQLite intact");
var detail = (await http.GetFromJsonAsync<TaskAnalysisDetail>(PathFor(taskId) + "/" + repeat.Id, token))!;
Check(detail.Analysis.Comment == comment && (await Submit(taskId, repeat.RequestId, comment)).Id == repeat.Id,
    "Detail and lost-response replay retain the exact original comment");
using (var changed = await http.PostAsJsonAsync(PathFor(taskId), new RequestTaskAnalysis(repeat.RequestId, "Другой текст"), token))
    Check(changed.StatusCode == HttpStatusCode.Conflict, "Same request identity cannot mutate its comment");

// Rebuild independent services against the same DB (as after API restart).
var registrations = new ServiceCollection(); Register(registrations);
await using (var restarted = registrations.BuildServiceProvider())
await using (var scope = restarted.CreateAsyncScope())
{
    var queue = scope.ServiceProvider.GetRequiredService<TaskAnalysisQueue>();
    Check((await queue.ListAsync(projectId, taskId, null, token))!.Items[0].Id == repeat.Id, "Queue survives host reconstruction");
    Check((await queue.RequestAsync(projectId, taskId, Guid.NewGuid(), null, token))!.Id == repeat.Id, "Restart preserves active-request fencing");
    Check((await queue.GetAsync(projectId, taskId, repeat.Id, token))!.Analysis.Comment == comment, "Comment survives API/service reconstruction");
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check((await db.TaskAnalysisSchedule.SingleAsync(token)).EnabledAt == enabledAt, "Activation watermark is durable and does not slide at restart");
}

await CompleteFixture(finalTaskId);
// Simultaneous scheduler instances do not produce duplicate automatic requests.
await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Tick()));
Check((await List(finalTaskId)).Items.Count == 1 && (await List(finalTaskId)).Items[0].Source == "Automatic", "Concurrent completion schedulers deduplicate");
Check((await List(oldTaskId)).Items.Count == 0 && (await List(stoppedTaskId)).Items.Count == 0, "No accidental historical backfill or stopped-task scheduling");
Check((await List(waitingTaskId)).Items.Count == 0, "A stage result awaiting a human does not trigger task-level analysis");
Check((await Submit(oldTaskId, Guid.NewGuid())).Source == "Manual", "Historical tasks remain manually analysable");
foreach (var protectedTask in new[] { waitingTaskId, stoppedTaskId })
{
    await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var before = JsonSerializer.Serialize(await db.ProcessRuns.AsNoTracking().SingleAsync(item => item.ProjectTaskId == protectedTask, token));
    await Submit(protectedTask, Guid.NewGuid());
    var after = JsonSerializer.Serialize(await db.ProcessRuns.AsNoTracking().SingleAsync(item => item.ProjectTaskId == protectedTask, token));
    Check(before == after, "Manual analysis preserves exact human question/interaction and manual stop");
}

// History pagination is stable and does not hide older analyses.
await FinishAnalysisFixture(repeat.Id);
for (var index = 0; index < 21; index++)
{
    var row = await Submit(taskId, Guid.NewGuid(), index == 0 ? " \r\n\t" : index == 1 ? new string('я', 4000) : null);
    Check(row.Comment == (index == 1 ? new string('я', 4000) : null), "Blank normalization and exact maximum boundary");
    await FinishAnalysisFixture(row.Id);
}
var pageOne = await List(taskId);
Check(pageOne.Items.Count == 20 && pageOne.NextCursor is not null, "Analysis history uses bounded pages");
var pageTwo = (await http.GetFromJsonAsync<TaskAnalysisPage>(PathFor(taskId) + "?before=" + pageOne.NextCursor, token))!;
Check(pageTwo.Items.Count == 4 && pageTwo.NextCursor is null && !pageOne.Items.Select(item => item.Id).Intersect(pageTwo.Items.Select(item => item.Id)).Any(),
    "Analysis history cursor has neither gaps nor duplicates");

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var artifactId = Guid.NewGuid(); var imageId = Guid.NewGuid();
    var pinnedRun = await db.ProcessRuns.AsNoTracking().FirstAsync(r => r.ProjectTaskId == taskId, token);
    var created = DateTimeOffset.UtcNow;
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_artifacts (Id, ProcessRunId, Kind, Name, Content, ContentType, CreatedAt, Status, Role) VALUES ({artifactId}, {pinnedRun.Id}, {"Document"}, {"Roundtrip artifact"}, {"Исходный текст"}, {"text/plain"}, {created}, {"Current"}, {"Documentation"})", token);
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO project_task_images (Id, ProjectTaskId, FileName, ContentType, Content, Role) VALUES ({imageId}, {taskId}, {"roundtrip.png"}, {"image/png"}, {new byte[] { 1, 2, 3, 4 }}, {"Observation"})", token);
    var before = await db.TaskAnalyses.AsNoTracking().OrderBy(row => row.Id)
        .Select(row => new { row.Id, row.RequestId, row.TaskId, row.Status }).ToArrayAsync(token);
    await db.GetService<IMigrator>().MigrateAsync("20261116130000_AddTaskAnalysisQueue", token);
    foreach (var table in new[] { "process_artifacts", "project_task_images" })
        Check(await db.Database.SqlQuery<long>($"SELECT COUNT(*) AS Value FROM pragma_table_info({table}) WHERE name='Role'").SingleAsync(token) == 0,
            "Deep rollback removes future artifact/image Role columns before re-upgrade: " + table);
    Check(await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM task_analyses").SingleAsync(token) == before.Length,
        "Analyst rollback preserves existing queue rows");
    await db.Database.MigrateAsync(token);
    Check(await db.Database.SqlQuery<long>($"SELECT COUNT(*) AS Value FROM process_artifacts WHERE Id={artifactId} AND Content='Исходный текст' AND Name='Roundtrip artifact' AND Role IS NULL").SingleAsync(token) == 1,
        "Artifact original content/identity survive deep down/up; removed Role is not invented on upgrade");
    Check(await db.Database.SqlQuery<long>($"SELECT COUNT(*) AS Value FROM project_task_images WHERE Id={imageId} AND FileName='roundtrip.png' AND hex(Content)='01020304' AND Role IS NULL").SingleAsync(token) == 1,
        "Task image bytes/identity survive deep down/up; removed Role returns nullable");
    var after = await db.TaskAnalyses.AsNoTracking().OrderBy(row => row.Id)
        .Select(row => new { row.Id, row.RequestId, row.TaskId, row.Status }).ToArrayAsync(token);
    Check(before.SequenceEqual(after) && !db.Database.HasPendingModelChanges(), "Analyst rollback/re-upgrade preserves original queue identities and state");
    Check(await db.TaskAnalyses.AllAsync(row => row.Comment == null, token), "Existing historical rows upgrade with no invented manual comment");
}

await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
{
    status = "PASS", scope = "Durable queue/HTTP/SQLite only; no model agent, analysis report or UI yet",
    concurrentManualRequests = simultaneous.Length, firstAnalysisId = first.Id, automaticAnalysisId = final[0].Id,
}), token);
await app.StopAsync(token);
Console.WriteLine("PASS: task-level analysis queue, real HTTP/SQLite, concurrent manual/automatic deduplication, durable restart and no task/stage mutations.");
Console.WriteLine("Evidence: " + root);

void Register(IServiceCollection services)
{
    services.AddLogging(); services.AddTodoGraphApplication().AddTodoGraphInfrastructure(dbPath);
    services.AddSingleton(new TodoGraph.Api.Materials.MaterialSnapshotStore(Path.Combine(root, "continuation-snapshots")));
    services.AddScoped<TaskAnalysisQueue>().AddScoped<TaskAnalysisScheduler>().AddScoped<TaskAnalysisContinuation>().AddScoped<TaskAnalysisControl>();
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
