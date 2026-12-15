using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Projects;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The live legacy admission check requires Windows Jobs.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "launch-provider-binding", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(packages);
var a = NewProject("Проект с назначенным запуском", "first"); var b = NewProject("Независимый старый запуск", "second");
var taskA = a.Tasks.Single(); var taskB = b.Tasks.Single(); var presetId = Guid.NewGuid();
var profileStore = new ApplicationProfileStore(Path.Combine(output, "legacy-profiles"));
foreach (var project in new[] { a, b }) profileStore.Write(project, new ApplicationProfile([
    new("Owned legacy fixture", ".", "[IO.File]::WriteAllText((Join-Path $env:TODOGRAPH_TASK_WORKTREE 'started.txt'), 'owned'); while ($true) { Start-Sleep -Milliseconds 100 }", [])]));
await Package("launch-fixture"); await Package("launch-other");
var profileBefore = Fingerprint(a); string panelBefore;
var checks = new List<string>();
await using (var app = Build())
{
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!db.Database.HasPendingModelChanges(), "Migration model drift");
        // Upgrade proof: existing project, panel and disabled preference are written before the new migration.
        var previous = db.Database.GetMigrations().TakeWhile(id => !id.EndsWith("_AddProjectApplicationLaunchBindings", StringComparison.Ordinal)).Last();
        await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(previous, token);
        db.Projects.AddRange(a, b);
        panelBefore = JsonSerializer.Serialize(new ApplicationPanelDefinition([new(presetId, "Сохранённый сценарий", null)]), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        db.ProjectApplicationPanels.Add(new() { ProjectId = a.Id, Revision = 1, DefinitionJson = panelBefore });
        db.ProjectPluginSettings.Add(new() { ProjectId = b.Id, PluginId = "unrelated-fixture", Enabled = false });
        await db.SaveChangesAsync(token);
        await db.Database.MigrateAsync(token);
        Check(!await db.ProjectApplicationLaunchBindings.AnyAsync(token), "Migration auto-bound an existing project");
        Check((await db.ProjectApplicationPanels.AsNoTracking().SingleAsync(token)).DefinitionJson == panelBefore, "Upgrade changed panel");
    }
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>(); var bindings = app.Services.GetRequiredService<ApplicationLaunchBindings>();
    Check(bindings.Read(a.Id) == new ApplicationLaunchBinding(null, 0), "Old project did not remain unbound");
    Refuses(() => runtime.BindLaunchProvider(a, "missing-fixture", 0), "unknown package");
    Refuses(() => runtime.BindLaunchProvider(b, "launch-fixture", 0), "another project's package");
    Refuses(() => runtime.BindLaunchProvider(a, "Bad ID", 0), "invalid package ID");
    Refuses(() => runtime.BindLaunchProvider(a, "launch-fixture", -1), "negative revision");
    runtime.Start(a, taskA, taskA.WorktreePath);
    await Until(() => File.Exists(Marker(taskA)));
    Refuses(() => runtime.BindLaunchProvider(a, "launch-fixture", 0), "binding while own Job is alive");
    Check(bindings.Read(a.Id).PluginId is null && runtime.Get(a, taskA, taskA.WorktreePath).CanStop, "Rejected binding lost a live owner or changed intent");
    runtime.Stop(a, taskA, taskA.WorktreePath);
    await Until(() => !runtime.Get(a, taskA, taskA.WorktreePath).CanStop); File.Delete(Marker(taskA));
    var binding = runtime.BindLaunchProvider(a, "launch-fixture", 0);
    Check(binding == new ApplicationLaunchBinding("launch-fixture", 1), "Binding receipt incorrect");
    Refuses(() => runtime.BindLaunchProvider(a, "launch-other", 0), "stale revision");
    Refuses(() => runtime.BindLaunchProvider(a, "launch-other", long.MaxValue), "revision overflow");
    Check(bindings.Read(a.Id) == binding, "Rejected CAS changed the provider");
    await BlockedRoutes(app, http);
    runtime.Start(b, taskB, taskB.WorktreePath); await Until(() => File.Exists(Marker(taskB)));
    Check(runtime.Get(b, taskB, taskB.WorktreePath).CanStop, "Bound project disabled another project's legacy launcher");
    // A different project's active Job does not prevent changing this idle project's binding.
    Check(runtime.BindLaunchProvider(a, "launch-other", 1).Revision == 2, "Versioned binding change failed");
    Check(runtime.BindLaunchProvider(a, "launch-fixture", 2).Revision == 3, "Binding restore failed");
    runtime.Stop(b, taskB, taskB.WorktreePath); await Until(() => !runtime.Get(b, taskB, taskB.WorktreePath).CanStop);
    using (var scope = app.Services.CreateScope())
        await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().SetEnabledAsync(a.Id, "launch-fixture", false, token);
    await BlockedRoutes(app, http);
    Check(runtime.Stop(a, taskA, taskA.WorktreePath).StartDisabledReason!.Contains("launch-fixture", StringComparison.Ordinal), "Stop/read lost the binding diagnosis");
    checks.Add("existing DB upgrade preserves data/unbound behavior; real native admission and active binding fence; CAS, project isolation, preset/handle/direct HTTP guards");
    await app.StopAsync(token);
}

// Real host reconstruction with a loaded/project-disabled, globally disabled, missing and malformed package.
foreach (var state in new[] { "project-disabled", "global-disabled", "missing", "malformed" })
{
    var package = Path.Combine(packages, "launch-fixture"); var offline = Path.Combine(output, "offline-package");
    if (state == "global-disabled") await File.WriteAllTextAsync(Path.Combine(package, "disabled"), "Owned test", token);
    if (state == "missing") Directory.Move(package, offline);
    if (state == "malformed") { Directory.Move(offline, package); File.Delete(Path.Combine(package, "disabled")); await File.WriteAllTextAsync(Path.Combine(package, "plugin.json"), "broken", token); }
    await using var app = Build(); await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    Check(app.Services.GetRequiredService<ApplicationLaunchBindings>().Read(a.Id) == new ApplicationLaunchBinding("launch-fixture", 3), "Restart lost selected provider: " + state);
    var catalog = await http.GetFromJsonAsync<JsonElement>("/api/plugins", token);
    Check(catalog.GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "launch-fixture") == (state == "project-disabled"), "Wrong package availability fixture: " + state);
    await BlockedRoutes(app, http);
    Check(app.Services.GetRequiredService<TaskApplicationRuntime>().Stop(a, taskA, taskA.WorktreePath).CanStop == false, "Cleanup endpoint unavailable after package loss");
    await app.StopAsync(token);
}
checks.Add("host restart preserves binding with project/global disable, missing or malformed package; no auto-unbind/fallback");

await using (var app = Build())
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    using var scope = app.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_application_launch_bindings SET PluginId = {""} WHERE ProjectId = {a.Id}", token);
    using (var response = await http.PostAsync(StartUrl(a, taskA), null, token))
    {
        Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"Corrupt binding returned HTTP {(int)response.StatusCode}, expected 503");
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        Check(problem.GetProperty("detail").GetString()!.Contains("Привязка плагина запуска повреждена", StringComparison.Ordinal), "Corrupt binding has no actionable diagnosis");
        Check(!File.Exists(Marker(taskA)), "Corrupt binding executed the legacy command");
    }
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_application_launch_bindings SET PluginId = {"launch-fixture"} WHERE ProjectId = {a.Id}", token);
    await db.Database.ExecuteSqlRawAsync("ALTER TABLE project_application_launch_bindings RENAME TO binding_offline", token);
    try
    {
        using var response = await http.PostAsync(StartUrl(a, taskA), null, token);
        Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"Storage failure returned HTTP {(int)response.StatusCode}, expected 503");
        Check(!File.Exists(Marker(taskA)), "Storage failure executed the legacy command");
    }
    finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE binding_offline RENAME TO project_application_launch_bindings", CancellationToken.None); }
    await BlockedRoutes(app, http);
    Check((await db.ProjectApplicationPanels.AsNoTracking().SingleAsync(token)).DefinitionJson == panelBefore, "Binding changed saved presets/checks");
    Check(await db.ProjectPluginSettings.AnyAsync(item => item.ProjectId == b.Id && !item.Enabled, token), "Binding changed unrelated preference");
    Check(Fingerprint(a) == profileBefore && !File.Exists(Marker(taskA)), "A denied request modified saved profile/scripts or ran the command");
    await app.StopAsync(token);
}
checks.Add("corrupt/missing binding storage fails closed; profile/scripts/panel and unrelated preference remain unchanged");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, productionBindingChanged = false, projectPackageImplemented = false }), token);
Console.WriteLine("PASS durable launch provider binding: " + output);

WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
    builder.Services.AddTodoGraphInfrastructure(Path.Combine(output, "fixture.db"));
    builder.Services.AddScoped<IPluginProjectSettings, PluginProjectSettings>();
    builder.Services.AddSingleton(profileStore); builder.Services.AddSingleton<ApplicationLaunchBindings>();
    builder.Services.AddSingleton(provider => new TaskApplicationRuntime(profileStore, provider.GetRequiredService<ApplicationLaunchBindings>()));
    builder.Services.AddHostedService(provider => provider.GetRequiredService<TaskApplicationRuntime>());
    builder.Services.AddSingleton<ProjectApplicationHandles>(); builder.Services.AddScoped<ApplicationPanelStore>();
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var plugins = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
    var app = builder.Build(); app.MapApplicationEndpoints(); plugins.Map(app);
    return app;
}
async Task BlockedRoutes(WebApplication app, HttpClient http)
{
    var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
    Refuses(() => runtime.Start(a, taskA, taskA.WorktreePath), "direct legacy SDK");
    var status = await http.GetFromJsonAsync<TaskApplicationStatus>($"/api/projects/{a.Id}/tasks/{taskA.Id}/application", token);
    Check(status is { CanStart: false } && status.StartDisabledReason!.Contains("launch-fixture", StringComparison.Ordinal), "Status advertised a bound project as startable");
    var profile = runtime.GetProfile(a);
    foreach (var (path, body) in new (string, object?)[] {
        (StartUrl(a, taskA), null),
        ($"/api/projects/{a.Id}/application-handles/launch/invoke", new InvokeApplicationHandleRequest(taskA.Id)),
        ($"/api/projects/{a.Id}/tasks/{taskA.Id}/application/launch-preset", new StartApplicationPreset(presetId, 1, profile.Version)) })
    {
        using var response = body is null ? await http.PostAsync(path, null, token) : await http.PostAsJsonAsync(path, body, token);
        Check(response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync(token)).Contains("launch-fixture", StringComparison.Ordinal), "Legacy route bypassed selected provider: " + path);
    }
    using var stop = await http.PostAsync($"/api/projects/{a.Id}/tasks/{taskA.Id}/application/stop", null, token);
    Check(stop.IsSuccessStatusCode && !File.Exists(Marker(taskA)), "Disabled launch lost cleanup or ran a process");
}
Project NewProject(string name, string folder)
{
    var root = Path.Combine(output, folder); Directory.CreateDirectory(root); var project = Project.Create(name, root);
    var worktree = Path.Combine(root, "task-worktree"); Directory.CreateDirectory(worktree); project.CreateTask("Задача fixture", []).SetWorktree(worktree, "fixture/task"); return project;
}
async Task Package(string id)
{
    var folder = Path.Combine(packages, id); Directory.CreateDirectory(folder);
    await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(new { id, name = "Fixture only", version = "1.0.0", apiVersion = 1, contributions = Array.Empty<object>() }), token);
    await File.WriteAllTextAsync(Path.Combine(folder, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = a.Id }), token);
}
static string Fingerprint(Project project) => Convert.ToHexString(SHA256.HashData(Directory.GetFiles(Path.Combine(project.FullPath, ".todograph", "launch"), "*", SearchOption.AllDirectories)
    .Order(StringComparer.Ordinal).SelectMany(File.ReadAllBytes).ToArray()));
static string Marker(ProjectTask task) => Path.Combine(task.WorktreePath!, "started.txt");
static string StartUrl(Project project, ProjectTask task) => $"/api/projects/{project.Id}/tasks/{task.Id}/application/start";
async Task Until(Func<bool> condition) { while (!condition()) await Task.Delay(30, token); }
static void Refuses(Action action, string label)
{
    try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
    throw new Exception("Accepted " + label);
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
