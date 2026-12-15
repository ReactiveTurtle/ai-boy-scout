using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Inbox;
using TodoGraph.Domain.Processes;
using Process = System.Diagnostics.Process;
using TodoGraph.Domain.Projects;

if (args.FirstOrDefault() == "--replay-script-lock")
{
    await LiveDialogue.ReplayLockAsync(args[1]);
    return;
}

if (args.FirstOrDefault() == "--listener")
{
    File.WriteAllText(args[2], Environment.CurrentDirectory);
    File.WriteAllText(args[2] + ".task", JsonSerializer.Serialize(new { taskId = Environment.GetEnvironmentVariable("TODOGRAPH_TASK_ID"),
        projectId = Environment.GetEnvironmentVariable("TODOGRAPH_PROJECT_ID"), title = Environment.GetEnvironmentVariable("TODOGRAPH_TASK_TITLE"),
        worktree = Environment.GetEnvironmentVariable("TODOGRAPH_TASK_WORKTREE") }));
    var listener = new TcpListener(IPAddress.Loopback, int.Parse(args[1]));
    listener.Start();
    Console.WriteLine($"Listening in {Environment.CurrentDirectory}");
    while (true)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        var body = Encoding.UTF8.GetBytes(Environment.CurrentDirectory);
        await connection.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
        await connection.GetStream().WriteAsync(body);
    }
}

if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
    throw new ArgumentException("Pass a scratch directory for runtime checks. Standalone generation modes were removed.");
var root = Path.Combine(args[0], "task-application-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var worktree = Directory.CreateDirectory(Path.Combine(root, "worktree with spaces")).FullName;
var otherWorktree = Directory.CreateDirectory(Path.Combine(root, "other task worktree")).FullName;
var profilesDirectory = Path.Combine(root, "profiles");
var project = Project.Create("Проверка запуска приложения", root);
var task = project.CreateTask("Задача с рабочей копией", []);
var definition = TodoGraph.Domain.Processes.Process.Create("Подготовка рабочей копии", "Create worktree");
definition.SetOpenCodeProfile("fixture/model", "Передай рабочую папку задачи.", null);
task.StartProcess(definition);
task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "Рабочая копия создана", null) { WorkingDirectory = worktree });
var other = project.CreateTask("Другой экземпляр", []);
other.SetWorktree(otherWorktree, "feature/other");
var noWorktree = project.CreateTask("Пока без рабочей копии", []);
var mainCheckout = project.CreateTask("Обсуждение на main", []);
mainCheckout.StartProcess(definition);
mainCheckout.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "Обсуждение на main", null) { WorkingDirectory = root });
var emptyProject = Project.Create("Проект без задач", Directory.CreateDirectory(Path.Combine(root, "empty-project")).FullName);
var compositionProject = Project.Create("Явный состав запуска", Directory.CreateDirectory(Path.Combine(root, "composition-project")).FullName);
compositionProject.CreateTask("Проверка без запуска приложения", []);
var repo = new FixtureProjects(project, emptyProject, compositionProject);
var authorTransport = new AuthorTransport(root, emptyProject.FullPath, compositionProject.FullPath);
using var authorHttp = new HttpClient(authorTransport);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Error);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddSingleton<IProjectRepository>(repo);
builder.Services.AddSingleton<IProcessRunRepository>(new FixtureRuns(project));
builder.Services.AddSingleton(new ApplicationProfileStore(profilesDirectory));
builder.Services.AddSingleton<TaskApplicationRuntime>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<TaskApplicationRuntime>());
builder.Services.AddSingleton<ProjectApplicationHandles>();
builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(authorHttp, Options.Create(new OpenCodeServerOptions())));
builder.Services.AddSingleton<OpenCodeInboxState>();
builder.Services.AddSingleton<IInboxReplyRepository, FixtureReplies>();
builder.Services.AddSingleton<OpenCodeInboxCoordinator>();
await using var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapApplicationEndpoints();
app.MapInboxEndpoints();
app.MapGet("/api/projects", () => new[] { ProjectDto.From(project) });
app.MapGet("/api/projects/{projectId:guid}/tasks", () => project.Tasks.Select(item => ProjectTaskDto.From(project.Id, item)).ToArray());
app.MapGet("/api/projects/{projectId:guid}/tasks/archived", () => Array.Empty<ProjectTaskDto>());
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", (Guid taskId) => ProjectTaskDto.From(project.Id, project.Tasks.Single(item => item.Id == taskId)));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run", (Guid taskId) =>
{
    var current = project.Tasks.Single(item => item.Id == taskId);
    return current.CurrentProcessRun is { } run ? Results.Ok(ProcessRunDto.From(taskId, current, run)) : Results.NotFound();
});
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-runs/{runId:guid}/artifact-comments", () => Array.Empty<object>());
app.MapGet("/api/processes", () => Array.Empty<object>());
app.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/model", name = "Fixture model", providerId = "fixture", variants = Array.Empty<string>() } });
app.MapGet("/fixture/preparation-counts", () => new { sessions = authorTransport.SessionCreates, prompts = authorTransport.Messages });
app.MapPost("/fixture/release-preparation", () => { authorTransport.HoldResults = false; return Results.Ok(); });
app.MapFallbackToFile("index.html");
await app.StartAsync();
var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
using var http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(15) };
var profileUrl = $"/api/projects/{project.Id}/application-profile";
string TaskUrl(ProjectTask item) => $"/api/projects/{project.Id}/tasks/{item.Id}/application";
var endpoint = TaskUrl(task);
var assembly = Assembly.GetExecutingAssembly().Location;
int FreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port;
}
void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
async Task<TaskApplicationStatus> Status(string? path = null) => (await http.GetFromJsonAsync<TaskApplicationStatus>(path ?? endpoint))!;
async Task<TaskApplicationStatus> Until(Func<TaskApplicationStatus, bool> predicate, string? path = null)
{
    var deadline = DateTime.UtcNow.AddSeconds(20);
    TaskApplicationStatus status;
    do { status = await Status(path); if (predicate(status)) return status; await Task.Delay(100); } while (DateTime.UtcNow < deadline);
    throw new Exception("Timed out: " + System.Text.Json.JsonSerializer.Serialize(status));
}
async Task Save(ApplicationProfile profile)
{
    var version = (await Status()).Profile.Version;
    using var response = profile.Services.Length == 0
        ? await http.DeleteAsync($"/api/projects/{project.Id}/application-handles/launch?expectedVersion=" + version)
        : await http.PutAsJsonAsync($"/api/projects/{project.Id}/application-handles/launch", new CreateApplicationHandleRequest(version, profile));
    Check(response.IsSuccessStatusCode, $"profile saved ({profile.Services.Length} services)" + (response.IsSuccessStatusCode ? "" : ": " + await response.Content.ReadAsStringAsync()));
}
async Task Post(string path, HttpStatusCode expected = HttpStatusCode.OK)
{
    using var response = await http.PostAsJsonAsync(path, new { });
    Check(response.StatusCode == expected, $"POST {path}: {response.StatusCode} (expected {expected})" + (response.StatusCode == expected ? "" : ": " + await response.Content.ReadAsStringAsync()));
}
async Task<ApplicationPortStopPlan> PreviewPortStop(string path)
{
    using var response = await http.PostAsJsonAsync(path + "/port-stop/preview", new { });
    Check(response.StatusCode == HttpStatusCode.OK, "port stop preview is read-only and available from the task");
    return (await response.Content.ReadFromJsonAsync<ApplicationPortStopPlan>())!;
}
async Task ConfirmPortStop(string path, Guid confirmationId, bool confirmed, HttpStatusCode expected)
{
    using var response = await http.PostAsJsonAsync(path + "/port-stop/confirm", new ConfirmApplicationPortStop(confirmationId, confirmed));
    Check(response.StatusCode == expected, $"port stop confirmation: {response.StatusCode}, expected {expected}" +
        (response.StatusCode == expected ? "" : ": " + await response.Content.ReadAsStringAsync()));
}
Process StartManualNode(string directory, string entry, int port, params string[] extra)
{
    var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
    start.ArgumentList.Add(entry); start.ArgumentList.Add(port.ToString());
    foreach (var argument in extra) start.ArgumentList.Add(argument);
    return Process.Start(start)!;
}
string Command(int port, string marker) => $"& dotnet '{assembly.Replace("'", "''")}' --listener {port} '{marker.Replace("'", "''")}'";
ApplicationProfile Profile(string command, params int[] ports) => new([new("API", ".", command, ports)]);

try
{
    Check(!(await Status()).CanStart, "missing profile prevents launch");
    var port = FreePort();
    var marker = Path.Combine(root, "cwd.txt");
    var profile = Profile(Command(port, marker), port);
    Directory.CreateDirectory(profilesDirectory);
    var legacyPath = Path.Combine(profilesDirectory, $"{project.Id:N}.json");
    var legacyContent = JsonSerializer.Serialize(profile, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    File.WriteAllText(legacyPath, legacyContent);
    Check((await Status()).Profile.Services[0].Command == profile.Services[0].Command, "legacy machine-local profile remains readable before project migration");
    await Save(profile);
    Check(File.Exists(Path.Combine(project.FullPath, ".todograph", "launch", "profile.json")) && File.ReadAllText(legacyPath) == legacyContent,
        "saving migrates scripts into the project and preserves the legacy source");
    Check(task.WorktreePath is null && (await Status()).WorktreePath == worktree, "instruction-only workingDirectory handoff is used without legacy task WorktreePath");
    Check(new ApplicationProfileStore(profilesDirectory).Read(project).Services[0].Ports[0] == port, "project profile survives store reconstruction");
    await Post(TaskUrl(noWorktree) + "/start", HttpStatusCode.Conflict);
    await Post(TaskUrl(mainCheckout) + "/start", HttpStatusCode.Conflict);
    Check((await Status(TaskUrl(mainCheckout))).WorktreePath is null, "main checkout handoff is not used as a task application directory");
    using (var response = await http.PutAsJsonAsync($"/api/projects/{project.Id}/application-handles/launch", new CreateApplicationHandleRequest((await Status()).Profile.Version, new ApplicationProfile([new("Bad", "../escape", "echo fail", [])]))))
        Check(response.StatusCode == HttpStatusCode.BadRequest, "outside-worktree directory rejected");
    using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint + "/start"))
    {
        request.Headers.Add("Origin", "https://example.org");
        using var response = await http.SendAsync(request);
        Check(response.StatusCode == HttpStatusCode.Forbidden, "foreign browser origin rejected");
    }
    using (var response = await http.PostAsync(endpoint + "/start", null))
        Check(response.StatusCode == HttpStatusCode.OK, "legacy start accepts a POST without a body");
    var running = await Until(state => state.Services[0].State == "Running");
    var service = running.Services[0];
    Check(service.ProcessIds.Contains(service.Ports[0].Owners[0].Pid), "listening port belongs to a process inside the service job");
    Check(File.ReadAllText(marker).Equals(worktree, StringComparison.OrdinalIgnoreCase), "command actually executes in task worktree with spaces");
    await Post(endpoint + "/start");
    Check((await Status()).Services[0].Pid == service.Pid, "repeated launch is idempotent");
    var otherStatus = await Status(TaskUrl(other));
    Check(otherStatus.Services[0].Ports[0].State == "Occupied" && !otherStatus.CanStart, "another task sees the owning PID and a port conflict");
    await Post(TaskUrl(other) + "/start", HttpStatusCode.Conflict);
    using (var response = await http.PutAsJsonAsync($"/api/projects/{project.Id}/application-handles/launch", new CreateApplicationHandleRequest((await Status()).Profile.Version, profile)))
        Check(response.StatusCode == HttpStatusCode.Conflict, "profile cannot change while a project instance runs");
    var managedPreview = await PreviewPortStop(TaskUrl(other));
    Check(managedPreview.Targets.Length == 1 && managedPreview.Targets[0].Kind == "Managed" && managedPreview.Targets[0].TaskId == task.Id &&
        managedPreview.Warning.Contains("прервутся"), "warning identifies the project service and affected other task");
    Check((await Status()).CanStop, "preview alone does not stop the owning task");
    await ConfirmPortStop(TaskUrl(other), managedPreview.ConfirmationId, false, HttpStatusCode.BadRequest);
    Check((await Status()).CanStop, "missing explicit confirmation preserves the owner");
    await ConfirmPortStop(endpoint, managedPreview.ConfirmationId, true, HttpStatusCode.Conflict);
    Check((await Status()).CanStop, "confirmation is bound to the task that requested the warning");
    managedPreview = await PreviewPortStop(TaskUrl(other));
    await ConfirmPortStop(TaskUrl(other), managedPreview.ConfirmationId, true, HttpStatusCode.OK);
    await Until(state => !state.CanStop && state.Services[0].Ports[0].State == "Free");
    Check(!(await Status(TaskUrl(other))).CanStop, "freeing ports does not automatically start the requesting task");
    await Post(endpoint + "/stop");
    await Until(state => !state.CanStop && state.Services[0].Ports[0].State == "Free");
    Check(service.ProcessIds.All(pid => !ProcessAlive(pid)), "stop terminates shell and child listener");

    // The launching shell exits while a child listener remains alive in its job.
    port = FreePort();
    var detached = $"Start-Process -FilePath dotnet -ArgumentList @('\"{assembly.Replace("'", "''")}\"', '--listener', '{port}', '\"{marker.Replace("'", "''")}\"') -NoNewWindow; exit 0";
    await Save(Profile(detached, port));
    await Post(endpoint + "/start");
    var descendant = await Until(state => state.Services[0].State == "Running" && state.Services[0].ExitCode == 0);
    Check(descendant.CanStop && descendant.Services[0].ProcessIds.Length > 0, "child survives shell exit and remains owned/stoppable");
    await Post(endpoint + "/stop");
    await Until(state => !state.CanStop && state.Services[0].Ports[0].State == "Free");

    using (var external = new TcpListener(IPAddress.IPv6Loopback, 0))
    {
        external.Start();
        var externalPort = ((IPEndPoint)external.LocalEndpoint).Port;
        await Save(Profile("Write-Output must-not-start", externalPort));
        var blocked = await Status();
        Check(!blocked.CanStart && blocked.Services[0].Ports[0].Owners.Any(owner => owner.Pid == Environment.ProcessId), "IPv6 external listener is detected with actual owning PID");
        await Post(endpoint + "/start", HttpStatusCode.Conflict);
        var preview = await PreviewPortStop(endpoint);
        Check(preview.Targets.Length == 0 && preview.Blocked.Any(item => item.Pid == Environment.ProcessId), "unverified external listener cannot be selected for termination");
        await ConfirmPortStop(endpoint, preview.ConfirmationId, true, HttpStatusCode.Conflict);
        Check(external.Server.IsBound, "conflict does not terminate an external listener");
    }

    // A manual Node process uses a relative entry point, so membership requires its actual working directory.
    var manualEntry = Path.Combine(worktree, "manual-application.cjs");
    File.WriteAllText(manualEntry, "require('node:net').createServer(s => s.end()).listen(Number(process.argv[2]), '127.0.0.1');");
    port = FreePort();
    await Save(Profile("Write-Output 'task launch variant'", port));
    using (var manual = StartManualNode(worktree, Path.GetFileName(manualEntry), port))
    {
        try
        {
            await Until(state => state.Services[0].Ports[0].Owners.Any(owner => owner.Pid == manual.Id));
            var preview = await PreviewPortStop(endpoint);
            Check(preview.Targets.Length == 1 && preview.Targets[0].Kind == "Manual" && preview.Targets[0].ProcessIds.Single() == manual.Id &&
                preview.Targets[0].ApplicationPath.Equals(manualEntry, StringComparison.OrdinalIgnoreCase), "manual relative Node entry is verified against the task worktree, not runtime name");
            Check(!manual.HasExited, "manual owner remains running until warning is confirmed");
            await ConfirmPortStop(endpoint, preview.ConfirmationId, false, HttpStatusCode.BadRequest);
            var script = ApplicationProfileStore.GetScriptPath(project, (await Status()).Profile.Services[0]);
            File.AppendAllText(script, "\n# changed after warning\n");
            await ConfirmPortStop(endpoint, preview.ConfirmationId, true, HttpStatusCode.Conflict);
            Check(!manual.HasExited, "changed project profile invalidates a destructive confirmation");
            preview = await PreviewPortStop(endpoint);
            await ConfirmPortStop(endpoint, preview.ConfirmationId, true, HttpStatusCode.OK);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await manual.WaitForExitAsync(deadline.Token);
            await Until(state => state.Services[0].Ports[0].State == "Free");
            await ConfirmPortStop(endpoint, preview.ConfirmationId, true, HttpStatusCode.Conflict);
        }
        finally { if (!manual.HasExited) manual.Kill(true); }
    }

    // A new owner of the same port must never be stopped by the previous owner's confirmation.
    port = FreePort();
    await Save(Profile("Write-Output 'task launch variant'", port));
    ApplicationPortStopPlan stalePreview;
    using (var firstOwner = StartManualNode(worktree, Path.GetFileName(manualEntry), port))
    {
        try
        {
            await Until(state => state.Services[0].Ports[0].Owners.Any(owner => owner.Pid == firstOwner.Id));
            stalePreview = await PreviewPortStop(endpoint);
        }
        finally { if (!firstOwner.HasExited) firstOwner.Kill(true); await firstOwner.WaitForExitAsync(); }
    }
    using (var replacement = StartManualNode(worktree, Path.GetFileName(manualEntry), port))
    {
        try
        {
            await Until(state => state.Services[0].Ports[0].Owners.Any(owner => owner.Pid == replacement.Id));
            await ConfirmPortStop(endpoint, stalePreview.ConfirmationId, true, HttpStatusCode.Conflict);
            Check(!replacement.HasExited, "a changed port owner invalidates the old confirmation before termination");
            var fresh = await PreviewPortStop(endpoint);
            await ConfirmPortStop(endpoint, fresh.ConfirmationId, true, HttpStatusCode.OK);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await replacement.WaitForExitAsync(deadline.Token);
        }
        finally { if (!replacement.HasExited) replacement.Kill(true); }
    }

    // A runtime from another directory with an arbitrary project-path argument is not this application.
    var foreignDirectory = Directory.CreateDirectory(Path.Combine(args[0], "foreign-app-" + Guid.NewGuid().ToString("N"))).FullName;
    File.Copy(manualEntry, Path.Combine(foreignDirectory, "foreign.cjs"));
    port = FreePort();
    await Save(Profile("Write-Output 'task launch variant'", port));
    using (var foreign = StartManualNode(foreignDirectory, "foreign.cjs", port, worktree))
    {
        try
        {
            await Until(state => state.Services[0].Ports[0].Owners.Any(owner => owner.Pid == foreign.Id));
            var preview = await PreviewPortStop(endpoint);
            Check(preview.Targets.Length == 0 && preview.Blocked.Any(item => item.Pid == foreign.Id), "same runtime name and an extra project argument do not authorize stopping another application");
            Check(!foreign.HasExited, "foreign application keeps running");
        }
        finally { if (!foreign.HasExited) foreign.Kill(true); await foreign.WaitForExitAsync(); }
    }

    var manualBin = Directory.CreateDirectory(Path.Combine(worktree, "manual-dotnet")).FullName;
    foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(assembly)!)) File.Copy(file, Path.Combine(manualBin, Path.GetFileName(file)), overwrite: true);
    foreach (var host in new[] { "dotnet", "apphost" })
    {
        port = FreePort();
        await Save(Profile("Write-Output 'task launch variant'", port));
        var executable = host == "dotnet" ? "dotnet" : Path.Combine(manualBin, "TaskApplicationSmoke.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = worktree };
        if (host == "dotnet") start.ArgumentList.Add("manual-dotnet/TaskApplicationSmoke.dll");
        foreach (var argument in new[] { "--listener", port.ToString(), marker }) start.ArgumentList.Add(argument);
        using var manual = Process.Start(start)!;
        try
        {
            await Until(state => state.Services[0].Ports[0].Owners.Any(owner => owner.Pid == manual.Id));
            var preview = await PreviewPortStop(endpoint);
            Check(preview.Targets.Length == 1 && preview.Targets[0].Kind == "Manual" && preview.Targets[0].ApplicationPath.StartsWith(manualBin, StringComparison.OrdinalIgnoreCase),
                $"manual {host} is verified by its project entry point");
            await ConfirmPortStop(endpoint, preview.ConfirmationId, true, HttpStatusCode.OK);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await manual.WaitForExitAsync(deadline.Token);
        }
        finally { if (!manual.HasExited) manual.Kill(true); }
    }

    port = FreePort();
    await Save(Profile("Write-Output 'task launch variant'", port));
    var foreignTask = emptyProject.CreateTask("Экземпляр другого проекта", []);
    var foreignWorktree = Directory.CreateDirectory(Path.Combine(emptyProject.FullPath, "task-worktree")).FullName;
    var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
    runtime.SaveProfile(emptyProject, Profile(Command(port, marker), port));
    runtime.Start(emptyProject, foreignTask, foreignWorktree);
    try
    {
        await Until(state => state.Services[0].Ports[0].State == "Occupied");
        var preview = await PreviewPortStop(endpoint);
        Check(preview.Targets.Length == 0 && preview.Blocked.Any(item => item.Reason.Contains("другого проекта")), "a known managed instance of another project cannot be stopped even under an overlapping directory");
    }
    finally { runtime.Stop(emptyProject, foreignTask, foreignWorktree); }

    await Save(Profile("[Console]::Error.WriteLine('fixture failed'); exit 7"));
    await Post(endpoint + "/start");
    var failed = await Until(state => state.Services[0].State == "Failed" && state.Services[0].Output.Any(line => line.Contains("fixture failed")));
    Check(failed.Services[0].ExitCode == 7 && !failed.CanStop, "command failure exposes actual exit code and captured output");

    port = FreePort();
    await Save(Profile("Start-Sleep -Seconds 60", port));
    await Post(endpoint + "/start");
    var waiting = await Until(state => state.Services[0].ProcessIds.Length > 0);
    Check(waiting.Services[0].State == "Starting" && waiting.Services[0].Ports[0].State == "Free", "live process without expected port is not presented as ready");
    await Post(endpoint + "/stop");
    await Until(state => !state.CanStop);

    var apiPort = FreePort();
    var uiPort = FreePort();
    var uiDirectory = Directory.CreateDirectory(Path.Combine(worktree, "ui")).FullName;
    var uiMarker = Path.Combine(root, "ui-cwd.txt");
    await Save(new ApplicationProfile([new("API", ".", Command(apiPort, marker), [apiPort]), new("UI", "ui", Command(uiPort, uiMarker), [uiPort])]));
    await Post(endpoint + "/start");
    var multiple = await Until(state => state.Services.Length == 2 && state.Services.All(item => item.State == "Running"));
    Check(multiple.Services.All(item => item.Ports[0].State == "Owned") && File.ReadAllText(uiMarker).Equals(uiDirectory, StringComparison.OrdinalIgnoreCase),
        "multiple services run in their configured relative directories and own their respective ports");
    await Post(endpoint + "/stop");
    await Until(state => !state.CanStop && state.Services.All(item => item.Ports.All(item => item.State == "Free")));

    await Save(Profile("Write-Output 'Обычное завершение'; exit 0"));
    await Post(endpoint + "/start");
    var completed = await Until(state => state.Services[0].State == "Exited" && state.Services[0].Output.Any(line => line.Contains("Обычное завершение")));
    Check(completed.Services[0].ExitCode == 0, "normal command completion and Russian output are displayed correctly");

    var selectionFile = Path.Combine(root, "manual-composition.json");
    var writeSelection = $"[IO.File]::WriteAllText('{selectionFile.Replace("'", "''")}', $env:TODOGRAPH_APPLICATION_COMPONENTS); Start-Sleep -Seconds 60";
    var manualProfile = new ApplicationProfile([new("Coordinator", ".", writeSelection, [])])
    {
        StartComponents = [new("ExtranetApi", []), new("ExtranetWeb", ["ExtranetApi"]), new("InternalApi", []), new("PublicApi", [])],
    };
    using (var response = await http.PostAsJsonAsync(endpoint + "/start", new StartTaskApplicationRequest(["ExtranetApi"])))
        Check(response.StatusCode == HttpStatusCode.BadRequest && !(await Status()).CanStop, "selection against a legacy profile cannot fall back to bundled launch");
    await Save(manualProfile);
    Check((await Status()).Profile.StartComponents?.Single(component => component.Name == "ExtranetWeb").Requires.SequenceEqual(["ExtranetApi"]) == true,
        "task status exposes component names and dependencies from the saved profile");
    using (var response = await http.PostAsync(endpoint + "/start", null))
        Check(response.StatusCode == HttpStatusCode.BadRequest, "manual start rejects a POST without a body");
    foreach (var (selection, message) in new (string[] Components, string Message)[]
    {
        ([], "хотя бы один"), (["nginx"], "неизвестный"), (["ExtranetApi", "extranetapi"], "только один раз"),
        (["ExtranetWeb", "PublicApi"], "дополнительно выберите: ExtranetApi"),
    })
    {
        using var response = await http.PostAsJsonAsync(endpoint + "/start", new StartTaskApplicationRequest(selection));
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Check(response.StatusCode == HttpStatusCode.BadRequest && error.GetProperty("error").GetString()!.Contains(message) &&
            !(await Status()).CanStop && !File.Exists(selectionFile), $"invalid selection rejected without starting coordinator: {message}");
    }
    async Task Select(string[] names, HttpStatusCode expected)
    {
        using var response = await http.PostAsJsonAsync(endpoint + "/start", new StartTaskApplicationRequest(names));
        Check(response.StatusCode == expected, $"start with [{string.Join(",", names)}] returns {expected}" +
            (response.StatusCode == expected ? "" : ": " + await response.Content.ReadAsStringAsync()));
    }
    await Select(["extranetweb", "ExtranetApi"], HttpStatusCode.OK);
    var manualStart = await Until(state => state.CanStop && File.Exists(selectionFile));
    Check(manualStart.SelectedComponents!.SequenceEqual(["ExtranetApi", "ExtranetWeb"]) &&
        JsonSerializer.Deserialize<string[]>(File.ReadAllText(selectionFile))!.SequenceEqual(manualStart.SelectedComponents),
        "exact canonical selection passed through the environment to one coordinator; no other API added");
    await Select(["ExtranetApi", "ExtranetWeb"], HttpStatusCode.OK);
    await Select(["ExtranetApi"], HttpStatusCode.Conflict);
    Check((await Status()).Services.Single().Pid == manualStart.Services.Single().Pid, "repeat or changed selection does not restart a live coordinator");
    await Post(endpoint + "/stop");
    await Until(state => !state.CanStop);

    // Coordinated preparation and its replacement UI are exercised by ProjectApplicationHandlesSmoke.
    // Keep this suite focused on the unchanged Windows runtime and process/port ownership protections.

    await Save(Profile(Command(FreePort(), marker)));
    await Post(endpoint + "/start");
    var shutdown = await Until(state => state.Services[0].ProcessIds.Length >= 2);
    await app.StopAsync();
    var until = DateTime.UtcNow.AddSeconds(10);
    while (shutdown.Services[0].ProcessIds.Any(ProcessAlive) && DateTime.UtcNow < until) await Task.Delay(100);
    Check(shutdown.Services[0].ProcessIds.All(pid => !ProcessAlive(pid)), "API shutdown closes job and terminates owned descendants");
    Check(new ApplicationProfileStore(profilesDirectory).Read(project).Services.Length == 1, "API shutdown preserves project scripts");
    Console.WriteLine($"Evidence: {root}");
}
finally { await app.StopAsync(); }

static bool ProcessAlive(int pid)
{
    try { using var process = Process.GetProcessById(pid); return !process.HasExited; } catch (ArgumentException) { return false; }
}

sealed class FixtureProjects(params Project[] projects) : IProjectRepository
{
    public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult(projects.SingleOrDefault(project => project.Id == id));
    public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<Project>>(projects);
    public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlyList<ProjectTask>?>(projects.SingleOrDefault(project => project.Id == id)?.Tasks.ToArray());
    public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<string>>(projects.Select(project => project.FullPath).ToArray());
    public Task AddAsync(Project value, CancellationToken token) => throw new NotSupportedException();
    public Task SaveChangesAsync(CancellationToken token) => Task.CompletedTask;
}

sealed class FixtureRuns(Project project) : IProcessRunRepository
{
    public Task<ProcessRun?> GetForProjectTaskAsync(Guid taskId, CancellationToken token) => Task.FromResult(project.Tasks.Single(item => item.Id == taskId).CurrentProcessRun);
    public Task<IReadOnlyList<ProcessRun>> ListSupersededAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public Task ReplaceAsync(Guid id, Guid expected, ProcessRun replacement, CancellationToken token) => throw new NotSupportedException();
    public Task ClearDeletedOpenCodeChatAsync(Guid runId, Guid executionId, string session, CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<OpenCodeSessionTaskLink>> ListCurrentStageSessionTaskLinksAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<OpenCodeSessionTaskLink>>([]);
    public Task<IReadOnlyList<ProcessInboxEntry>> ListInboxEntriesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ProcessInboxEntry>>([]);
    public Task<bool> ResumeBlockedStageForOpenCodeWaitAsync(Guid id, string session, CancellationToken token) => throw new NotSupportedException();
    public Task StartStageProcessingAsync(Guid id, Guid executionId, CancellationToken token) => throw new NotSupportedException();
    public Task SetOpenCodeWaitingAsync(Guid id, string session, bool waiting, CancellationToken token) => throw new NotSupportedException();
    public Task SaveAsync(Guid id, ProcessRun run, CancellationToken token) => throw new NotSupportedException();
    public Task SaveResumedAsync(Guid id, ProcessRun run, int expectedStopLogSequence, CancellationToken token) => throw new NotSupportedException();
}

sealed class FixtureReplies : IInboxReplyRepository
{
    private readonly Dictionary<InboxRequestIdentity, InboxRequestReply> replies = [];
    public Task RecordAsync(InboxRequestReply reply, CancellationToken token) { replies[reply.Request] = reply; return Task.CompletedTask; }
    public Task<InboxRequestReply?> FindAsync(InboxRequestIdentity request, CancellationToken token) => Task.FromResult(replies.GetValueOrDefault(request));
}

sealed class AuthorTransport(params string[] directories) : HttpMessageHandler
{
    private sealed class Session(string id, string title, string directory)
    {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public string Directory { get; } = directory;
        public Dictionary<string, (string Answer, bool Error)> Prompts { get; } = [];
    }
    private readonly Dictionary<string, Session> sessions = [];
    private readonly object gate = new();
    public ApplicationProfile Result { get; set; } = new([]);
    public string Mode { get; set; } = "success";
    public int Messages { get; private set; }
    public int SessionCreates { get; private set; }
    public bool HoldResults { get; set; }
    public bool FailReads { get; set; }
    public bool LoseSubmitReplyOnce { get; set; }
    public Action? BeforeResponse { get; set; }
    public List<string> PromptTexts { get; } = [];
    public bool AskNextQuestion { get; set; }
    public string? QuestionSessionId { get; set; }
    public string[][]? QuestionAnswers { get; private set; }
    public bool DeclaresScriptLock { get; set; } = true;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri ?? throw new Exception("Missing request URI");
        if (uri.Query.Length > 0 && !directories.Any(directory => uri.Query == "?directory=" + Uri.EscapeDataString(Path.GetFullPath(directory))))
            throw new Exception("Authoring must inspect the selected project's own directory");
        using var body = request.Content is null ? null : JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
        lock (gate)
        {
            if (request.Method == HttpMethod.Get)
            {
                if (FailReads) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                if (uri.AbsolutePath == "/project") return Json(Array.Empty<object>());
                if (uri.AbsolutePath == "/permission") return Json(Array.Empty<object>());
                if (uri.AbsolutePath == "/session") return Json(sessions.Values.Select(session => new { id = session.Id, title = session.Title }).ToArray());
                if (uri.AbsolutePath == "/session/status") return Json(sessions.Values.ToDictionary(session => session.Id,
                    session => new { type = HoldResults && session.Prompts.Count > 0 ? "busy" : "idle" }));
                if (uri.AbsolutePath == "/question") return Json(QuestionSessionId is { } pending ? new[]
                {
                    new OpenCodeQuestionRequest("que_launch_" + pending, pending,
                        [new("Какой UI запускать вместе с API из worktree?", "Выбор UI",
                            [new("ExtranetWeb", "Legacy UI для трёх API"), new("Reactor", "Новое приложение")])], null),
                } : []);
                var session = sessions[uri.AbsolutePath.Split('/')[2]];
                if (uri.AbsolutePath.Split('/').Length == 3) return Json(new { id = session.Id, title = session.Title, directory = session.Directory });
                var messages = new List<object>();
                foreach (var prompt in session.Prompts)
                {
                    messages.Add(new { info = new { id = prompt.Key, role = "user" }, parts = Array.Empty<object>() });
                    // An unrelated completed assistant answer must not finalize this operation.
                    messages.Add(new { info = new { id = "other_" + prompt.Key, role = "assistant", parentID = "unrelated", time = new { completed = 1 } }, parts = new[] { new { type = "text", text = "unrelated invalid result" } } });
                    messages.Add(new { info = new { id = "tool_" + prompt.Key, role = "assistant", parentID = prompt.Key, finish = "tool-calls", time = new { completed = 1 } }, parts = new[] { new { type = "text", text = "Still reading project files" } } });
                    if (!HoldResults && QuestionSessionId != session.Id)
                    {
                        object? error = prompt.Value.Error ? new { name = "ProviderError", data = new { message = "Fixture provider failure" } } : null;
                        messages.Add(new { info = new { id = "answer_" + prompt.Key, role = "assistant", parentID = prompt.Key, finish = "stop", time = new { completed = 2 }, error },
                            parts = new[] { new { type = "text", text = prompt.Value.Answer } } });
                    }
                }
                return Json(messages);
            }
            if (uri.AbsolutePath == "/session")
            {
                var permissions = body!.RootElement.GetProperty("permission").EnumerateArray().ToArray();
                if (permissions[0].GetProperty("permission").GetString() != "*" || permissions[0].GetProperty("action").GetString() != "deny" ||
                     !permissions.Any(permission => permission.GetProperty("permission").GetString() == "read" && permission.GetProperty("action").GetString() == "allow") ||
                     !permissions.Any(permission => permission.GetProperty("permission").GetString() == "question" && permission.GetProperty("action").GetString() == "allow"))
                    throw new Exception("Project inspection needs explicit read-only permissions");
                var id = "ses_launch_fixture_" + (++SessionCreates);
                sessions.Add(id, new Session(id, body.RootElement.GetProperty("title").GetString()!, Uri.UnescapeDataString(uri.Query["?directory=".Length..])));
                return Json(new { id });
            }
            if (uri.AbsolutePath.StartsWith("/question/"))
            {
                if (uri.AbsolutePath != "/question/que_launch_" + QuestionSessionId + "/reply") throw new Exception("Wrong question/session reply");
                QuestionAnswers = body!.RootElement.GetProperty("answers").Deserialize<string[][]>();
                QuestionSessionId = null;
                HoldResults = false;
                return Json(true);
            }
            if (!uri.AbsolutePath.EndsWith("/prompt_async")) throw new Exception("Only asynchronous session prompts are allowed");
            var tools = body!.RootElement.GetProperty("tools");
            if (!tools.GetProperty("read").GetBoolean() || !tools.GetProperty("glob").GetBoolean() || !tools.GetProperty("question").GetBoolean() || tools.GetProperty("bash").GetBoolean() || tools.GetProperty("write").GetBoolean())
                throw new Exception("AI may inspect project files but must not execute or modify them");
            var contract = body.RootElement.GetProperty("system").GetString()!;
            if (!contract.Contains("TODOGRAPH_TASK_ID") || !contract.Contains("NEVER hardcode") || !contract.Contains("complete saved .ps1") ||
                !contract.Contains("requiredServices") || !contract.Contains("not replaced by checking an external listener") ||
                !contract.Contains("use the question tool") || contract.Contains("ask questions or"))
                throw new Exception("AI contract must return reusable scripts with task context");
            PromptTexts.Add(body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!);
            var target = sessions[uri.AbsolutePath.Split('/')[2]];
            var messageId = body.RootElement.GetProperty("messageID").GetString()!;
            if (target.Prompts.ContainsKey(messageId)) throw new Exception("Duplicate prompt dispatch");
            Messages++;
            if (AskNextQuestion) { AskNextQuestion = false; QuestionSessionId = target.Id; }
            var answer = Mode == "invalid" ? "not JSON" : JsonSerializer.Serialize(new { services = Result.Services, usesProjectLaunchLock = DeclaresScriptLock,
                summary = "Сохранённый скрипт проекта запускает сервис из рабочей копии выбранной задачи." }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            target.Prompts.Add(messageId, (answer, Mode == "provider-error"));
            var before = BeforeResponse; BeforeResponse = null; before?.Invoke();
            if (LoseSubmitReplyOnce) { LoseSubmitReplyOnce = false; return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable); }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}
