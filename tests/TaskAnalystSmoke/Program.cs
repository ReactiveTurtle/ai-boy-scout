using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Materials;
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
if (args.FirstOrDefault() == "--replay-snapshot") { await SnapshotReplayChecks.RunAsync(args); return; }
if (args.FirstOrDefault() == "--navigation-snapshot") { await NavigationSnapshotChecks.RunAsync(args); return; }
if (args.FirstOrDefault() == "--compact-projection") { await CompactProjectionChecks.RunAsync(args); return; }
if (args.FirstOrDefault() == "--packet-volume") { await PacketVolumeChecks.RunAsync(args); return; }
if (args.FirstOrDefault() == "--shared-projection") { await SharedProjectionReplay.RunAsync(args); return; }
if (args.FirstOrDefault() == "--oversized-replay") { await OversizedResponseReplay.RunAsync(args); return; }
if (args.FirstOrDefault() == "--range-prototype") { await RangePrototype.RangePrototypeChecks.RunAsync(args); return; }
if (args.FirstOrDefault() == "--real-model-benchmark") { await RealModelBenchmark.RunAsync(args); return; }
if (Array.IndexOf(args, "--installed-api") is var installedIndex && installedIndex >= 0)
{
    var installed = Path.GetFullPath(args[installedIndex + 1]);
    foreach (var assembly in new[] { typeof(TaskAnalysisRunner).Assembly, typeof(TodoGraphDbContext).Assembly })
    {
        var published = Path.Combine(installed, Path.GetFileName(assembly.Location));
        if (!System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(published)).SequenceEqual(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))))
            throw new Exception("Operational fixture must exercise exactly the published assembly: " + published);
    }
    Console.WriteLine("Installed API and Infrastructure assembly hashes match the operational fixture.");
}
var root = Path.GetFullPath(Path.Combine("artifacts", "task-analyst", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--range-full") ? 15 : args.Contains("--browser") ? 7 : 4)); var token = deadline.Token;
var chats = new Chats(); var wire = new Wire(); var transport = new Transport(chats); using var source = new Source(root);
var store = new MaterialSnapshotStore(Path.Combine(root, "snapshots"));
var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
// SQL fault/unique violations below are asserted directly; avoid printing their duplicate expected stack traces.
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Critical);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Update", LogLevel.Critical);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
 builder.Services.AddSingleton(new TaskAnalysisPolicy { NavigationEnabled = false, CumulativeEnabled = false, ProjectionVersion = 2 })
    .AddSingleton<TaskAnalysisProjection>().AddSingleton<TaskAnalysisPacketAgent>().AddSingleton<TaskAnalysisCumulative>().AddSingleton<TaskAnalysisRangeRunner>()
     .AddSingleton<TaskAnalysisNavigationMaterials>().AddSingleton<TaskAnalysisNavigationRunner>()
     .AddScoped<TaskAnalysisRangeControl>().AddScoped<TaskAnalysisControl>();
builder.Services.AddSingleton(store).AddSingleton<IChatSessions>(chats).AddSingleton<ISessionTransport>(transport)
    .AddSingleton<ITextAgentSessions>(wire).AddSingleton<ITaskAnalysisAgent, OpenCodeTaskAnalysisAgent>()
    .AddScoped<TaskAnalysisContinuation>()
    .AddSingleton<TaskAnalysisRunner>().AddScoped<TaskAnalysisQueue>().AddScoped<TaskAnalysisScheduler>()
    .AddScoped<TaskMaterialsReader>().AddScoped<MaterialSnapshotCollector>()
    .AddScoped(_ => new TaskMaterialsOpenCode(new HttpClient(source, false) { BaseAddress = new("http://fixture-materials") }));
await using var app = builder.Build(); app.UseWebSockets(); app.MapTaskAnalysisEndpoints();
var browserUi = args.Contains("--browser") ? new BrowserUiFixture(root, wire) : null;
app.MapGet("/api/model", (HttpContext context) =>
{
    Check(context.Request.Headers.Authorization == "Basic fixture" && context.Request.Query["location[directory]"] == root,
        "Model budget discovery is authenticated and pinned to the captured directory.");
    wire.ModelCatalogReads++;
    return Results.Json(new { data = new[] { new { id = "gpt-6.1-sol", providerID = "openai", enabled = true, status = "active",
        limit = new { context = 628000, input = wire.ModelInputLimit, output = 128000 } } } });
});
browserUi?.MapEndpoints(app);
if (args.Contains("--range-execution") && args.Contains("--browser")) RangeBrowserChecks.MapEndpoints(app);
if (args.Contains("--cumulative") && args.Contains("--browser")) CumulativeBrowserChecks.MapEndpoints(app);
if (args.Contains("--navigation") && args.Contains("--browser")) NavigationBrowserChecks.MapEndpoints(app);
if (args.Contains("--cumulative") && args.Contains("--browser"))
    app.MapPost("/fixture/output-repair/{id:long}/step", async (long id) =>
    { await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(app.Services).ProcessAsync(id, token); return Results.Ok(); });
app.MapGet("/api/session/{id}", (string id) =>
{
    lock (chats.Permissions) return Results.Json(new JsonObject { ["data"] = new JsonObject
        { ["id"] = id, ["permissions"] = chats.Permissions[id].DeepClone() } });
});
app.MapPatch("/api/session/{id}", async (string id, HttpContext context) =>
{
    Check(context.Request.Headers.Authorization == "Basic fixture", "Native patch has authentication");
    var data = (await JsonNode.ParseAsync(context.Request.Body, cancellationToken: token))!.AsObject();
    var permissions = data["permissions"]!.AsArray();
    Check(!permissions.Any(rule => rule?["effect"]?.GetValue<string>() == "allow" &&
        !(rule?["action"]?.GetValue<string>()?.StartsWith("tg_analysis_", StringComparison.Ordinal) ?? false)), "Native configuration never grants execute/shell");
    chats.Permissions[id] = permissions.DeepClone().AsArray();
    if (permissions.Count == 1) chats.AfterRevoke?.Invoke();
    return Results.Ok(new { });
});
app.MapGet("/api/experimental/client-mcp", async (HttpContext context) =>
{
    Check(context.Request.Headers.Authorization == "Basic fixture", "MCP websocket uses authentication");
    Check(context.Request.Query["location[directory]"] == root, "MCP is pinned to captured directory");
    var name = context.Request.Query["name"].ToString();
    using var socket = await context.WebSockets.AcceptWebSocketAsync(); var peer = new Peer(socket);
    try
    {
        Check((await peer.Rpc("tools/list", new(), token))["error"] is not null, "No tools before initialize");
        await peer.Rpc("initialize", new() { ["protocolVersion"] = "2025-11-25" }, token);
        var catalog = (await peer.Rpc("tools/list", new(), token))["result"]!["tools"]!.AsArray();
        Check(catalog.Count == 6 && !catalog.ToJsonString().Contains("execute") &&
            catalog.Any(tool => tool?["name"]?.GetValue<string>() == "analysis_entries" && tool["description"]!.GetValue<string>().Contains("Source snapshot/path/SHA")),
            "Actual native catalog includes bounded entries with original-source and derived-offset contract");
        Check(catalog.Any(tool => tool?["name"]?.GetValue<string>() == "analysis_progress") &&
            catalog.Any(tool => tool?["name"]?.GetValue<string>() == "analysis_entry_review"), "Durable per-entry tools reach actual native catalog");
        await wire.Peers.GetOrAdd(name, _ => Channel.CreateUnbounded<Peer>()).Writer.WriteAsync(peer, token);
        await peer.Done.Task.WaitAsync(context.RequestAborted);
        await socket.ReceiveAsync(new ArraySegment<byte>(new byte[64]), context.RequestAborted); // Wait for the owning adapter's cleanup.
    }
    catch (Exception error) when (error is WebSocketException or OperationCanceledException) { }
});
Guid projectId, taskId, runId, processId;
string taskState, definition;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "Migration model matches runtime");
    var process = TodoGraph.Domain.Processes.Process.Create("Анализ всей задачи", "Сохранить настоящие согласования");
    process.SetOpenCodeProfile("fixture/analyst-model", "Не относится к контракту анализатора", "fixture-variant"); processId = process.Id;
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
    var project = Project.Create("Изолированный проект", root); projectId = project.Id;
    var task = project.CreateTask("Разобрать заминку без ответа за человека", []); taskId = task.Id;
    task.StartProcess(process); var run = task.CurrentProcessRun!; runId = run.Id;
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_stage", "http://fixture/chat");
    task.CompleteCurrentProcessStage(new(null, null, "Какое бизнес-правило выбрать?", "Выполненная работа сохранена", null));
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, run, token);
    var old = new ProcessRunRecord { Id = Guid.NewGuid(), ProjectTaskId = taskId, ProcessId = processId,
        ProcessName = process.Name, Status = ProcessRunStatus.Superseded };
    db.ProcessRuns.Add(old);
    var savedStage = await db.ProcessRunStages.AsNoTracking().FirstAsync(item => item.ProcessRunId == runId, token);
    db.ProcessRunBlocks.Add(new() { ProcessRunId = old.Id, BlockId = savedStage.BlockId, Position = 1 });
    db.ProcessRunStages.Add(new() { ProcessRunId = old.Id, BlockId = savedStage.BlockId, StageId = savedStage.StageId,
        StageHash = savedStage.StageHash, Position = 1 });
    db.ProcessRunStageExecutions.Add(new() { Id = Guid.NewGuid(), ProcessRunId = old.Id, BlockId = savedStage.BlockId,
        StageId = savedStage.StageId, OpenCodeSessionId = "ses_prior", Sequence = 1, ExecutionNumber = 1 });
    await db.SaveChangesAsync(token);
    taskState = JsonSerializer.Serialize(await db.ProcessRuns.AsNoTracking().SingleAsync(item => item.Id == runId, token));
    definition = (await scope.ServiceProvider.GetRequiredService<ProcessCatalogHandler>().GetAsync(processId, token))!.SourceText;
}
// Historical task-scoped capture with archived-only chats, enough to exercise evidence pagination and provenance.
var archive = new MaterialSnapshot(Guid.NewGuid(), projectId, taskId, runId, "forensic", "complete", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(-1), false, [], []);
var archivedFiles = new List<MaterialFile>();
for (var index = 0; index < 22; index++)
    archivedFiles.Add(await store.WriteAsync(archive, $"sessions/ses_archived_{index}/transcript.json",
        Encoding.UTF8.GetBytes($"{{\"messageId\":\"msg_archived_{index}\",\"text\":\"Historical linked task data\"}}"), token));
archivedFiles.Add(await store.WriteAsync(archive, "sessions.json", JsonSerializer.SerializeToUtf8Bytes(new
{
    sessions = Enumerable.Range(0, 22).Select(index => new { sessionId = "ses_archived_" + index,
        links = new[] { new { runId, role = "stage" } } }).ToArray(),
}), token));
await store.SaveAsync(archive with { Files = archivedFiles }, token);
await app.StartAsync(token); transport.Address = app.Urls.Single(); using var http = new HttpClient { BaseAddress = new(transport.Address) };
string PathFor(long? id = null) => $"/api/projects/{projectId}/tasks/{taskId}/analyses" + (id is null ? "" : "/" + id);
async Task<TaskAnalysisView> Submit(string? comment = null)
{
    using var response = await http.PostAsJsonAsync(PathFor(), new RequestTaskAnalysis(Guid.NewGuid(), comment), token);
    Check(response.StatusCode == HttpStatusCode.Accepted, "Manual analysis accepted");
    return (await response.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
}
async Task<TaskAnalysisDetail> Detail(long id) => (await http.GetFromJsonAsync<TaskAnalysisDetail>(PathFor(id), token))!;
TaskAnalysisRunner Runner() => ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(app.Services);
async Task Capture(long id)
{
    await Runner().ProcessAsync(id, token);
    var queued = await Detail(id); Check(queued.Analysis.Status == "Capturing" && queued.Analysis.ChatId is null, "Capture reserved before model/chat work");
    var snapshot = (await store.GetAsync(projectId, taskId, queued.Analysis.SnapshotId!.Value, token))!;
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<MaterialSnapshotCollector>().CollectAsync(snapshot, token);
}
async Task Complete(long id) { await Capture(id); await Runner().ProcessAsync(id, token); }

if (args.Contains("--range-storage"))
{
    await RangeStorageChecks.RunAsync(app.Services, projectId, taskId, runId, root, token);
    await app.StopAsync(token); Console.WriteLine("Evidence: " + root); return;
}
if (args.Contains("--navigation"))
{
    await NavigationChecks.RunAsync(app.Services, http, wire, chats, store, projectId, taskId, runId, root, args.Contains("--browser"), token);
    await app.StopAsync(token); Console.WriteLine("Evidence: " + root); return;
}
if (args.Contains("--range-execution"))
{
    await RangeExecutionChecks.RunAsync(app.Services, wire, chats, store, projectId, taskId, runId, root, token, args.Contains("--browser") ? transport.Address : null);
    await app.StopAsync(token); Console.WriteLine("Evidence: " + root); return;
}
if (args.Contains("--range-full"))
{
    await RangeFullReplay.RunAsync(app.Services, wire, chats, store, projectId, taskId, runId, root, args[Array.IndexOf(args, "--range-full") + 1], token);
    await app.StopAsync(token); Console.WriteLine("Evidence: " + root); return;
}
if (args.Contains("--cumulative"))
{
    await CumulativeChecks.RunAsync(app.Services, http, wire, chats, store, projectId, taskId, runId, Capture, Detail, root, args.Contains("--browser"), token);
    await app.StopAsync(token); Console.WriteLine("Evidence: " + root); return;
}

const string focus = "Повторно запрашивается способ передачи OpenSpec.\nПроверьте конкретный сбой, не отвечайте за пользователя. <script>data only</script>";
var png = Convert.FromBase64String(await File.ReadAllTextAsync("tests/Fixtures/reply-image.png.base64", token));
var focusRequest = new RequestTaskAnalysis(Guid.NewGuid(), focus);
async Task<HttpResponseMessage> Upload(byte[] bytes, string filename = "Фокус анализа.png")
{
    using var body = new MultipartFormDataContent();
    body.Add(new StringContent(JsonSerializer.Serialize(focusRequest, new JsonSerializerOptions(JsonSerializerDefaults.Web))), "payload");
    body.Add(new ByteArrayContent(bytes), "images", filename);
    return await http.PostAsync(PathFor(), body, token);
}
using var upload = await Upload(png);
Check(upload.StatusCode == HttpStatusCode.Accepted, "Manual analysis with image accepted: " + await upload.Content.ReadAsStringAsync(token));
var first = (await upload.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
using var retry = await Upload(png);
Check((await retry.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!.Id == first.Id, "Image retry reuses the analysis");
using var changed = await Upload(png, "Изменённый файл.png");
Check(changed.StatusCode == HttpStatusCode.Conflict, "An existing request cannot change its images");
await Complete(first.Id); var result = await Detail(first.Id);
Check(wire.AnalystImages.Single().Single().Content.SequenceEqual(png), "Analyst receives exact PNG bytes after queue processing");
var attachment = result.Analysis.Images.Single();
Check((await http.GetByteArrayAsync(PathFor(first.Id) + $"/images/{attachment.Id}", token)).SequenceEqual(png), "Saved analyst image served from fresh request");
Check(result.Analysis.Comment == focus && wire.AnalystContexts.Count == 1 &&
    JsonDocument.Parse(wire.AnalystContexts[0]).RootElement.GetProperty("comment").GetString() == focus,
    "The exact manual comment reaches the actual native analyst prompt and detail API as task data");
await using (var scope = app.Services.CreateAsyncScope())
{
    var row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.AsNoTracking().SingleAsync(item => item.Id == first.Id, token);
    Check(JsonSerializer.Deserialize<TaskAnalysisInput>(row.InputJson!, TaskAnalysisEvidence.Json)!.Comment == focus,
        "The comment is frozen in durable input before model work");
}
Check(result.Analysis.Status == "Completed" && result.IsInterim == true && result.Report!.Contains("промежуточный"), "Independent interim report saved with host scope");
Check(result.Files.Count > 20 && result.Files.All(file => file.ReadThrough == file.Characters && file.ReviewStatus == "Reviewed"), "All pages and durable reviewed receipts");
Check(result.Files.Any(file => file.Path.Contains("ses_archived_")) && result.Gaps.Any(gap => gap.Status == "archived-evidence"), "Archived task evidence retained with provenance");
Check(source.Exports.SetEquals(["ses_stage", "ses_child", "ses_prior"]), "All runs and child sessions collected, not just current final summary");
Check(wire.GuardChecks >= 9 && wire.Models.All(model => model == "fixture/analyst-model"), "Caller/path/budget/extra-field/shell/review guards and saved model");
Check(chats.Permissions.Values.All(rules => rules.Count == 1 && rules[0]!["effect"]!.GetValue<string>() == "deny"), "Read capabilities revoked after report");
var calls = wire.Calls; var created = chats.Created; await Runner().ProcessAsync(first.Id, token);
Check(wire.Calls == calls && chats.Created == created, "Terminal requests never re-execute");

// Roll back only this new additive table. Do not silently bypass the unrelated historical DropColumn failure.
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var count = await db.TaskAnalysisFiles.CountAsync(token);
    await db.GetService<IMigrator>().MigrateAsync("20261118170000_AddArtifactRoles", token);
    Check(await db.TaskAnalysisFiles.CountAsync(token) == count, "Entry-table rollback preserves original analysis/file records");
    var upgradeRequest = Guid.NewGuid();
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO task_analyses (RequestId, ProjectId, TaskId, RunId, ActiveTaskId, Source, Status, CreatedAt, ChatId, LeaseUntil, HandoffStatus)
        SELECT {upgradeRequest}, ProjectId, TaskId, RunId, TaskId, 'Manual', 'Analyzing', CreatedAt, ChatId, 0, 'NotRequested'
        FROM task_analyses WHERE Id = {first.Id}
        """, token);
    await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges() && !await db.TaskAnalysisEntries.AnyAsync(token), "Entry-table re-upgrade never invents historical progress");
    var upgraded = await db.TaskAnalyses.SingleAsync(x => x.RequestId == upgradeRequest, token);
    Check(upgraded.AgentTurnState == "Running" && upgraded.AgentTurn == 0 && upgraded.AgentReport is null,
        "Upgrade recovers pre-checkpoint in-flight turns instead of trusting their late reports");
    Check((await db.TaskAnalyses.AsNoTracking().SingleAsync(x => x.Id == first.Id, token)).Report == result.Report,
        "Recovery migration leaves historical terminal reports unchanged");
    db.TaskAnalyses.Remove(upgraded); await db.SaveChangesAsync(token);
}

wire.Handler = (peer, session, ct) => StructuredChecks.RunAsync(peer, session, ct);
var structured = await Submit(); await Complete(structured.Id); wire.Handler = null;
Check((await Detail(structured.Id)).Analysis.Status == "Partial", "Host keeps structured-only review partial");

foreach (var previousToolCount in new[] { 3, 4 })
{
    var legacy = await Submit(); await Capture(legacy.Id);
    chats.AfterCreate = () =>
    {
        var chat = chats.Items.Keys.Last(); var prefix = $"tg_analysis_{chat:N}_{legacy.Id}";
        chats.Permissions[Chats.Native(chat)] = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
        foreach (var tool in new[] { "analysis_files", "analysis_read", "analysis_review", "analysis_entries" }.Take(previousToolCount))
            chats.Permissions[Chats.Native(chat)].Add(new JsonObject { ["action"] = prefix + "_" + tool, ["resource"] = "*", ["effect"] = "allow" });
    };
    try { await Runner().ProcessAsync(legacy.Id, token); }
    finally { chats.AfterCreate = null; }
    Check((await Detail(legacy.Id)).Analysis.Status == "Completed", "Complete historical capability sets remain recoverable");
}

// Entry progress, not just whole-file reads, survives an interrupted host and new tools/runner instance.
var entryResume = await Submit(); await Capture(entryResume.Id);
using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    wire.Handler = (peer, session, ct) => EntryProgressChecks.BeginAsync(peer, session, host, ct);
    try { await Runner().ProcessAsync(entryResume.Id, host.Token); throw new Exception("Entry checkpoint cancellation expected."); }
    catch (OperationCanceledException) when (host.IsCancellationRequested) { }
    finally { wire.Handler = null; }
}
var entryEnvelopes = wire.Envelopes.Count; created = chats.Created;
wire.Handler = EntryProgressChecks.ResumeAsync;
try { await Runner().ProcessAsync(entryResume.Id, token); }
finally { wire.Handler = null; }
Check((await Detail(entryResume.Id)).Analysis.Status == "Partial" && wire.Envelopes.Count == entryEnvelopes + 1 && chats.Created == created,
    "Fresh runner resumes saved entry in the same chat, fenced recovery turn and honest Partial");
await EntryProgressStorageChecks.RunAsync(app.Services, root, first.Id, token);

await RecoveryChecks.RunAsync(app.Services, wire, chats, () => Submit(), Capture, Detail, token);

// A model's optimistic prose cannot override host coverage.
wire.Handler = async (peer, session, ct) => await wire.ReviewAll(peer, session, ct, skipLast: true) +
    "\n\nДлинный отчёт для проверки передачи без старого лимита 8000: " + new string('я', 16000) + "\nКОНЕЦ-ДЛИННОГО-ОТЧЁТА";
var partial = await Submit(); await Complete(partial.Id); var partialResult = await Detail(partial.Id);
Check(partialResult.Analysis.Status == "Partial" && partialResult.Report!.Contains("Разбор частичный") && partialResult.Files.Any(file => file.ReviewStatus == "Pending"),
    "Unread/pending evidence forces Partial despite optimistic model report"); wire.Handler = null;

// Cancel host after the durable raw-result checkpoint but before the final report receipt.
var interrupted = await Submit(focus); await Capture(interrupted.Id);
using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    chats.AfterRevoke = host.Cancel;
    try { await Runner().ProcessAsync(interrupted.Id, host.Token); throw new Exception("Host cancellation expected."); }
    catch (OperationCanceledException) when (host.IsCancellationRequested) { }
    finally { chats.AfterRevoke = null; }
}
var suspended = await Detail(interrupted.Id); calls = wire.Calls; created = chats.Created;
Check(suspended.Analysis.Status == "Analyzing" && suspended.Analysis.ChatId is not null, "Durable in-flight phase/chat survive shutdown");
await using (var expired = app.Services.CreateAsyncScope())
    await expired.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.Where(row => row.Id == interrupted.Id)
        .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, "abandoned-fixture-host")
            .SetProperty(row => row.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds()), token);
await Runner().ProcessAsync(interrupted.Id, token);
Check((await Detail(interrupted.Id)).Analysis.Status == "Completed" && (await Detail(interrupted.Id)).Analysis.Comment == focus &&
    wire.Calls == calls && chats.Created == created, "Restart reconciles existing report/comment, no duplicate chat or model work");

// Mid-review shutdown continues the same chat with a new fenced message and saved coverage, not a fresh stage.
var midway = await Submit(); await Capture(midway.Id);
using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    wire.Handler = async (peer, session, ct) =>
    {
        var file = Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, ct))["files"]![0]!;
        var id = file["fileId"]!.GetValue<int>();
        Wire.Payload(await peer.Tool("analysis_read", new() { ["fileId"] = id, ["offset"] = 0, ["length"] = 100 }, session, ct));
        host.Cancel(); ct.ThrowIfCancellationRequested(); return "never";
    };
    try { await Runner().ProcessAsync(midway.Id, host.Token); throw new Exception("Mid-review cancellation expected."); }
    catch (OperationCanceledException) when (host.IsCancellationRequested) { }
    finally { wire.Handler = null; }
}
var mid = await Detail(midway.Id); var native = Chats.Native(mid.Analysis.ChatId!.Value);
Check(mid.Files[0].ReadThrough == 100 && mid.Files[0].ReviewStatus == "Pending", "Reading does not manufacture Reviewed and survives restart");
var envelopes = wire.Envelopes.Count; created = chats.Created; await Runner().ProcessAsync(midway.Id, token);
Check((await Detail(midway.Id)).Analysis.Status == "Completed" && wire.Envelopes.Count == envelopes + 1 && chats.Created == created,
    "Resumed request fences the interrupted envelope, preserves native chat and existing coverage");

// A second concurrent runner cannot enter an owned lease.
var leased = await Submit(); await Capture(leased.Id);
var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
wire.Handler = async (peer, session, ct) => { entered.TrySetResult(); await release.Task.WaitAsync(ct); return await wire.ReviewAll(peer, session, ct); };
var inFlight = Runner().ProcessAsync(leased.Id, token); await entered.Task.WaitAsync(token); calls = wire.Calls;
await Runner().ProcessAsync(leased.Id, token); Check(wire.Calls == calls, "Competing runner does not duplicate analysis turn");
release.TrySetResult(); await inFlight; wire.Handler = null;

// Unknown chat-creation outcome is fail-closed, never a second implicit creation.
var uncertain = await Submit(); await Capture(uncertain.Id);
using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    chats.AfterCreate = host.Cancel;
    try { await Runner().ProcessAsync(uncertain.Id, host.Token); throw new Exception("Create cancellation expected."); }
    catch (OperationCanceledException) when (host.IsCancellationRequested) { }
    finally { chats.AfterCreate = null; }
}
created = chats.Created; await Runner().ProcessAsync(uncertain.Id, token);
Check((await Detail(uncertain.Id)).Analysis.Status == "Failed" && chats.Created == created, "Unknown chat creation never replays native side effect");

// Permission drift is not repaired by granting/overwriting rights.
chats.Tamper = true; var tampered = await Submit(); await Complete(tampered.Id); chats.Tamper = false;
Check((await Detail(tampered.Id)).Analysis.Status == "Failed" && chats.Permissions.Values.Any(rules => rules.Any(rule => rule?["action"]?.GetValue<string>() == "execute")),
    "Unexpected permissions stop analysis and are not silently rewritten");

// Native outage: analyse available local/archived evidence, but never claim complete coverage.
source.Unavailable = true; var outage = await Submit(); await Complete(outage.Id); source.Unavailable = false;
var outageResult = await Detail(outage.Id);
Check(outageResult.Analysis.Status == "Partial" && outageResult.Gaps.Any(gap => gap.Status == "unavailable") && outageResult.Files.Any(file => file.Path.Contains("transcript")),
    "Outage is explicit, archived evidence remains readable and cannot manufacture completeness");

// Evidence integrity is enforced before handing bytes to the model.
wire.Handler = async (peer, session, ct) =>
{
    var file = Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, ct))["files"]![0]!;
    var snapshotId = file["snapshotId"]!.GetValue<Guid>(); var fileId = file["fileId"]!.GetValue<int>();
    var original = Wire.Payload(await peer.Tool("analysis_read", new() { ["fileId"] = fileId, ["offset"] = 0, ["length"] = 100 }, session, ct));
    var record = Wire.Payload(await peer.Tool("analysis_entries", new() { ["fileId"] = fileId, ["section"] = "executions", ["executionId"] = "",
        ["index"] = 0, ["offset"] = 0, ["length"] = 16384 }, session, ct))["page"]!["entry"]!;
    await File.AppendAllTextAsync(Path.Combine(store.DirectoryFor(projectId, taskId, snapshotId), "todograph.json"), " ", ct);
    var entryReview = await peer.Tool("analysis_entry_review", new() { ["fileId"] = fileId, ["section"] = "executions", ["index"] = record["index"]!.GetValue<int>(),
        ["status"] = "Reviewed", ["note"] = "Нельзя принять изменённый original source" }, session, ct);
    Check(entryReview["isError"]!.GetValue<bool>(), "Entry Reviewed independently rechecks original source SHA");
    var cached = Wire.Payload(await peer.Tool("analysis_read", new() { ["fileId"] = fileId, ["offset"] = 0, ["length"] = 100 }, session, ct));
    Check(original["text"]!.GetValue<string>() == cached["text"]!.GetValue<string>(), "Cached fragments return original verified bytes, never changed content");
    var offset = 100; var total = file["characters"]!.GetValue<int>();
    while (offset < total)
        offset = Wire.Payload(await peer.Tool("analysis_read", new() { ["fileId"] = fileId, ["offset"] = offset, ["length"] = 16384 }, session, ct))["end"]!.GetValue<int>();
    var review = await peer.Tool("analysis_review", new() { ["fileId"] = fileId, ["status"] = "Reviewed", ["note"] = "Недопустимое утверждение о неизменном источнике" }, session, ct);
    Check(review["isError"]!.GetValue<bool>(), "Mid-read disk corruption is detected by final SHA recheck before Reviewed");
    Wire.Payload(await peer.Tool("analysis_review", new() { ["fileId"] = fileId, ["status"] = "Blocked", ["note"] = "Fixture: независимая проверка SHA отклонила изменившийся материал" }, session, ct));
    return "# Частичный отчёт\nМатериал изменился; полное исследование не подтверждено.";
};
var corrupted = await Submit(); await Complete(corrupted.Id); wire.Handler = null;
Check((await Detail(corrupted.Id)).Analysis.Status == "Partial" && (await Detail(corrupted.Id)).Files[0].ReviewStatus == "Blocked",
    "Integrity failure remains a visible blocked coverage item");

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(JsonSerializer.Serialize(await db.ProcessRuns.AsNoTracking().SingleAsync(item => item.Id == runId, token)) == taskState,
        "Exact task question/interaction/state remain unchanged");
    Check((await scope.ServiceProvider.GetRequiredService<ProcessCatalogHandler>().GetAsync(processId, token))!.SourceText == definition,
        "Analysis did not change the process");
}

// Confirm the known materials gap rather than claiming coverage for an omitted coordinator history.
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    db.TaskSupplements.Add(new() { ProjectId = projectId, TaskId = taskId, RunId = runId, RequestId = Guid.NewGuid(),
        Text = "Fixture: дополнение задачи, отсутствующее в старом materials-контракте", Status = "Recorded", CreatedAt = DateTimeOffset.UtcNow });
    await db.SaveChangesAsync(token);
}
var omitted = await Submit(); await Complete(omitted.Id);
Check((await Detail(omitted.Id)).Analysis.Status == "Partial" && (await Detail(omitted.Id)).Gaps.Any(gap => gap.Source == "task-supplements"),
    "Missing supplement/coordinator source is explicit, not silently complete");

// Actual handler completion -> scheduler -> material worker -> analyst worker. The fixture, not the analyst, supplies the human answer.
await using (var scope = app.Services.CreateAsyncScope())
{
    var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
    await handler.SubmitUserResponseAsync(projectId, taskId, "Fixture: настоящий ответ пользователя для завершения тестовой задачи", token);
    Check((await handler.SubmitStageResultAsync(projectId, taskId, new(null, null, null, "Тестовая задача завершена", null), token))!.Status == ProcessRunStatus.Completed,
        "Whole fixture task reaches Completed through normal handlers");
    await scope.ServiceProvider.GetRequiredService<TaskAnalysisScheduler>().ScheduleAsync(token);
}
var final = (await http.GetFromJsonAsync<TaskAnalysisPage>(PathFor(), token))!.Items[0];
Check(final.Source == "Automatic" && final.Id != first.Id, "Automatic final analysis remains separate from manual interim reports");
using (var analystWorker = ActivatorUtilities.CreateInstance<TaskAnalysisWorker>(app.Services))
using (var materialWorker = ActivatorUtilities.CreateInstance<MaterialSnapshotWorker>(app.Services))
{
    await analystWorker.ProcessPendingAsync(token); await materialWorker.ProcessPendingAsync(token); await analystWorker.ProcessPendingAsync(token);
}
Check((await Detail(final.Id)).IsInterim == false && (await Detail(final.Id)).Analysis.Status == "Partial" &&
    (await Detail(final.Id)).Report!.Contains("итоговый"), "Final automatic report generated by production workers, with known coverage gap retained");
var publicJson = await http.GetStringAsync(PathFor(), token);
Check(!publicJson.Contains("inputJson") && !publicJson.Contains("leaseOwner") && !publicJson.Contains("Системная граница"), "History API exposes no private input/leases/full reports");
using (var wrong = await http.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/analyses/{first.Id}", token))
    Check(wrong.StatusCode == HttpStatusCode.NotFound, "Detail API validates project ownership");
await ContinuationChecks.RunAsync(app.Services, http, wire, projectId, taskId, entryResume.Id, first.Id, token);
if (browserUi is not null) await browserUi.RunAsync(app.Services, app.Urls.Single(), projectId, processId, token);

await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { status = "PASS", firstAnalysis = first.Id,
    files = result.Files.Count, wire.GuardChecks, chats.Created, wire.Calls, uniqueModelEnvelopes = wire.Envelopes.Count,
    scope = "Real HTTP/SQLite/forensic collector/authenticated WebSocket and production model adapter; controlled native/model answers, not live model quality" }), token);
await app.StopAsync(token);
Console.WriteLine("PASS: independent read-only analyst: all-run/child/archived evidence, authenticated native MCP, guarded reads/reviews, durable report and restart reconciliation, leases and exact human gates preserved.");
Console.WriteLine("Evidence: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
