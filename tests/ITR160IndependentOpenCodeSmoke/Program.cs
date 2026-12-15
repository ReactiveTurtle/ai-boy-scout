using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;
using Process = System.Diagnostics.Process;

var apiDll = Path.GetFullPath(args[0]);
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "itr160-independent", Guid.NewGuid().ToString("N")))).FullName;
var processes = new List<Process>();
try
{
    // Actual independent launcher + actual API processes, on isolated ports and databases.
    var serverPort = FreePort();
    var launcher = Start("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
        Path.GetFullPath("scripts/run-todograph-opencode-background.ps1"), "-Port", serverPort.ToString()],
        new() { ["LOCALAPPDATA"] = Path.Combine(root, "launcher-data"), ["OPENCODE_DB"] = Path.Combine(root, "server.db") });
    using var serverHttp = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{serverPort}"), Timeout = TimeSpan.FromSeconds(2) };
    await Until(async () =>
    {
        if (launcher.HasExited) throw new Exception("Independent launcher exited: " + await launcher.StandardError.ReadToEndAsync());
        try { return (await serverHttp.GetFromJsonAsync<JsonElement>("/global/health")).GetProperty("healthy").GetBoolean(); }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) { return false; }
    });
    var identityFile = Path.Combine(root, "launcher-data", "todo-graph-v2", "opencode-server.json");
    using var identity = await ReadIdentity(identityFile, launcher);
    using var independent = Process.GetProcessById(identity.RootElement.GetProperty("processId").GetInt32());
    processes.Add(independent);
    // A second launcher exercises migration/monitoring without replacing the already running server.
    var monitor = Start("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
        Path.GetFullPath("scripts/run-todograph-opencode-background.ps1"), "-Port", serverPort.ToString()],
        new() { ["LOCALAPPDATA"] = Path.Combine(root, "monitor-data") });
    var monitorIdentity = Path.Combine(root, "monitor-data", "todo-graph-v2", "opencode-server.json");
    using (var monitored = await ReadIdentity(monitorIdentity, monitor))
        Check(monitored.RootElement.GetProperty("processId").GetInt32() == independent.Id, "Migration replaced an existing healthy server.");
    Stop(monitor);
    var emptyDatabase = Path.Combine(root, "empty-api.db");
    for (var turn = 0; turn < 2; turn++)
    {
        var apiPort = FreePort();
        var api = StartApi(emptyDatabase, apiPort, serverPort);
        await ApiReady(api, apiPort);
        Stop(api);
        Check(!launcher.HasExited && !independent.HasExited, "API restart stopped the independent launcher/server.");
        Check((await serverHttp.GetFromJsonAsync<JsonElement>("/global/health")).GetProperty("healthy").GetBoolean(), "Server stopped responding after API restart.");
    }
    Console.WriteLine($"PASS: actual standalone launcher/migration preserved server PID {independent.Id} across two real API process lifetimes; its HTTP health stayed available.");
    Stop(independent); Stop(launcher);

    // The API must expose HTTP health even when its configured OpenCode endpoint is absent.
    var unavailablePort = FreePort();
    var offlineApiPort = FreePort();
    var offlineApi = StartApi(Path.Combine(root, "offline-api.db"), offlineApiPort, unavailablePort);
    await ApiReady(offlineApi, offlineApiPort);
    using (var tcp = new TcpClient())
    {
        try { await tcp.ConnectAsync(IPAddress.Loopback, unavailablePort); throw new Exception("API unexpectedly launched an OpenCode listener."); }
        catch (SocketException) { }
    }
    Stop(offlineApi);
    Console.WriteLine("PASS: actual API starts and serves /api/health without OpenCode; it does not create or own a dependency process.");

    // Real API workers/HTTP/SQLite: independent work finishes while the API is stopped.
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
    await using var workServer = builder.Build();
    var messages = new List<object>(); var gate = new object();
    string? workId = null;
    var workPosts = 0; var resultPosts = 0; var aborts = 0; var statuses = 0; var workCompleted = false;
    const string session = "ses_independent_restart";
    workServer.MapGet("/project", () => Results.Json(Array.Empty<object>()));
    workServer.MapGet("/permission", () => Results.Json(Array.Empty<object>()));
    workServer.MapGet("/question", () => Results.Json(Array.Empty<object>()));
    workServer.MapGet("/session/status", () =>
    {
        Interlocked.Increment(ref statuses);
        lock (gate) return Results.Json(workCompleted ? new Dictionary<string, object>() : new() { [session] = new { type = "busy" } });
    });
    workServer.MapGet("/session/{id}/message", () => { lock (gate) return Results.Json(messages.ToArray()); });
    workServer.MapPatch("/session/{id}", () => Results.Json(new { }));
    workServer.MapPost("/session/{id}/abort", () => { Interlocked.Increment(ref aborts); return Results.Json(true); });
    workServer.MapPost("/session/{id}/{action}", async (string action, HttpContext context) =>
    {
        using var body = await JsonDocument.ParseAsync(context.Request.Body);
        var id = body.RootElement.GetProperty("messageID").GetString()!;
        lock (gate)
        {
            Check(!messages.Any(message => JsonSerializer.SerializeToElement(message).GetProperty("info").GetProperty("id").GetString() == id), "A durable message was submitted twice.");
            messages.Add(User(id));
            if (action == "prompt_async")
            {
                if (id.EndsWith("_work")) { workId = id; Interlocked.Increment(ref workPosts); }
                else { Interlocked.Increment(ref resultPosts); messages.Add(Answer(id, JsonSerializer.Serialize(new ProcessStageResult(null, null, "Проверьте результат", "Completed during API downtime", null), new JsonSerializerOptions(JsonSerializerDefaults.Web)))); }
            }
        }
        return Results.Json(new { });
    });
    await workServer.StartAsync();
    var database = Path.Combine(root, "restart-api.db");
    var definition = Definition.Create("Independent execution", "Complete once"); definition.SetOpenCodeProfile("test/model", "Use actual work", null);
    var project = Project.Create("Restart fixture", root); var task = project.CreateTask("Continue across API downtime", []); task.StartProcess(definition);
    var initial = task.CurrentProcessRun!; var execution = initial.CurrentStageExecutionId!.Value;
    initial.SetOpenCodeChat(execution, session, "http://fixture/session/" + session);
    await using (var services = new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
        .AddTodoGraphApplication().AddTodoGraphInfrastructure(database).BuildServiceProvider())
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, initial, default);
    }
    var workerApiPort = FreePort(); var workPort = new Uri(workServer.Urls.Single()).Port;
    var first = StartApi(database, workerApiPort, workPort); await ApiReady(first, workerApiPort);
    await Until(() => Task.FromResult(workPosts == 1 && statuses > 0));
    Stop(first);
    lock (gate) { workCompleted = true; messages.Add(Answer(workId!, "The authorized work finished while the API was down.")); }
    Check(aborts == 0 && resultPosts == 0, "API shutdown aborted independent work or finalized while offline.");
    var second = StartApi(database, workerApiPort, workPort); await ApiReady(second, workerApiPort);
    using var caller = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{workerApiPort}"), Timeout = TimeSpan.FromSeconds(3) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";
    await Until(async () => (await caller.GetFromJsonAsync<JsonElement>(endpoint)).GetProperty("status").GetString() == "WaitingForUser");
    var restored = await caller.GetFromJsonAsync<JsonElement>(endpoint);
    Check(restored.GetProperty("id").GetGuid() == initial.Id && restored.GetProperty("currentStageExecutionId").GetGuid() == execution &&
        restored.GetProperty("stageExecutions").GetArrayLength() == 1 && restored.GetProperty("stageExecutions")[0].GetProperty("chatUrl").GetString() == "http://fixture/session/" + session &&
        restored.GetProperty("taskLog").EnumerateArray().Count(entry => entry.GetProperty("text").GetString() == "Completed during API downtime") == 1 &&
        workPosts == 1 && resultPosts == 1 && aborts == 0, "API reconciliation changed identities, duplicated work/result or aborted the session.");
    Stop(second);
    Console.WriteLine("PASS: actual API worker restart collected work completed during downtime in the original chat/execution, applied its result once, sent one work + one formatting prompt and no abort.");

    Process StartApi(string db, int port, int openCodePort) => Start("dotnet", [apiDll, "--contentRoot", root, "--urls", $"http://127.0.0.1:{port}"], new()
    { ["TODO_GRAPH_DB"] = db, ["OpenCode__Port"] = openCodePort.ToString(), ["OpenCode__RequestTimeoutSeconds"] = "1", ["Logging__LogLevel__Default"] = "Error" });

    Process Start(string file, string[] arguments, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var pair in environment) start.Environment[pair.Key] = pair.Value;
        var process = Process.Start(start)!; processes.Add(process);
        // Drain continuously; stderr remains available for early-exit diagnostics.
        _ = process.StandardOutput.ReadToEndAsync();
        return process;
    }
}
catch (Exception exception) { Console.Error.WriteLine("Independent-server probe failed: " + exception); throw; }
finally
{
    foreach (var process in processes.AsEnumerable().Reverse())
    {
        try
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(10000); }
        }
        catch (InvalidOperationException) { }
        process.Dispose();
    }
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true);
}

static void Stop(Process process) { if (!process.HasExited) { process.Kill(entireProcessTree: false); process.WaitForExit(10000); } }
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
static int FreePort() { using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port; }
static async Task Until(Func<Task<bool>> condition)
{
    var clock = Stopwatch.StartNew();
    while (!await condition()) { if (clock.Elapsed > TimeSpan.FromSeconds(35)) throw new TimeoutException("Independent-server fixture did not reach its expected state."); await Task.Delay(100); }
}
static async Task<JsonDocument> ReadIdentity(string path, Process launcher)
{
    JsonDocument? result = null;
    await Until(async () =>
    {
        if (launcher.HasExited) throw new Exception("Launcher exited before identity was recorded: " + await launcher.StandardError.ReadToEndAsync());
        try { result = JsonDocument.Parse(await File.ReadAllTextAsync(path)); return true; }
        catch (Exception exception) when (exception is IOException or JsonException) { return false; }
    });
    return result!;
}
static async Task ApiReady(Process process, int port)
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
    await Until(async () =>
    {
        if (process.HasExited) throw new Exception("API exited before readiness: " + await process.StandardError.ReadToEndAsync());
        try { return (await client.GetFromJsonAsync<JsonElement>($"http://127.0.0.1:{port}/api/health")).GetProperty("status").GetString() == "ok"; }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) { return false; }
    });
}
static object User(string id) => new { info = new { id, role = "user" }, parts = Array.Empty<object>() };
static object Answer(string parent, string text) => new { info = new { id = "answer_" + parent, role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text } } };
