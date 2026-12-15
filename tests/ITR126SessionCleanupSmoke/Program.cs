using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Materials;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using ModuleContracts.Sessions.Transport;
using SessionManagement;

var root = Directory.CreateDirectory(Path.Combine(args[0], "session-cleanup-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    await VerifyControlled();
    if (args.Contains("--live")) await VerifyLive();
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

ServiceProvider Services(string name, HttpMessageHandler? fixture = null) => new ServiceCollection().AddLogging(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning))
    .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, name + ".db"))
    .AddSessionManagement(Path.Combine(root, name + ".db"))
    .AddSingleton<ProcessRunCancellation>()
    .AddSingleton(new MaterialSnapshotStore(Path.Combine(root, name + "-materials")))
    .AddSingleton(provider => new TaskMaterialsOpenCode(new HttpClient(fixture ?? new MaterialsOpenCodeHandler(provider.GetRequiredService<ISessionTransport>())) { BaseAddress = new Uri("http://fixture/") }))
    .AddSingleton(provider => new ArchivedSessionCleaner(new HttpClient(fixture ?? provider.GetRequiredService<ISessionTransport>().CreateProtocolHandler())
        { BaseAddress = new OpenCodeServerOptions().BaseUri }, Options.Create(new OpenCodeServerOptions())))
    .AddScoped<TaskMaterialsReader>().AddScoped<MaterialSnapshotCollector>().AddScoped<MaterialArchiveCoordinator>()
    .BuildServiceProvider();
OpenCodeSessionCleanupWorker Worker(ServiceProvider services, IOpenCodeSessionClient client) => new(
    services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<ProcessRunCancellation>(),
    services.GetRequiredService<ILogger<OpenCodeSessionCleanupWorker>>());
async Task<ProcessRun> Read(ServiceProvider services, Guid taskId)
{
    await using var scope = services.CreateAsyncScope();
    return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, CancellationToken.None))!;
}
static void Chat(ProcessRun run, string id) => run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, id, "http://localhost:4096/session/" + id);
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
static ProcessStageResult Done() => new(null, null, null, "Verified completion", null);

async Task VerifyControlled()
{
    var worktree = Directory.CreateDirectory(Path.Combine(root, "worktree")).FullName;
    using var transport = new CleanupTransport();
    using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    await using var services = Services("controlled", transport);
    var definition = TodoGraph.Domain.Processes.Process.Create("Cleanup", "Prepare");
    definition.SetOpenCodeProfile("test/model", "Cleanup test", null);
    definition.Blocks[0].AddStage("Finish", "Finish work");
    var project = Project.Create("Cleanup", root);
    var task = project.CreateTask("Complete this task", []);
    task.StartProcess(definition);
    var original = task.CurrentProcessRun!;
    Chat(original, "ses_history");
    original.RequestStop(); original.RecordStopResult(null);
    var protectedTasks = new List<ProjectTask>();
    foreach (var state in new[] { "running", "waiting", "blocked", "stopped" })
    {
        var other = project.CreateTask(state, []); other.StartProcess(definition);
        var run = other.CurrentProcessRun!; Chat(run, "ses_" + state);
        if (state == "waiting") other.CompleteCurrentProcessStage(Done() with { UserPrompt = "Confirm integration" });
        if (state == "blocked") run.BlockCurrentStage("Network unavailable");
        if (state == "stopped") { run.RequestStop(); run.RecordStopResult(null); }
        protectedTasks.Add(other);
        transport.Add("ses_" + state, root);
    }
    transport.Add("ses_history", root);
    transport.Add("ses_first", root);
    transport.Add("ses_second", worktree);
    transport.Add("ses_child", worktree, "ses_second");
    transport.Add("ses_grandchild", worktree, "ses_child");
    transport.Add("ses_manual", root);
    for (var i = 0; i < 105; i++) transport.Add("ses_review_" + i, root, title: OpenCodeSessionClient.ReviewSessionTitlePrefix(task.Id) + i);
    transport.Add("ses_other_review", root, title: OpenCodeSessionClient.ReviewSessionTitlePrefix(protectedTasks[0].Id) + "other");
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, original, CancellationToken.None);
        foreach (var other in protectedTasks) await runs.SaveAsync(other.Id, other.CurrentProcessRun!, CancellationToken.None);
        task.RestartProcess(definition.CaptureSnapshot(), definition.Blocks[0].Stages[0].Id, "Fixture-selected continuation Stage");
        await runs.ReplaceAsync(task.Id, original.Id, task.CurrentProcessRun!, CancellationToken.None);
    }
    var current = task.CurrentProcessRun!;
    Chat(current, "ses_first");
    task.CompleteCurrentProcessStage(Done() with { WorkingDirectory = worktree,
        Artifacts = [new ProcessArtifactResult("Result.md", "# Preserved document")] });
    Chat(current, "ses_second");
    await using (var scope = services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, current, CancellationToken.None);
        await runs.StartStageProcessingAsync(task.Id, current.CurrentStageExecutionId!.Value, CancellationToken.None);
    }
    await Task.Delay(20);
    task.CompleteCurrentProcessStage(Done());
    Guid artifactId;
    await using (var scope = services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, current, CancellationToken.None);
        artifactId = current.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Markdown).Id;
        await scope.ServiceProvider.GetRequiredService<ArtifactReviewHandler>().AddAsync(project.Id, task.Id, current.Id,
            artifactId, "Keep this review comment", null, CancellationToken.None);
    }
    var before = await Read(services, task.Id);
    Check(before.StageExecutions.Last().Timing is { State: ProcessStageTimingState.Finished, ProcessingMilliseconds: > 0 },
        "The timing-preservation scenario did not record real processing time.");
    // Explicit zero-day policy, then complete the background archive before testing cleanup retries.
    var archiveStore = services.GetRequiredService<MaterialSnapshotStore>();
    Directory.CreateDirectory(archiveStore.Root);
    await File.WriteAllTextAsync(Path.Combine(archiveStore.Root, "settings.json"), "{\"archiveAfterDays\":0}");
    await using (var scope = services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<MaterialArchiveCoordinator>().EnsureArchivedAsync(project.Id, task.Id, current.Id, default);
    using (var archiver = new MaterialSnapshotWorker(services.GetRequiredService<IServiceScopeFactory>(), archiveStore,
        services.GetRequiredService<ILogger<MaterialSnapshotWorker>>())) await archiver.ProcessPendingAsync(default);
    var captured = (await archiveStore.ListAsync(project.Id, task.Id, default)).Single();
    Check(captured.Status == "complete", "Cleanup fixture did not archive first: " + JsonSerializer.Serialize(captured.Gaps));
    transport.FailSession = "ses_second";
    using (var worker = Worker(services, client)) await worker.CleanCompletedTasksAsync(CancellationToken.None);
    var partial = await Read(services, task.Id);
    Check(partial.StageExecutions[1].OpenCodeChat is not null, "A false acknowledgement cleared the retry reference.");
    transport.FailSession = null;
    // Simulate a restart: a fresh worker must recover from the persisted partial cleanup.
    using (var restarted = Worker(services, client))
    {
        await restarted.StartAsync(CancellationToken.None);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while ((await Read(services, task.Id)).StageExecutions.Any(item => item.OpenCodeChat is not null))
                await Task.Delay(30, deadline.Token);
            while (transport.Sessions.Keys.Any(id => id.StartsWith("ses_review_"))) await Task.Delay(30, deadline.Token);
        }
        finally { await restarted.StopAsync(CancellationToken.None); }
    }
    var after = await Read(services, task.Id);
    Check((await History()).Single().StageExecutions.All(item => item.OpenCodeChat is null), "Historical chat was retained after successful cleanup.");
    Check(before.TaskLog.SequenceEqual(after.TaskLog) && JsonSerializer.Serialize(before.Artifacts) == JsonSerializer.Serialize(after.Artifacts) &&
        before.StageExecutions.Select(item => item.Timing).SequenceEqual(after.StageExecutions.Select(item => item.Timing)),
        "Cleanup changed logs, artifacts or execution timing.");
    Check(transport.Sessions.Keys.Order().SequenceEqual(new[] { "ses_blocked", "ses_manual", "ses_other_review", "ses_running", "ses_stopped", "ses_waiting" }),
        "Cleanup retained owned sessions or removed an unrelated session.");
    Check(transport.Deleted.IndexOf("ses_grandchild") < transport.Deleted.IndexOf("ses_child") &&
        transport.Deleted.IndexOf("ses_child") < transport.Deleted.IndexOf("ses_second"), "Children were not removed before their parent.");
    await using (var scope = services.CreateAsyncScope())
    {
        var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
        var dto = (await handler.GetAsync(project.Id, task.Id, CancellationToken.None))!;
        Check(dto.StageExecutions.All(item => item.ChatUrl is null), "API DTO still links to deleted sessions.");
        var comments = await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().ListAsync(current.Id, CancellationToken.None);
        Check(comments.Single().ArtifactId == artifactId && comments.Single().Text == "Keep this review comment", "Cleanup deleted comments.");
        // A document operation that read the completed run before cleanup must not resurrect old chat URLs.
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, before, CancellationToken.None);
    }
    Check((await Read(services, task.Id)).StageExecutions.All(item => item.OpenCodeChat is null), "A stale completed-run save resurrected deleted links.");
    using (var worker = Worker(services, client)) await worker.CleanCompletedTasksAsync(CancellationToken.None);
    Check(transport.Sessions.Count == 6, "Repeated cleanup changed unrelated chats.");
    // A missing root is an idempotent success, including after a crash between delete and DB update.
    await client.DeleteSessionTreeAsync("ses_missing", root, CancellationToken.None);
    // Hold the same mutex used by refresh/switch while cleanup selects the old Completed run.
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var changes = services.GetRequiredService<ProcessRunCancellation>();
    var switching = changes.ChangeAsync(task.Id, async () => { entered.SetResult(); await release.Task; return true; }, CancellationToken.None);
    await entered.Task;
    using (var racingCleaner = Worker(services, client))
    {
        var cleaning = racingCleaner.CleanCompletedTasksAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            task.RestartProcess(definition.CaptureSnapshot(), definition.Blocks[0].Stages[0].Id, "Fixture-selected continuation Stage");
            Chat(task.CurrentProcessRun!, "ses_replacement"); transport.Add("ses_replacement", root);
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().ReplaceAsync(task.Id, current.Id, task.CurrentProcessRun!, CancellationToken.None);
        }
        finally { release.SetResult(); await switching; }
        await cleaning;
    }
    Check(transport.Sessions.ContainsKey("ses_replacement") && (await Read(services, task.Id)).StageExecutions.Single().OpenCodeChat is not null,
        "Cleanup raced a process replacement and deleted its new chat.");
    Console.WriteLine("PASS: Completed/history/descendant cleanup, 105 review chats, directory handoff, false-ack retry across restart, missing-root idempotency, unrelated/non-completed isolation, preserved documents/comments/timing, no stale-link resurrection and switch-race isolation.");

    async Task<IReadOnlyList<ProcessRun>> History()
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().ListSupersededAsync(task.Id, CancellationToken.None);
    }
}

async Task VerifyLive()
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:4096") };
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    await using var services = Services("live");
    var created = new List<string>();
    var definition = TodoGraph.Domain.Processes.Process.Create("Disposable live cleanup", "Finish");
    definition.SetOpenCodeProfile("test/model", "No model call", null);
    var project = Project.Create("Disposable cleanup smoke", root);
    var task = project.CreateTask("Disposable completed task", []); task.StartProcess(definition);
    var directory = Uri.EscapeDataString(root);
    try
    {
        var parent = await Create("ITR126 disposable task Stage", null);
        var child = await Create("ITR126 disposable child", parent);
        var grandchild = await Create("ITR126 disposable grandchild", child);
        var unrelated = await Create("ITR126 disposable unrelated control", null);
        var review = await Create(OpenCodeSessionClient.ReviewSessionTitlePrefix(task.Id) + "disposable", null);
        Chat(task.CurrentProcessRun!, parent); task.CompleteCurrentProcessStage(Done());
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
        }
        using (var worker = Worker(services, client)) await worker.CleanCompletedTasksAsync(CancellationToken.None);
        foreach (var id in new[] { parent, child, grandchild, review })
        {
            using var response = await http.GetAsync($"session/{id}?directory={directory}");
            Check(response.StatusCode == HttpStatusCode.NotFound, "Live OpenCode retained " + id + ": " + response.StatusCode + " " + await response.Content.ReadAsStringAsync());
        }
        using var control = await http.GetAsync($"session/{unrelated}?directory={directory}");
        Check(control.IsSuccessStatusCode && (await Read(services, task.Id)).StageExecutions.Single().OpenCodeChat is null,
            "Live cleanup removed the unrelated session or retained a dead link.");
        Console.WriteLine("PASS LIVE: the cleanup worker deleted a disposable completed task's real Stage/child/grandchild/review sessions, GET confirms 404; unrelated control remained 200 and SQLite chat link was cleared. No model invocation.");
    }
    finally
    {
        foreach (var id in created.AsEnumerable().Reverse()) await client.DeleteSessionTreeAsync(id, root, CancellationToken.None);
    }
    async Task<string> Create(string title, string? parentID)
    {
        var body = new Dictionary<string, string> { ["title"] = title };
        if (parentID is not null) body["parentID"] = parentID;
        using var response = await http.PostAsJsonAsync($"session?directory={directory}", body);
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = session.GetProperty("id").GetString()!; created.Add(id); return id;
    }
}

sealed class CleanupTransport : HttpMessageHandler
{
    public sealed record Session(string id, string directory, string? parentID, string title);
    public System.Collections.Concurrent.ConcurrentDictionary<string, Session> Sessions { get; } = new();
    public List<string> Deleted { get; } = [];
    public string? FailSession { get; set; }
    public void Add(string id, string directory, string? parent = null, string title = "A task Stage") => Sessions[id] = new(id, directory, parent, title);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
        var directory = query.TryGetValue("directory", out var directoryValue) ? directoryValue.ToString() : "";
        if (path == "/api/session/active") return Task.FromResult(Json(new { data = new { } }));
        if (path == "/api/session")
        {
            var search = query.TryGetValue("search", out var searchValue) ? searchValue.ToString() : "";
            var parent = query.TryGetValue("parentID", out var parentValue) ? parentValue.ToString() : "";
            var skip = query.ContainsKey("cursor") ? int.Parse(query["cursor"].ToString()) : 0;
            var rows = Sessions.Values.Where(item => item.title.Contains(search) && (parent.Length == 0 || item.parentID == parent)).ToArray();
            return Task.FromResult(Json(new { data = rows.Skip(skip).Take(100).Select(item => new
                { item.id, item.title, item.parentID, location = new { directory = item.directory } }),
                cursor = new { next = skip + 100 < rows.Length ? (skip + 100).ToString() : null } }));
        }
        if (path.StartsWith("/api/", StringComparison.Ordinal))
        {
            var nativeId = path.StartsWith("/api/experimental/", StringComparison.Ordinal) ? path.Split('/')[4] : path.Split('/')[3];
            if (!Sessions.TryGetValue(nativeId, out var native)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var info = new { native.id, native.title, native.parentID, location = new { directory = native.directory } };
            if (path.EndsWith("/export")) return Task.FromResult(Json(new { data = new { info, messages = Array.Empty<object>() } }));
            if (path.EndsWith("/log")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: {\"type\":\"session.created\"}\n\n") });
            if (path.EndsWith("/form") || path.EndsWith("/permission") || path.EndsWith("/inbox")) return Task.FromResult(Json(new { data = Array.Empty<object>() }));
            return Task.FromResult(Json(new { data = info }));
        }
        if (path == "/session")
        {
            var search = query["search"].ToString();
            var limit = int.Parse(query["limit"].ToString());
            return Task.FromResult(Json(Sessions.Values.Where(item => item.title.Contains(search)).Take(limit).ToArray()));
        }
        var id = path.Split('/')[2];
        if (!Sessions.TryGetValue(id, out var session)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        CheckDirectory(session.directory == directory);
        if (path.EndsWith("/children")) return Task.FromResult(Json(Sessions.Values.Where(item => item.parentID == id).ToArray()));
        if (request.Method == HttpMethod.Delete)
        {
            if (id == FailSession) return Task.FromResult(Json(false));
            Sessions.TryRemove(id, out _); Deleted.Add(id); return Task.FromResult(Json(true));
        }
        throw new InvalidOperationException("Unexpected cleanup fixture request " + request.Method + " " + path);
    }
    private static void CheckDirectory(bool valid) { if (!valid) throw new InvalidOperationException("Wrong execution directory."); }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
