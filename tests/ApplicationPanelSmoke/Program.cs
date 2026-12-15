using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.StageAutomation;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
if (args.FirstOrDefault() == "--listener")
{
    var evidence = JsonSerializer.Serialize(new { directory = Environment.CurrentDirectory,
        components = Environment.GetEnvironmentVariable("TODOGRAPH_APPLICATION_COMPONENTS"), taskId = Environment.GetEnvironmentVariable("TODOGRAPH_TASK_ID") });
    await File.WriteAllTextAsync("launch.json", evidence); await File.AppendAllTextAsync("starts.txt", "start\n");
    var listenerBuilder = WebApplication.CreateBuilder(Array.Empty<string>()); listenerBuilder.WebHost.UseUrls($"http://127.0.0.1:{int.Parse(args[1])}");
    listenerBuilder.Logging.ClearProviders(); await using var listener = listenerBuilder.Build(); listener.MapGet("/", () => Results.Text(evidence, "application/json"));
    listener.MapGet("/health", (HttpContext context) =>
    {
        File.AppendAllText("health-hits.txt", "hit\n"); context.Response.Cookies.Append("health-probe-cookie", "must-not-be-reused");
        return Results.Text("SECRET_BODY_MUST_NOT_BE_STORED", "text/plain", statusCode: File.Exists("health-status.txt") ? int.Parse(File.ReadAllText("health-status.txt")) : 200);
    });
    listener.MapGet("/no-cookie", (HttpContext context) => Results.StatusCode(context.Request.Headers.Cookie.Count == 0 ? 200 : 500));
    listener.MapGet("/redirect", () => Results.Redirect(File.Exists("redirect-target.txt") ? File.ReadAllText("redirect-target.txt") : "http://127.0.0.1:1/must-not-follow"));
    listener.MapGet("/slow", async (HttpContext context) => { await Task.Delay(5000, context.RequestAborted); return Results.Ok(); });
    listener.MapGet("/held", async (HttpContext context) =>
    {
        File.WriteAllText("probe-entered", "entered"); while (!File.Exists("release-probe")) await Task.Delay(50, context.RequestAborted); return Results.Ok();
    });
    listener.MapGet("/stream", async (HttpContext context) => { context.Response.StatusCode = 200; await context.Response.StartAsync(); await context.Response.Body.FlushAsync(context.RequestAborted); await Task.Delay(15000, context.RequestAborted); });
    var metrics = new object(); var activeProbes = 0; var maximumProbes = 0; var totalProbes = 0;
    listener.MapGet("/limited", async (HttpContext context) =>
    {
        lock (metrics) { activeProbes++; maximumProbes = Math.Max(maximumProbes, activeProbes); totalProbes++; }
        try { await Task.Delay(250, context.RequestAborted); return Results.Ok(); }
        finally { lock (metrics) { activeProbes--; File.WriteAllText("parallel-metrics.json", JsonSerializer.Serialize(new { activeProbes, maximumProbes, totalProbes })); } }
    });
    await listener.RunAsync(); return;
}
var root = Path.GetFullPath(Path.Combine("artifacts", "application-panel", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(6)); var token = budget.Token;
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders().AddSimpleConsole().SetMinimumLevel(LogLevel.Error);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
builder.Services.AddSingleton(new ApplicationProfileStore(Path.Combine(root, "profiles"))).AddSingleton<TaskApplicationRuntime>().AddSingleton<ProjectApplicationHandles>();
builder.Services.AddScoped<ApplicationPanelStore>().AddScoped<StageAutomationStore>();
builder.Services.AddSingleton<ApplicationReadinessService>();
await using var app = builder.Build(); app.MapApplicationEndpoints(); app.MapStageAutomationEndpoints();
var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
var foreignHits = 0;
app.MapGet("/fixture/foreign-probe", () => { Interlocked.Increment(ref foreignHits); return Results.Ok(); });
app.MapGet("/api/projects", async (IProjectRepository repo) => (await repo.ListAsync(token)).Select(ProjectDto.From));
app.MapGet("/api/processes", async (IProcessRepository repo) => (await repo.ListAsync(token)).Select(ProcessDto.From));
app.MapGet("/api/processes/{id:guid}", async (Guid id, ProcessCatalogHandler catalog) => await catalog.GetAsync(id, token));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async (Guid projectId, Guid taskId, IProjectRepository repo) => ProjectTaskDto.From(projectId, (await repo.GetByIdAsync(projectId, token))!.Tasks.Single(task => task.Id == taskId)));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run", async (Guid projectId, Guid taskId, IProjectRepository projects, IProcessRunRepository runs) =>
    ProcessRunDto.From(taskId, (await projects.GetByIdAsync(projectId, token))!.Tasks.Single(task => task.Id == taskId), (await runs.GetForProjectTaskAsync(taskId, token))!));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run/history", () => Array.Empty<object>());
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-runs/{runId:guid}/artifact-comments", async (Guid runId, IArtifactCommentRepository comments) => await comments.ListAsync(runId, token));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/timeline", async (Guid projectId, Guid taskId, ITaskTimelineReader reader) => await reader.ReadPageAsync(projectId, taskId, null, 10, token));
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.GetFullPath("src/TodoGraph.Api/wwwroot")) });
app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Results.File(Path.GetFullPath("src/TodoGraph.Api/wwwroot/index.html"), "text/html"));
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "Migration matches runtime model");
}
await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
try
{
    var f = await Seed("Сценарии приложения с очень длинным русским названием", true);
    var other = await Seed("Чужой проект", true);
    var initialProfile = await Profile(f); var panel = await Panel(f);
    Check(panel.Revision == 0 && panel.Definition.Launches.Length == 0, "No panel means unchanged single/manual launch");
    var api = new ApplicationLaunchPreset(Guid.NewGuid(), "Только API", ["api"]);
    var full = new ApplicationLaunchPreset(Guid.NewGuid(), "API и Web", ["web", "api"]);
    var definition = new ApplicationPanelDefinition([api, full]);
    panel = await Save(f, panel, definition);
    Check(panel.Revision == 1 && panel.Definition.Launches[1].Components!.SequenceEqual(["Api", "Web"]), "Editor save canonicalizes explicit approved composition in profile order");
    Check((await Profile(f)).Version == initialProfile.Version && !File.Exists(Path.Combine(f.Worktree, "launch.json")), "Panel save does not rewrite executable bundle or run commands");
    Check((await Panel(other)).Definition.Launches.Length == 0, "Project panels are isolated");
    await Expected(await http.PutAsJsonAsync(PanelUrl(f), new SaveApplicationPanel(0, initialProfile.Version, definition), token), HttpStatusCode.Conflict);
    await Expected(await http.PutAsJsonAsync(PanelUrl(f), new SaveApplicationPanel(1, initialProfile.Version, new([api with { Components = ["Web"] }])), token), HttpStatusCode.BadRequest);
    await Expected(await http.PutAsJsonAsync(PanelUrl(f), new SaveApplicationPanel(1, initialProfile.Version, new([api with { Components = ["Unknown"] }])), token), HttpStatusCode.BadRequest);
    await Expected(await http.PutAsJsonAsync(PanelUrl(f), new SaveApplicationPanel(1, initialProfile.Version, new([api, api])), token), HttpStatusCode.BadRequest);
    await Expected(await http.PutAsJsonAsync(PanelUrl(f), new { expectedRevision = 1, expectedProfileVersion = initialProfile.Version,
        definition = new { launches = new[] { new { id = api.Id, title = "Injected command", components = new[] { "Api" }, command = "DO NOT EXECUTE" } } } }, token), HttpStatusCode.BadRequest);
    using (var request = new HttpRequestMessage(HttpMethod.Put, PanelUrl(f)) { Content = JsonContent.Create(new SaveApplicationPanel(1, initialProfile.Version, definition)) })
    { request.Headers.Add("Origin", "http://127.0.0.1:1"); await Expected(await http.SendAsync(request, token), HttpStatusCode.Forbidden); }
    Check((await Panel(f)).Revision == 1, "Rejected edits are atomic");
    await Expected(await Post(f, api.Id, 0, initialProfile.Version), HttpStatusCode.Conflict);
    await Expected(await Post(f, Guid.NewGuid(), 1, initialProfile.Version), HttpStatusCode.BadRequest);
    await Expected(await http.PostAsJsonAsync($"/api/projects/{other.Project}/tasks/{f.Task}/application/launch-preset", new StartApplicationPreset(api.Id, 1, initialProfile.Version), token), HttpStatusCode.NotFound);
    await Expected(await http.PostAsJsonAsync(StatusUrl(f) + "/launch-preset", new { presetId = api.Id, expectedRevision = 1, expectedProfileVersion = initialProfile.Version, components = new[] { "Web" } }, token), HttpStatusCode.BadRequest);
    Console.WriteLine("PASS: metadata-only HTTP/SQLite save, canonical components, CAS, dependency/unknown/duplicate validation, no command fields, strict same-origin and task/project scope.");

    await Expected(await Post(f, api.Id, 1, initialProfile.Version), HttpStatusCode.OK);
    var running = await Ready(f);
    Check(running.SelectedComponents!.SequenceEqual(["Api"]) && running.LaunchPreset == new ApplicationPresetOrigin(api.Id, api.Title, 1), "Real runtime records actual preset origin and selected components");
    using (var response = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{f.Port}", token)))
    {
        Check(response.RootElement.GetProperty("directory").GetString() == f.Worktree && response.RootElement.GetProperty("taskId").GetString() == f.Task.ToString() &&
            response.RootElement.GetProperty("components").GetString() == "[\"Api\"]", "Real child process receives exact composition and task worktree");
    }
    var pid = running.Services[0].Pid;
    await Expected(await Post(f, api.Id, 1, initialProfile.Version), HttpStatusCode.OK);
    Check((await Status(f)).Services[0].Pid == pid && File.ReadAllLines(Path.Combine(f.Worktree, "starts.txt")).Length == 1, "Preset retry is idempotent, no second process");
    await Expected(await Post(f, full.Id, 1, initialProfile.Version), HttpStatusCode.Conflict);
    var edited = await Save(f, panel, new([api with { Title = "Новое название" }, full]));
    var afterEdit = await Status(f);
    Check(afterEdit.CanStop && afterEdit.LaunchPreset!.Title == api.Title && afterEdit.LaunchPreset.PanelRevision == 1 && afterEdit.Panel!.Revision == 2, "Editing metadata preserves running origin/instance");
    await Expected(await Post(f, api.Id, 1, initialProfile.Version), HttpStatusCode.Conflict);
    await Expected(await Post(f, api.Id, 2, initialProfile.Version), HttpStatusCode.Conflict);
    await Stop(f);
    await Expected(await Post(f, full.Id, 2, initialProfile.Version), HttpStatusCode.OK);
    Check((await Ready(f)).SelectedComponents!.SequenceEqual(["Api", "Web"]), "Different preset starts only after explicit stop");
    await Stop(f);
    Console.WriteLine("PASS: real Windows Job listener, exact task/worktree/components, origin survives metadata edit, idempotency, live composition fence and explicit stop/new start.");

    await using (var scope = app.Services.CreateAsyncScope())
    {
        var project = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(f.Project, token))!;
        runtime.SaveGeneratedProfile(project, initialProfile.Version, initialProfile with { StartComponents = [new("Api", []), new("NewWeb", ["Api"])] });
    }
    await Expected(await Post(f, full.Id, 2, initialProfile.Version), HttpStatusCode.Conflict);
    Check((await Panel(f)).UnavailableReason is not null && (await Status(f)).Panel!.UnavailableReason is not null, "Invalidated component mapping is visible instead of silently starting full composition");
    var legacy = await Seed("Одна кнопка без компонентов", false); var legacyPanel = await Panel(legacy);
    var legacyPreset = new ApplicationLaunchPreset(Guid.NewGuid(), "Обычный запуск", null);
    legacyPanel = await Save(legacy, legacyPanel, new([legacyPreset]));
    await Expected(await Post(legacy, legacyPreset.Id, legacyPanel.Revision, legacyPanel.ProfileVersion), HttpStatusCode.OK);
    Check((await Ready(legacy)).SelectedComponents is null, "Legacy preset retains original full-profile behavior"); await Stop(legacy);
    var discovery = await http.GetFromJsonAsync<ProjectApplicationInfo>($"/api/projects/{f.Project}/application", token);
    Check(discovery!.Instructions.Contains("status.panel") && discovery.Instructions.Contains("must not write /application-panel"), "Actual discovery describes preset contract without granting configuration writes");
    Console.WriteLine("PASS: stale executable profile fence, unavailable panel after component changes, legacy compatibility and actual agent discovery contract.");

    if (args.Contains("--readiness", StringComparer.Ordinal))
    {
        var health = await Seed("Изолированная HTTP-готовность", true);
        await File.WriteAllTextAsync(Path.Combine(health.Worktree, "redirect-target.txt"), app.Urls.Single() + "/fixture/foreign-probe", token);
        await Expected(await http.PostAsJsonAsync(StatusUrl(health) + "/start", new StartTaskApplicationRequest(["Api"]), token), HttpStatusCode.OK); await Ready(health);
        Check((await Probe(health)).State == "NotConfigured", "Empty checks do not manufacture HTTP success");
        var check = new ApplicationHttpCheck(Guid.NewGuid(), "Готовность API", "Coordinator", "Api", health.Port, "/health", 200, 3);
        var webCheck = check with { Id = Guid.NewGuid(), Title = "Не выбранный Web", Component = "Web" };
        var current = await Save(health, await Panel(health), new([]) { Checks = [check, webCheck] });
        Check(!File.Exists(Path.Combine(health.Worktree, "health-hits.txt")), "Saving configuration and status reads perform no HTTP probes");
        // Old writers omit checks: a metadata preset edit cannot erase the new block.
        current = await Save(health, current, new([])); Check(current.Definition.Checks!.Length == 2, "Legacy launches-only writer preserves saved HTTP checks");
        var report = await Probe(health);
        Check(report.State == "Passed" && report.Checks[0].StatusCode == 200 && report.Checks[1].State == "NotApplicable" && File.ReadAllLines(Path.Combine(health.Worktree, "health-hits.txt")).Length == 1,
            "Only selected-component checks are executed against real managed HTTP");
        Check(!JsonSerializer.Serialize(report).Contains("SECRET_BODY"), "Response body is not returned/stored as readiness evidence");
        await File.WriteAllTextAsync(Path.Combine(health.Worktree, "health-status.txt"), "503", token);
        Check((await Probe(health)).Checks[0].StatusCode == 503 && (await Status(health)).Services[0].State == "Running", "HTTP503 is distinct from process/TCP Running");
        await File.WriteAllTextAsync(Path.Combine(health.Worktree, "health-status.txt"), "200", token);
        current = await Save(health, current, new([]) { Checks = [check with { Path = "/no-cookie" }] });
        Check((await Probe(health)).State == "Passed", "HTTP client does not reuse cookies from prior response");
        current = await Save(health, current, new([]) { Checks = [check with { Path = "/redirect" }] });
        report = await Probe(health); Check(report.State == "Failed" && report.Checks[0].StatusCode == 302 && foreignHits == 0, "Redirect is observed but never followed to another endpoint");
        current = await Save(health, current, new([]) { Checks = [check with { Path = "/slow", TimeoutSeconds = 1 }] });
        Check((await Probe(health)).Checks[0].State == "TimedOut", "Timeout is explicit, not HTTP-ready");
        current = await Save(health, current, new([]) { Checks = [check with { Path = "/stream" }] });
        var elapsed = System.Diagnostics.Stopwatch.StartNew(); report = await Probe(health);
        Check(report.State == "Passed" && elapsed.Elapsed < TimeSpan.FromSeconds(5), $"ResponseHeadersRead does not wait/download a15s body; elapsed={elapsed.Elapsed}; report={JsonSerializer.Serialize(report)}");
        current = await Save(health, current, new([]) { Checks = Enumerable.Range(1, 8).Select(index => check with { Id = Guid.NewGuid(), Title = $"Проверка {index}", Path = "/limited", TimeoutSeconds = 10 }).ToArray() });
        var concurrent = await Task.WhenAll(Probe(health), Probe(health));
        using (var metrics = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(health.Worktree, "parallel-metrics.json"), token)))
            Check(concurrent.All(item => item.State == "Passed") && metrics.RootElement.GetProperty("maximumProbes").GetInt32() is > 1 and <= 4 &&
                metrics.RootElement.GetProperty("totalProbes").GetInt32() == 16, "Global four-request limit is shared by simultaneous scoped readiness calls");
        current = await Save(health, current, new([]) { Checks = [check with { Port = http.BaseAddress!.Port, Path = "/fixture/foreign-probe" }] });
        Check((await Probe(health)).Checks[0].State == "Unconfirmed" && foreignHits == 0, "Foreign listener is not probed or attributed to the managed task");
        await Expected(await http.PutAsJsonAsync(PanelUrl(health), new SaveApplicationPanel(current.Revision, current.ProfileVersion, new([]) { Checks = [check with { Path = "//evil.test/" }] }), token), HttpStatusCode.BadRequest);
        await Expected(await http.PutAsJsonAsync(PanelUrl(health), new SaveApplicationPanel(current.Revision, current.ProfileVersion, new([]) { Checks = [check with { Path = "/health?secret=not-supported" }] }), token), HttpStatusCode.BadRequest);
        await Expected(await http.PostAsJsonAsync(StatusUrl(health) + "/check-readiness", new { expectedPanelRevision = current.Revision, expectedProfileVersion = current.ProfileVersion,
            expectedInstanceId = (await Status(health)).InstanceId, url = "http://elsewhere/" }, token), HttpStatusCode.BadRequest);

        current = await Save(health, current, new([]) { Checks = [check with { Path = "/held", TimeoutSeconds = 10 }] });
        var oldInstance = (await Status(health)).InstanceId!.Value;
        var pending = Probe(health); await Wait(() => Task.FromResult(File.Exists(Path.Combine(health.Worktree, "probe-entered"))));
        elapsed.Restart(); await Stop(health); report = await pending;
        Check(report.State == "Superseded" && elapsed.Elapsed < TimeSpan.FromSeconds(3), "Stop is not blocked by network; late response cannot mark stopped instance ready");
        File.Delete(Path.Combine(health.Worktree, "probe-entered"));
        await Expected(await http.PostAsJsonAsync(StatusUrl(health) + "/start", new StartTaskApplicationRequest(["Api"]), token), HttpStatusCode.OK); await Ready(health);
        Check((await Status(health)).InstanceId != oldInstance, "Restart has a new instance identity");
        await Expected(await http.PostAsJsonAsync(StatusUrl(health) + "/check-readiness", new CheckApplicationReadiness(current.Revision, current.ProfileVersion, oldInstance), token), HttpStatusCode.Conflict);
        pending = Probe(health); await Wait(() => Task.FromResult(File.Exists(Path.Combine(health.Worktree, "probe-entered"))));
        current = await Save(health, current, new([]) { Checks = [check] }); await File.WriteAllTextAsync(Path.Combine(health.Worktree, "release-probe"), "release", token);
        Check((await pending).State == "Superseded", "Metadata revision changes fence an in-flight HTTP200");
        await Stop(health);
        var healthPreset = new ApplicationLaunchPreset(Guid.NewGuid(), "Запуск с устаревшей readiness-ссылкой", ["Api"]);
        current = await Save(health, current, new([healthPreset]));
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var project = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(health.Project, token))!;
            var profile = runtime.GetProfile(project); runtime.SaveGeneratedProfile(project, profile.Version, profile with { Services = profile.Services.Select(service => service with { Name = "Renamed coordinator" }).ToArray() });
        }
        var changed = await Panel(health);
        Check(changed.UnavailableReason is null && changed.ReadinessUnavailableReason is not null, "Invalid readiness reference does not disable otherwise valid launch metadata");
        await Expected(await Post(health, healthPreset.Id, changed.Revision, changed.ProfileVersion), HttpStatusCode.OK); await Ready(health);
        Check((await Probe(health)).State == "Unavailable", "Invalid readiness reference never becomes Passed"); await Stop(health);
        changed = await Save(health, changed, new([healthPreset]) { Checks = [] });
        Check(changed.Definition.Checks!.Length == 0 && changed.ReadinessUnavailableReason is null, "Explicit empty checks clear the block and its obsolete references");
        Console.WriteLine("PASS: managed real HTTP200/503, component applicability, no body/cookies/redirects, timeout, foreign port, strict inputs, legacy block preservation, stop/restart/version fences and separate readiness availability.");
    }

    var browser = Array.IndexOf(args, "--browser");
    if (browser >= 0)
    {
        var ui = await Seed("Редактор проектной панели с длинным русским названием", true);
        var command = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { args.Contains("--readiness", StringComparer.Ordinal) ? "tests/ApplicationPanelSmoke/readiness.cjs" : "tests/ApplicationPanelSmoke/browser.cjs", app.Urls.Single(), ui.Project.ToString(), ui.Task.ToString(), root, args[browser + 1] }) command.ArgumentList.Add(argument);
        using var child = System.Diagnostics.Process.Start(command)!; await child.WaitForExitAsync(token); Check(child.ExitCode == 0, "Visible Chrome saved editor → real task launch passed");
    }
    await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { status = "PASS", database = Path.Combine(root, "test.db"), realRuntime = true }), token);
    Console.WriteLine("Evidence: " + root);
}
finally { runtime.Dispose(); await app.StopAsync(token); }

async Task<Fixture> Seed(string name, bool components)
{
    var directory = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); var worktree = Directory.CreateDirectory(Path.Combine(directory, "worktree with spaces")).FullName;
    var port = Port(); var project = Project.Create(name, directory); var task = project.CreateTask("Проверка сценария запуска", []); task.SetWorktree(worktree, "feature/panel");
    await using var scope = app.Services.CreateAsyncScope();
    var catalog = scope.ServiceProvider.GetRequiredService<ProcessCatalogHandler>(); var processDto = await catalog.CreateAsync(name, "Не запускать агента", token);
    await catalog.SetOpenCodeProfileAsync(processDto.Id, "fixture/model", "Fixture", null, token);
    var process = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processDto.Id, token))!;
    task.StartProcess(process);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
    runtime.SaveProfile(project, new([new("Coordinator", ".", $"dotnet '{Assembly.GetExecutingAssembly().Location.Replace("'", "''")}' --listener {port}", [port])])
        { StartComponents = components ? [new("Api", []), new("Web", ["Api"])] : null });
    return new(project.Id, task.Id, worktree, port);
}
string PanelUrl(Fixture f) => $"/api/projects/{f.Project}/application-panel";
string StatusUrl(Fixture f) => $"/api/projects/{f.Project}/tasks/{f.Task}/application";
async Task<ApplicationPanelView> Panel(Fixture f) => (await http.GetFromJsonAsync<ApplicationPanelView>(PanelUrl(f), token))!;
async Task<ApplicationProfile> Profile(Fixture f) => (await http.GetFromJsonAsync<ApplicationProfile>($"/api/projects/{f.Project}/application-profile", token))!;
async Task<TaskApplicationStatus> Status(Fixture f) => (await http.GetFromJsonAsync<TaskApplicationStatus>(StatusUrl(f), token))!;
async Task<ApplicationReadinessReport> Probe(Fixture f)
{
    var status = await Status(f); var panel = status.Panel!;
    var response = await http.PostAsJsonAsync(StatusUrl(f) + "/check-readiness", new CheckApplicationReadiness(panel.Revision, panel.ProfileVersion, status.InstanceId!.Value), token);
    await Expected(response, HttpStatusCode.OK); return (await response.Content.ReadFromJsonAsync<ApplicationReadinessReport>(token))!;
}
async Task<ApplicationPanelView> Save(Fixture f, ApplicationPanelView before, ApplicationPanelDefinition definition)
{
    var response = await http.PutAsJsonAsync(PanelUrl(f), new SaveApplicationPanel(before.Revision, before.ProfileVersion, definition), token);
    await Expected(response, HttpStatusCode.OK); return (await response.Content.ReadFromJsonAsync<ApplicationPanelView>(token))!;
}
Task<HttpResponseMessage> Post(Fixture f, Guid preset, long revision, string version) => http.PostAsJsonAsync(StatusUrl(f) + "/launch-preset", new StartApplicationPreset(preset, revision, version), token);
async Task Stop(Fixture f) { await Expected(await http.PostAsync(StatusUrl(f) + "/stop", null, token), HttpStatusCode.OK); await Wait(async () => !(await Status(f)).CanStop); }
async Task<TaskApplicationStatus> Ready(Fixture f) { await Wait(async () => (await Status(f)).Services.All(service => service.State == "Running")); return await Status(f); }
async Task Wait(Func<Task<bool>> condition) { var end = DateTime.UtcNow.AddSeconds(20); while (DateTime.UtcNow < end) { if (await condition()) return; await Task.Delay(100, token); } throw new Exception("Runtime wait timed out"); }
static async Task Expected(HttpResponseMessage response, HttpStatusCode code) { if (response.StatusCode != code) throw new Exception($"Expected {code}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}"); }
static int Port() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
record Fixture(Guid Project, Guid Task, string Worktree, int Port);
