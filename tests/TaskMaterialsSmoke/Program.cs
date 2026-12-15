using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Materials;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Process = TodoGraph.Domain.Processes.Process;
using SessionManagement;

var temp = Directory.CreateDirectory(Path.Combine(args[0], "materials-" + Guid.NewGuid().ToString("N"))).FullName;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
try
{
    if (args.Contains("--live-read")) { await LiveReadProbe.RunAsync(temp); return; }
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(temp, "test.db"));
    builder.Services.AddSessionManagement(Path.Combine(temp, "test.db"));
    var transport = new NativeTransport(temp);
    builder.Services.AddTaskMaterialsOpenCode().ConfigurePrimaryHttpMessageHandler(() => transport);
    var store = new MaterialSnapshotStore(Path.Combine(temp, "snapshots"));
    builder.Services.AddSingleton(store);
    builder.Services.AddScoped<TaskMaterialsReader>();
    builder.Services.AddScoped<TaskMaterialsService>();
    builder.Services.AddScoped<MaterialSnapshotCollector>();
    builder.Services.AddScoped<MaterialArchiveCoordinator>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton(new ArchivedSessionCleaner(new HttpClient(new DeleteTransport(transport)) { BaseAddress = new Uri("http://fixture/") }, Options.Create(new OpenCodeServerOptions())));
    await using var app = builder.Build();
    app.MapTaskMaterialsEndpoints();
    var process = Process.Create("Materials", "Original instructions");
    process.SetOpenCodeProfile("fixture/model", "Base", "high");
    var project = Project.Create("Материалы", temp);
    var task = project.CreateTask("Исходные требования", []);
    var empty = project.CreateTask("Без процесса", []);
    task.StartProcess(process);
    var old = task.CurrentProcessRun!;
    old.SetOpenCodeChat(old.CurrentStageExecutionId!.Value, "ses_old", "http://fixture/ses_old");
    task.CompleteCurrentProcessStage(new(null, null, null, "Done", null)
        { Artifacts = [new("Requirements.md", "# First edition\npassword=do-not-export")] });
    var firstArtifact = old.Artifacts.Single().Id;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync();
        Check(!db.Database.HasPendingModelChanges(), "Model snapshot differs from the runtime model.");
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, old, default);
        await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().AddAsync(old.Id, firstArtifact, "Historical comment", null, default);
        process.Blocks[0].UpdateStageInstructions(process.Blocks[0].Stages[0].Id, "Changed instructions");
        task.RestartProcess(process.CaptureSnapshot(), process.Blocks[0].Stages[0].Id, "Continue");
        await runs.ReplaceAsync(task.Id, old.Id, task.CurrentProcessRun!, default);
        var current = task.CurrentProcessRun!;
        current.SetOpenCodeChat(current.CurrentStageExecutionId!.Value, "ses_current", "http://fixture/ses_current");
        task.CompleteCurrentProcessStage(new(null, null, null, "Done again", null)
            { Artifacts = [new("Implementation.md", "# Current edition")] });
        await runs.SaveAsync(task.Id, current, default);
        var completedAt = (await db.ProcessRuns.AsNoTracking().SingleAsync(r => r.Id == current.Id)).CompletedAt;
        Check(completedAt is not null, "Completion time was not persisted.");
        await runs.SaveAsync(task.Id, current, default);
        Check((await db.ProcessRuns.AsNoTracking().SingleAsync(r => r.Id == current.Id)).CompletedAt == completedAt,
            "A later save moved the archival deadline.");
    }
    var runId = task.CurrentProcessRun!.Id;
    transport.Add("ses_old"); transport.Add("ses_current");
    transport.Add("ses_child", "ses_current"); transport.Add("ses_grandchild", "ses_child");
    transport.Add("ses_review", title: OpenCodeSessionClient.ReviewSessionTitlePrefix(task.Id) + "fixture");
    transport.Add("ses_foreign", title: "Unrelated manual chat");
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var url = $"/api/projects/{project.Id}/tasks/{task.Id}";
    var manifest = await Get(url + "/materials");
    Check(manifest["counts"]!["runs"]!.GetValue<int>() == 2 && manifest["counts"]!["sessions"]!.GetValue<int>() == 5,
        "Current/history or nested/review sessions are missing.");
    Check(!manifest.ToJsonString().Contains("Original instructions"), "Index includes document/prompt bodies.");
    var definitions = await GetArray(url + "/materials/definitions");
    Check(definitions.Any(n => n!["instructions"]!.GetValue<string>() == "Original instructions") &&
        definitions.Any(n => n!["instructions"]!.GetValue<string>() == "Changed instructions"), "Historical definitions were replaced.");
    Check((await Get(url + $"/materials/artifacts/{firstArtifact}"))["comments"]!.AsArray().Count == 1, "Historical comment missing.");
    var page = await Get(url + "/materials/sessions/ses_child/messages?pageSize=2");
    Check(page["data"]!.AsArray().Count == 2, "Live upstream page size not preserved.");
    Check(!transport.Requests.Any(p => p.Contains("/export")), "Live message page loaded a complete transcript.");
    var cursor = page["cursor"]!["next"]!.GetValue<string>();
    Check((await Get(url + "/materials/sessions/ses_child/messages?pageSize=2&cursor=" + cursor))["data"]![0]!["id"]!.GetValue<string>() == "msg_2", "Cursor changed message order.");
    Check((await caller.GetAsync(url + "/materials/sessions/ses_foreign/messages")).StatusCode == HttpStatusCode.NotFound, "Foreign chat leaked.");
    Check((await caller.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{task.Id}/materials")).StatusCode == HttpStatusCode.NotFound, "Cross-project read accepted.");
    Check((await Get($"/api/projects/{project.Id}/tasks/{empty.Id}/materials"))["counts"]!["runs"]!.GetValue<int>() == 0, "Unstarted task has invented runs.");
    Check((await caller.GetAsync("/api/settings/materials")).StatusCode == HttpStatusCode.NotFound, "Retired settings endpoint is still registered.");
    Check((await caller.PutAsJsonAsync("/api/settings/materials", new MaterialsSettings(0))).StatusCode == HttpStatusCode.NotFound, "Retired settings endpoint still accepts writes.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        Check(!await scope.ServiceProvider.GetRequiredService<MaterialArchiveCoordinator>().EnsureArchivedAsync(project.Id, task.Id, runId, default),
            "Cleanup ran before the default grace period.");
    }
    // Seed an existing archive policy in this owned fixture; no public settings writer remains.
    Directory.CreateDirectory(store.Root);
    await File.WriteAllTextAsync(Path.Combine(store.Root, "settings.json"), "{\"archiveAfterDays\":0}");
    Check((await new MaterialSnapshotStore(store.Root).SettingsAsync(default)).ArchiveAfterDays == 0, "Settings were not durable.");
    var queued = await caller.PostAsJsonAsync(url + "/material-snapshots", new MaterialSnapshotRequest("forensic"));
    Check(queued.StatusCode == HttpStatusCode.Accepted, "Snapshot was not queued asynchronously.");
    var job = (await queued.Content.ReadFromJsonAsync<MaterialSnapshot>(json))!;
    // Fresh worker/store instance resumes a persisted queue, without any model invocation.
    using var worker = new MaterialSnapshotWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), new MaterialSnapshotStore(store.Root),
        app.Services.GetRequiredService<ILogger<MaterialSnapshotWorker>>());
    await worker.ProcessPendingAsync(default);
    var snapshot = (await caller.GetFromJsonAsync<MaterialSnapshot>(url + "/material-snapshots/" + job.Id, json))!;
    Check(snapshot.Status == "complete", "Snapshot did not finish: " + JsonSerializer.Serialize(snapshot.Gaps));
    Check(await store.VerifyAsync(snapshot, default), "Snapshot hash verification failed.");
    var savedPage = await Get(url + $"/materials/sessions/ses_child/messages?snapshotId={snapshot.Id}&pageSize=100");
    Check(savedPage["items"]!.AsArray().Count == 100 && savedPage["nextCursor"] is not null, "Saved transcript was truncated or unpaged.");
    var archive = await caller.GetByteArrayAsync(url + $"/material-snapshots/{snapshot.Id}/download");
    using (var zip = new ZipArchive(new MemoryStream(archive)))
    {
        Check(zip.GetEntry("manifest.json") is not null && zip.GetEntry("sessions/ses_grandchild/transcript.json") is not null, "ZIP omitted manifests/descendants.");
        using var content = new StreamReader(zip.GetEntry("todograph.json")!.Open());
        Check(!(await content.ReadToEndAsync()).Contains("do-not-export"), "Secret assignment leaked.");
    }
    Check((await caller.GetAsync($"/api/projects/{project.Id}/tasks/{empty.Id}/material-snapshots/{snapshot.Id}")).StatusCode == HttpStatusCode.NotFound, "Foreign snapshot leaked.");
    // Failed capture is visible and cannot enable cleanup.
    transport.Fail = true;
    var unavailable = await Get(url + "/materials");
    Check(unavailable["gaps"]!.AsArray().Any(g => g!["status"]!.GetValue<string>() == "unavailable"), "Outage was misrepresented as empty data.");
    var automatic = await PrimeAutomatic();
    await worker.ProcessPendingAsync(default);
    Check((await store.GetAsync(project.Id, task.Id, automatic.Id, default))!.Status == "partial", "Outage was marked complete.");
    await using (var scope = app.Services.CreateAsyncScope())
        Check(!await scope.ServiceProvider.GetRequiredService<MaterialArchiveCoordinator>().EnsureArchivedAsync(project.Id, task.Id, runId, default), "Partial archive enabled cleanup.");
    transport.Fail = false;
    // Delete only our failed fixture snapshot, then let automatic background capture retry.
    await store.DeleteAsync(project.Id, task.Id, automatic.Id, default);
    using var cleaner = new OpenCodeSessionCleanupWorker(app.Services.GetRequiredService<IServiceScopeFactory>(),
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeSessionCleanupWorker>>());
    await worker.StartAsync(default);
    await cleaner.StartAsync(default);
    try
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (transport.Sessions.Count != 1) await Task.Delay(100, deadline.Token);
    }
    finally { await cleaner.StopAsync(default); await worker.StopAsync(default); }
    Check(transport.Sessions.Keys.SequenceEqual(new[] { "ses_foreign" }), "Cleanup lost unrelated chats or retained archived IDs.");
    Check(transport.Deleted.IndexOf("ses_grandchild") < transport.Deleted.IndexOf("ses_child"), "Parent was deleted before captured child.");
    transport.Fail = true;
    var archivedCatalog = await Get(url + "/materials/sessions");
    Check(archivedCatalog["sessions"]!.AsArray().Any(s => s!["status"]!.GetValue<string>() == "archived" && s["snapshotId"] is not null),
        "Catalog hid archived sessions after live cleanup.");
    Check((await Get(url + $"/materials/sessions/ses_child/messages?snapshotId={snapshot.Id}&pageSize=2"))["items"]!.AsArray().Count == 2,
        "Archived transcript depends on live OpenCode.");
    Check(transport.Mutations == 5, "Collection invoked a mutating native operation.");
    // Corruption must not be silently delivered.
    var file = snapshot.Files.First(f => f.Path.EndsWith("transcript.json"));
    await File.AppendAllTextAsync(Path.Combine(store.DirectoryFor(project.Id, task.Id, snapshot.Id), file.Path), "corrupt");
    Check(!await store.VerifyAsync(snapshot, default), "Corrupt archive passed integrity verification.");
    Console.WriteLine("PASS: HTTP/SQLite current+history, historical definitions/comments, ownership, native pagination/descendants, durable settings/completion, persistent background queue, forensic ZIP/hashes/redaction, outage/partial protection, deadline-gated cleanup and offline archive reads.");
    if (args.Contains("--serve"))
    {
        Console.WriteLine("MATERIALS_FIXTURE_URL=" + app.Urls.Single());
        Console.WriteLine("MATERIALS_FIXTURE_TASK=" + url);
        await app.WaitForShutdownAsync();
    }
    await app.StopAsync();

    async Task<MaterialSnapshot> PrimeAutomatic()
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MaterialArchiveCoordinator>().EnsureArchivedAsync(project.Id, task.Id, runId, default);
        return (await store.ListAsync(project.Id, task.Id, default)).Last(s => s.Automatic);
    }
    async Task<JsonObject> Get(string path) => JsonNode.Parse(await caller.GetStringAsync(path))!.AsObject();
    async Task<JsonArray> GetArray(string path) => JsonNode.Parse(await caller.GetStringAsync(path))!.AsArray();
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(temp, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class NativeTransport(string directory) : HttpMessageHandler
{
    public Dictionary<string, JsonObject> Sessions { get; } = new(StringComparer.Ordinal);
    public List<string> Requests { get; } = [];
    public List<string> Deleted { get; } = [];
    public bool Fail { get; set; }
    public int Mutations { get; set; }
    public void Add(string id, string? parent = null, string title = "Stage") => Sessions[id] = new JsonObject
    {
        ["id"] = id, ["parentID"] = parent, ["title"] = title, ["location"] = new JsonObject { ["directory"] = directory },
        ["time"] = new JsonObject { ["created"] = 1, ["updated"] = 2 },
        ["model"] = new JsonObject { ["providerID"] = "fixture", ["id"] = "model", ["variant"] = "high" },
    };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Collector attempted mutation.");
        var path = request.RequestUri!.AbsolutePath;
        Requests.Add(request.RequestUri.PathAndQuery);
        if (Fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        if (path == "/api/session/active") return Json(new JsonObject { ["data"] = new JsonObject() });
        if (path == "/api/session")
        {
            IEnumerable<JsonObject> items = Sessions.Values;
            if (query.TryGetValue("parentID", out var parent)) items = items.Where(s => s["parentID"]?.GetValue<string>() == parent);
            if (query.TryGetValue("search", out var search)) items = items.Where(s => s["title"]!.GetValue<string>().Contains(search.ToString()));
            var start = query.ContainsKey("cursor") ? int.Parse(query["cursor"].ToString()) : 0;
            if (query.ContainsKey("cursor") && query.ContainsKey("order")) throw new InvalidOperationException("Order combined with cursor.");
            var all = items.ToArray();
            return Json(new { data = all.Skip(start).Take(1).ToArray(), cursor = new { next = start + 1 < all.Length ? (start + 1).ToString() : null } });
        }
        var parts = path.Split('/');
        var id = path.StartsWith("/api/experimental/") ? parts[4] : parts[3];
        if (!Sessions.TryGetValue(id, out var session)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        var messages = Enumerable.Range(0, 105).Select(i => new { id = "msg_" + i, type = "user", text = "Message " + i,
            time = new { created = i + 1 } }).ToArray();
        if (path.EndsWith("/export")) return Json(new { data = new { info = session, messages } });
        if (path.EndsWith("/log")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("id: 1\ndata: {\"type\":\"session.created\",\"seq\":1}\n\n", Encoding.UTF8, "text/event-stream") });
        if (path.EndsWith("/message"))
        {
            var start = query.ContainsKey("cursor") ? int.Parse(query["cursor"].ToString()) : 0;
            var limit = int.Parse(query["limit"].ToString());
            return Json(new { data = messages.Skip(start).Take(limit).ToArray(), cursor = new { next = start + limit < 105 ? (start + limit).ToString() : null } });
        }
        if (path.EndsWith("/form") || path.EndsWith("/permission") || path.EndsWith("/inbox")) return Json(new { data = Array.Empty<object>() });
        return Json(new { data = session });
    }
    private static Task<HttpResponseMessage> Json(object value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") });
}
sealed class DeleteTransport(NativeTransport source) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Delete) throw new InvalidOperationException("Unexpected mutation.");
        var id = request.RequestUri!.AbsolutePath.Split('/')[2];
        source.Mutations++;
        source.Sessions.Remove(id); source.Deleted.Add(id);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(true) });
    }
}
