using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
if (args.FirstOrDefault() == "--di-host")
{
    var builder = WebApplication.CreateBuilder(Array.Empty<string>());
    builder.WebHost.UseUrls("http://127.0.0.1:" + int.Parse(args[1]));
    builder.Host.UseDefaultServiceProvider(options => { options.ValidateOnBuild = true; options.ValidateScopes = true; });
    if (args[2] == "fixed") builder.Services.AddSingleton(_ => new StartupFlagValidator(true));
    else builder.Services.AddTransient<StartupFlagValidator>();
    await using var host = builder.Build();
    host.MapGet("/startup-probe", (StartupFlagValidator validator) => Results.Json(new
    {
        validator.RequireBaseRates, worktree = Environment.CurrentDirectory, taskId = Environment.GetEnvironmentVariable("TODOGRAPH_TASK_ID"),
    }));
    await host.RunAsync();
    return;
}
if (args.FirstOrDefault() == "--listener")
{
    var listener = new TcpListener(IPAddress.Loopback, int.Parse(args[1]));
    listener.Start();
    while (true)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
        var body = Encoding.UTF8.GetBytes(Environment.CurrentDirectory + "|" + Environment.GetEnvironmentVariable("TODOGRAPH_TASK_ID"));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(body);
    }
}

var projectId = Guid.NewGuid(); var taskId = Guid.NewGuid();
foreach (var (binding, expected) in new[]
{
    ("http://127.0.0.1:12345", "http://127.0.0.1:12345"), ("http://[::1]:12345", "http://[::1]:12345"),
    ("http://0.0.0.0:12345", "http://127.0.0.1:12345"), ("http://[::]:12345", "http://[::1]:12345"),
    ("http://*:12345", "http://127.0.0.1:12345"), ("http://+:12345", "http://127.0.0.1:12345"),
})
{
    using var server = new AddressServer(binding);
    Check(TaskApplicationAgentAccess.Describe(server, projectId, taskId).Contains(expected + $"/api/projects/{projectId}/tasks/{taskId}/application"), "Wrong loopback binding: " + binding);
}
Check(TaskApplicationAgentAccess.Describe(null, projectId, taskId).Contains("do not guess an address"), "Missing host must not invent a URL.");
using (var remote = new AddressServer("http://example.org:12345"))
    Check(!TaskApplicationAgentAccess.Describe(remote, projectId, taskId).Contains("Invoke-RestMethod"), "Remote addresses must not be sent to agents.");

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "agent-application-launch", Guid.NewGuid().ToString("N")))).FullName;
try { await Exercise(root); await ScriptLockPreflightChecks.RunAsync(root); }
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static async Task Exercise(string root)
{
    var worktree = Directory.CreateDirectory(Path.Combine(root, "task worktree")).FullName;
    var project = Project.Create("Agent launch fixture", root);
    var task = project.CreateTask("Test saved profile", []); task.SetWorktree(worktree, "fixture/task");
    var noWorktree = project.CreateTask("No worktree", []);
    var mainCheckout = project.CreateTask("Main checkout must not be launched", []);
    mainCheckout.SetWorktree(root, "main");
    var archived = project.CreateTask("Archived task", []);
    archived.SetWorktree(worktree, "fixture/archive");
    archived.Archive();
    var definition = TodoGraph.Domain.Processes.Process.Create("Launch fixture", "Test the application using its saved profile.");
    definition.SetOpenCodeProfile("fixture/model", "Use agreed tests only", null);
    task.StartProcess(definition);
    var run = task.CurrentProcessRun!;
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_launch_access", "http://localhost/session/fixture");
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.ClearProviders(); builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton(new ApplicationProfileStore(Path.Combine(root, "legacy")));
    builder.Services.AddSingleton<TaskApplicationRuntime>();
    builder.Services.AddSingleton<ProjectApplicationHandles>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<TaskApplicationRuntime>());
    await using var app = builder.Build(); app.MapApplicationEndpoints();
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
    }
    using var transport = new AgentTransport(); using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(default);
    try
    {
        try { await transport.FirstPrompt.Task.WaitAsync(TimeSpan.FromMilliseconds(700)); throw new Exception("Worker submitted before HTTP binding."); }
        catch (TimeoutException) { }
        await app.StartAsync();
        await WaitFor(ProcessRunStatus.WaitingForUser);
        var prompt = transport.WorkPrompts.Single();
        var statusCommand = Command(prompt, "Status"); var startCommand = Command(prompt, "Start");
        var projectCommand = Command(prompt, "Project"); var stopCommand = Command(prompt, "Stop");
        var url = new Uri(app.Urls.Single(), UriKind.Absolute).AbsoluteUri.TrimEnd('/') + $"/api/projects/{project.Id}/tasks/{task.Id}/application";
        Check(statusCommand == $"Invoke-RestMethod -Method Get -Uri '{url}'" && startCommand == $"Invoke-RestMethod -Method Post -Uri '{url}/start'", "Agent did not receive exact actual task URLs.");
        Check(prompt.Contains("Do not invent startup commands") && prompt.Contains("NOT HTTP readiness") && prompt.Contains("not an instruction to start now"), "Safety/readiness rules missing.");
        using var http = new HttpClient();
        var projectUrl = new Uri(new Uri(url), $"/api/projects/{project.Id}/application").AbsoluteUri;
        Check(projectCommand == $"Invoke-RestMethod -Method Get -Uri '{projectUrl}'" && stopCommand == $"Invoke-RestMethod -Method Post -Uri '{url}/stop'",
            "Agent did not receive project discovery and task-scoped stop requests.");
        var discovery = (await http.GetFromJsonAsync<ProjectApplicationInfo>(projectUrl))!;
        Check(discovery.ProjectId == project.Id && discovery.Profile.Services.Length == 0 && discovery.LaunchHandle is null &&
            discovery.Instructions.Contains("not an instruction to start now") && discovery.Tasks.Count(item => item.WorktreePath is null) == 2,
            "Read-only discovery lost identity, missing profile, no-worktree/main safety or authorization rules.");
        Check(discovery.Tasks.Single(item => item.TaskId == archived.Id).IsArchived, "Discovery hid the archived task restriction.");
        using (var unknown = await http.GetAsync(projectUrl.Replace(project.Id.ToString(), Guid.NewGuid().ToString())))
            Check(unknown.StatusCode == HttpStatusCode.NotFound, "Unknown project did not return 404.");
        using (var foreign = new HttpRequestMessage(HttpMethod.Get, projectUrl))
        {
            foreign.Headers.Add("Origin", "https://example.org");
            using var rejected = await http.SendAsync(foreign);
            Check(rejected.StatusCode == HttpStatusCode.Forbidden, "Discovery bypassed the local API origin restriction.");
        }
        var missing = await PowerShellStatus(statusCommand);
        Check(!missing.CanStart && missing.StartDisabledReason!.Contains("скрипты"), "Missing profile blocker not returned through supplied request.");
        using (var response = await http.PostAsync(url + "/start", null)) Check(response.StatusCode == HttpStatusCode.Conflict, "Missing profile allowed launch.");
        var port = FreePort();
        var profile = new ApplicationProfile([new("Fixture listener", ".", $"& dotnet '{typeof(AgentTransport).Assembly.Location.Replace("'", "''")}' --listener {port}", [port])]);
        app.Services.GetRequiredService<TaskApplicationRuntime>().SaveProfile(project, profile);
        discovery = (await http.GetFromJsonAsync<ProjectApplicationInfo>(projectUrl))!;
        var access = discovery.Tasks.Single(item => item.TaskId == task.Id);
        string Absolute(string relative) => new Uri(new Uri(projectUrl), relative).AbsoluteUri;
        Check(access.WorktreePath == worktree && Absolute(access.StatusUrl) == url &&
            startCommand == $"Invoke-RestMethod -Method Post -Uri '{Absolute(access.StartUrl)}'" &&
            stopCommand == $"Invoke-RestMethod -Method Post -Uri '{Absolute(access.StopUrl)}'" &&
            discovery.Profile.Services.Single().ScriptPath!.StartsWith(".todograph/launch/versions/", StringComparison.Ordinal) &&
            (await http.GetFromJsonAsync<ApplicationProfile>(Absolute(discovery.ProfileUrl)))!.Version == discovery.Profile.Version,
            "Project discovery does not link the actual reusable saved scripts and current task worktree endpoints.");
        var noWorktreeUrl = url.Replace(task.Id.ToString(), noWorktree.Id.ToString());
        using (var response = await http.PostAsync(noWorktreeUrl + "/start", null)) Check(response.StatusCode == HttpStatusCode.Conflict, "Missing worktree allowed launch.");
        var blocker = new TcpListener(IPAddress.Loopback, port); blocker.Start();
        try
        {
            var occupied = await PowerShellStatus(statusCommand);
            Check(!occupied.CanStart && occupied.Services[0].Ports[0].State == "Occupied", "Occupied port blocker not visible.");
            using var response = await http.PostAsync(url + "/start", null);
            Check(response.StatusCode == HttpStatusCode.Conflict && blocker.Server.IsBound, "Launch displaced an existing listener.");
        }
        finally { blocker.Stop(); }
        await PowerShellStatus($"Invoke-RestMethod -Method Post -Uri '{Absolute(access.StartUrl)}'");
        var running = await Until(async () => (await http.GetFromJsonAsync<TaskApplicationStatus>(Absolute(access.StatusUrl)))!, status => status.Services[0].State == "Running");
        Check(running.WorktreePath == worktree && running.TaskId == task.Id && running.Services[0].Ports[0].State == "Owned", "Wrong worktree/task or missing owned listener.");
        Check(await http.GetStringAsync($"http://127.0.0.1:{port}") == worktree + "|" + task.Id, "Actual HTTP application runs outside task worktree/identity.");
        var repeated = await PowerShellStatus(startCommand);
        Check(repeated.Services[0].Pid == running.Services[0].Pid, "Repeated supplied command duplicated the application.");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var current = (await runs.GetForProjectTaskAsync(task.Id, default))!;
            task.RestoreProcessRun(current); task.SubmitProcessUserResponse("Continue the same agreed tests");
            await runs.SaveAsync(task.Id, current, default);
        }
        await WaitFor(ProcessRunStatus.Completed);
        Check(transport.WorkPrompts.Count == 2 && Command(transport.WorkPrompts[1], "Start") == startCommand && Command(transport.WorkPrompts[1], "Status") == statusCommand &&
            Command(transport.WorkPrompts[1], "Project") == projectCommand && Command(transport.WorkPrompts[1], "Stop") == stopCommand,
            "Same-chat continuation lost or changed launch requests.");
        using (var response = await http.PostAsync(Absolute(access.StopUrl), null)) response.EnsureSuccessStatusCode();
        await Until(async () => (await http.GetFromJsonAsync<TaskApplicationStatus>(url))!, status => !status.CanStop && status.Services[0].Ports[0].State == "Free");
        app.Services.GetRequiredService<TaskApplicationRuntime>().SaveProfile(project,
            new ApplicationProfile([new("Failed fixture", ".", "throw 'fixture startup failed'", [port])]));
        await PowerShellStatus(startCommand);
        var failed = await Until(async () => (await http.GetFromJsonAsync<TaskApplicationStatus>(url))!, status =>
            status.Services[0].State == "Failed" && status.Services[0].Output.Any(line => line.Contains("fixture startup failed")));
        Check(failed.Services[0].ExitCode is not (null or 0) && failed.Services[0].Ports[0].State == "Free",
            "Script failure is not observable in status.");
        var hostDll = typeof(AgentTransport).Assembly.Location.Replace("'", "''");
        app.Services.GetRequiredService<TaskApplicationRuntime>().SaveProfile(project,
            new ApplicationProfile([new("Actual DI host", ".", $"& dotnet '{hostDll}' --di-host {port} missing", [port])]));
        await PowerShellStatus(startCommand);
        var diFailure = await Until(async () => (await http.GetFromJsonAsync<TaskApplicationStatus>(url))!, status =>
            status.Services[0].State == "Failed" && status.Services[0].Output.Any(line => line.Contains("System.Boolean", StringComparison.Ordinal)));
        Check(diFailure.Services[0].ExitCode is not (null or 0) && diFailure.Services[0].Ports[0].State == "Free",
            "A real host DI failure was reported as ready/owned.");
        app.Services.GetRequiredService<TaskApplicationRuntime>().SaveProfile(project,
            new ApplicationProfile([new("Actual DI host", ".", $"& dotnet '{hostDll}' --di-host {port} fixed", [port])]));
        await PowerShellStatus(startCommand);
        var readyHost = await Until(async () => (await http.GetFromJsonAsync<TaskApplicationStatus>(url))!, status =>
            status.Services[0].State == "Running" && status.Services[0].Ports[0].State == "Owned");
        using var probe = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/startup-probe"));
        Check(probe.RootElement.GetProperty("requireBaseRates").GetBoolean() && probe.RootElement.GetProperty("worktree").GetString() == worktree &&
            probe.RootElement.GetProperty("taskId").GetString() == task.Id.ToString(), "Actual DI host HTTP response does not prove this worktree/task identity.");
        Check((await PowerShellStatus(startCommand)).Services[0].Pid == readyHost.Services[0].Pid, "Reusing the ready DI host changed PID.");
        using (var response = await http.PostAsync(url + "/stop", null)) response.EnsureSuccessStatusCode();
        await Until(async () => (await http.GetFromJsonAsync<TaskApplicationStatus>(url))!, status => !status.CanStop && status.Services[0].Ports[0].State == "Free");
        Console.WriteLine("PASS: real out-of-process ASP.NET host fails on unresolved bool DI, exposes failed startup/output before any browser work; explicit factory fix starts the same task worktree, real HTTP validates identity/DI, ready PID is reused, stop releases its port. Fixture only, not ServiceManagement.");
        Console.WriteLine("PASS: project discovery links saved scripts, worktree-bound status/start/stop; actual discovered URLs launch the fixture and stop its process; initial/resumed agent prompts preserve all URLs; missing/main/archived worktrees, unknown project and foreign Origin checked.");
        Console.WriteLine("PASS: initial/resumed worker prompts contain actual task-bound HTTP requests; exact PowerShell commands launch the saved script; real HTTP proves worktree/task identity; repeated start reuses PID; missing profile/worktree and occupied port block safely; script failure exposes exit/output; stop releases listener; IPv4/IPv6/wildcard bindings and missing address checked. No live LLM or browser used.");
    }
    finally { await worker.StopAsync(default); await app.StopAsync(); }

    async Task<ProcessRun> WaitFor(ProcessRunStatus expected) => await Until(async () =>
    {
        await using var scope = app.Services.CreateAsyncScope();
        var current = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
        Check(current.Status != ProcessRunStatus.Blocked, "Fixture stage blocked: " + current.Error);
        return current;
    }, value => value.Status == expected);
}

static string Command(string prompt, string name) => Regex.Match(prompt, $@"(?m)^{name}: (Invoke-RestMethod[^\r\n]+)").Groups[1].Value;
static async Task<TaskApplicationStatus> PowerShellStatus(string command)
{
    var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); " + command + " | ConvertTo-Json -Depth 20 -Compress" }) start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    try { await process.WaitForExitAsync(timeout.Token); }
    finally { if (!process.HasExited) process.Kill(true); }
    Check(process.ExitCode == 0, "Supplied PowerShell request failed: " + await error);
    return JsonSerializer.Deserialize<TaskApplicationStatus>(await output, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}
static async Task<T> Until<T>(Func<Task<T>> read, Func<T, bool> predicate)
{
    var watch = Stopwatch.StartNew();
    while (true) { var value = await read(); if (predicate(value)) return value; if (watch.Elapsed > TimeSpan.FromSeconds(30)) throw new Exception("Timed out: " + JsonSerializer.Serialize(value)); await Task.Delay(100); }
}
static int FreePort() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class AgentTransport : HttpMessageHandler
{
    private readonly List<object> messages = [];
    public List<string> WorkPrompts { get; } = [];
    public TaskCompletionSource FirstPrompt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status" || request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Json(messages.ToArray());
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var id = body.RootElement.GetProperty("messageID").GetString()!;
            var text = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
            messages.Add(new { info = new { id, role = "user" }, parts = Array.Empty<object>() });
            if (path.EndsWith("/prompt_async"))
            {
                if (!id.EndsWith("_work")) throw new Exception("Unexpected formatting turn");
                WorkPrompts.Add(text); FirstPrompt.TrySetResult();
                var answer = JsonSerializer.Serialize(new { title = (string?)null, description = (string?)null,
                    userPrompt = WorkPrompts.Count == 1 ? "Continue fixture?" : null, conclusion = "Fixture outcome", repeatReason = (string?)null,
                    taskNumber = (string?)null, parentBranch = (string?)null, artifacts = Array.Empty<object>() });
                messages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = answer } } });
            }
            return Json(new { });
        }
        throw new Exception($"Unexpected OpenCode operation: {request.Method} {path}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}

sealed class AddressServer : IServer
{
    public IFeatureCollection Features { get; } = new FeatureCollection();
    public AddressServer(string address) { var addresses = new ServerAddressesFeature(); addresses.Addresses.Add(address); Features.Set<IServerAddressesFeature>(addresses); }
    public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken token) where TContext : notnull => Task.CompletedTask;
    public Task StopAsync(CancellationToken token) => Task.CompletedTask;
    public void Dispose() { }
}

sealed class StartupFlagValidator(bool requireBaseRates)
{
    public bool RequireBaseRates { get; } = requireBaseRates;
}
