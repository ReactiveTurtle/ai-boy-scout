using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

if (Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION") is null) throw new Exception("Use invoke-verify.ps1.");
var output = Path.GetFullPath(Path.Combine("artifacts/project-ai-defaults", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var first = Project.Create("Проект с длинным русским названием для проверки настроек", Path.Combine(output, "first"));
var second = Project.Create("Второй проект", Path.Combine(output, "second"));
var packages = Path.Combine(output, "plugins");
foreach (var id in new[] { "first-plugin", "second-plugin", "owned-plugin", "dependent-plugin", "git-commit", "development-chat", "git-worktrees", "gitlab-comments", "git-changes" })
{
    var folder = Path.Combine(packages, id); Directory.CreateDirectory(folder);
    await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(new { id, name = id, version = "1.0.0", apiVersion = 1,
        contributions = Array.Empty<object>(), dependencies = id == "dependent-plugin" ? new[] { "first-plugin" } : [] }));
    if (id == "owned-plugin") await File.WriteAllTextAsync(Path.Combine(folder, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = first.Id }));
}
var catalog = DispatchProxy.Create<IOpenCodeSessionClient, CatalogProxy>();
var directory = Path.Combine(output, "worktree");
string Defaults(Guid id) => $"/api/projects/{id}/ai/defaults";
string Case(Guid id, string plugin = "first-plugin", string purpose = "review", bool worktree = false) =>
    $"/api/plugins/{plugin}/projects/{id}/ai-profiles/{purpose}" + (worktree ? "?directory=" + Uri.EscapeDataString(directory) : "");
await using (var app = Build())
{
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!db.Database.HasPendingModelChanges(), "Migration snapshot drift"); await db.Database.MigrateAsync();
        db.Projects.AddRange(first, second); await db.SaveChangesAsync();
    }
    await app.StartAsync(); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    Check((await Get<ProjectAiDefaults>(http, Defaults(first.Id))).Profile is null, "Invented project default");
    await Put(http, Defaults(first.Id), new(new("fixture/fast", "low"), 0));
    Check((await Get<PluginAiProfile>(http, Case(first.Id))).Profile == new AiProfile("fixture/fast", "low"), "Plugin does not inherit project");
    Check((await Get<ProjectAiDefaults>(http, Defaults(second.Id))).Profile is null, "Project isolation failed");
    await Put(http, Case(first.Id), new(new("fixture/deep", "high"), 0));
    Check((await Get<PluginAiProfile>(http, Case(first.Id, worktree: true))).Source == "case", "Worktree did not inherit case");
    await Put(http, Case(first.Id, worktree: true), new(new("fixture/fast", ""), 0));
    await Put(http, Defaults(first.Id), new(new("fixture/deep", "high"), 1));
    Check((await Get<PluginAiProfile>(http, Case(first.Id, worktree: true))).Profile == new AiProfile("fixture/fast", ""), "Baseline changed explicit worktree override");
    Check((await Get<PluginAiProfile>(http, Case(first.Id, "second-plugin"))).Source == "project", "Plugin isolation failed");
    Check((await Get<PluginAiProfile>(http, Case(first.Id, purpose: "commit"))).Source == "project", "Purpose isolation failed");
    await Put(http, Case(first.Id, worktree: true), new(null, 1));
    Check((await Get<PluginAiProfile>(http, Case(first.Id, worktree: true))).Source == "case", "Reset did not restore case inheritance");
    await Put(http, Case(first.Id), new(null, 1));
    Check((await Get<PluginAiProfile>(http, Case(first.Id, worktree: true))).Source == "project", "Reset did not restore project inheritance");
    Check((await http.PutAsJsonAsync(Defaults(first.Id), new WriteAiProfile(new("fixture/fast", "low"), 1))).StatusCode == HttpStatusCode.Conflict, "Stale save overwrote settings");
    Check((await http.PutAsJsonAsync(Defaults(first.Id), new WriteAiProfile(new("fixture/missing", ""), 2))).StatusCode == HttpStatusCode.BadRequest, "Unavailable model accepted");
    Check((await http.PutAsJsonAsync(Defaults(first.Id), new WriteAiProfile(new("fixture/fast", "high"), 2))).StatusCode == HttpStatusCode.BadRequest, "Unavailable variant accepted");
    Check((await http.GetAsync(Defaults(Guid.NewGuid()))).StatusCode == HttpStatusCode.NotFound, "Unknown project accepted");
    Check((await http.GetAsync(Case(first.Id) + "?directory=relative-folder")).StatusCode == HttpStatusCode.BadRequest, "Relative worktree preference address accepted");
    Check((await http.GetAsync(Case(second.Id, "owned-plugin"))).StatusCode == HttpStatusCode.Forbidden, "Foreign plugin preference accepted");
    using (var request = new HttpRequestMessage(HttpMethod.Put, Defaults(first.Id)) { Content = JsonContent.Create(new WriteAiProfile(null, 2)) })
    {
        request.Headers.Add("Origin", "https://foreign.invalid"); Check((await http.SendAsync(request)).StatusCode == HttpStatusCode.Forbidden, "Foreign Origin accepted");
    }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>(); await settings.SetEnabledAsync(first.Id, "first-plugin", false, default);
    }
    Check((await http.GetAsync(Case(first.Id))).StatusCode == HttpStatusCode.Forbidden, "Disabled HTTP read accepted");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var profiles = scope.ServiceProvider.GetRequiredService<IPluginAiProfiles>();
        foreach (var plugin in new[] { "first-plugin", "dependent-plugin", "missing-plugin" })
        {
            try { await profiles.ReadAsync(first.Id, plugin, "review", null, default); throw new Exception("Disabled/missing SDK read accepted: " + plugin); }
            catch (UnauthorizedAccessException) { }
        }
        await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().SetEnabledAsync(first.Id, "first-plugin", true, default);
    }
    // Two concurrent first saves: exactly one wins, including across scoped contexts.
    var race = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => http.PutAsJsonAsync(Case(second.Id), new WriteAiProfile(new("fixture/fast", "low"), 0))));
    Check(race.Count(item => item.IsSuccessStatusCode) == 1 && race.Count(item => item.StatusCode == HttpStatusCode.Conflict) == 1, "Concurrent first saves lost CAS");
    CatalogProxy.BeforeRead = async () =>
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().SetEnabledAsync(first.Id, "first-plugin", false, default);
    };
    try
    {
        var changed = await http.PutAsJsonAsync(Case(first.Id, purpose: "changed-preconditions"), new WriteAiProfile(new("fixture/fast", "low"), 0));
        Check(changed.StatusCode == HttpStatusCode.Forbidden, "Changed prerequisites were not checked before saving");
        await using var scope = app.Services.CreateAsyncScope();
        Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().PluginAiProfiles.AnyAsync(item => item.Purpose == "changed-preconditions"), "Save ran after permission changed");
        await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().SetEnabledAsync(first.Id, "first-plugin", true, default);
    }
    finally { CatalogProxy.BeforeRead = null; }
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var arg in new[] { "tests/ProjectAiProfilesSmoke/browser.mjs", app.Urls.Single(), first.Id.ToString(), second.Id.ToString(), output }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; await process.WaitForExitAsync(); Check(process.ExitCode == 0, "Browser verification failed");
    }
    await app.StopAsync();
}
await using (var app = Build())
{
    await app.StartAsync(); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    Check((await Get<ProjectAiDefaults>(http, Defaults(first.Id))).Profile is not null, "Restart lost baseline");
    Check((await Get<PluginAiProfile>(http, Case(second.Id))).Profile == new AiProfile("fixture/fast", "low"), "Restart lost plugin override");
    Check((await Get<PluginAiProfile>(http, Case(first.Id, worktree: true))).Source == "project", "Restart lost reset tombstone/inheritance");
    await app.StopAsync();
}
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, sqlite = true, restart = true, inheritance = true, isolation = true, cas = true, guards = true, browser = args.Contains("--browser") }));
Console.WriteLine("PASS project AI profiles: SQLite migrations/restart, project/plugin/purpose/worktree inheritance, reset, CAS, catalog and HTTP/SDK ownership/dependency guards. " + output);

WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddTodoGraphInfrastructure(Path.Combine(output, "test.db"));
    builder.Services.AddSingleton(catalog); builder.Services.AddScoped<IPluginProjectSettings, PluginProjectSettings>();
    builder.Services.AddScoped<ProjectAiProfiles>();
    builder.Services.AddScoped<IProjectAiDefaults>(provider => provider.GetRequiredService<ProjectAiProfiles>());
    builder.Services.AddScoped<IPluginAiProfiles>(provider => provider.GetRequiredService<ProjectAiProfiles>());
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var plugins = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
    var app = builder.Build(); app.MapProjectAiProfileEndpoints(); plugins.Map(app);
    app.MapGet("/api/projects", () => new[] { new { first.Id, first.Name, first.FullPath }, new { second.Id, second.Name, second.FullPath } });
    app.MapGet("/api/opencode/models", () => CatalogProxy.Models);
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
    app.MapGet("/api/processes", () => Array.Empty<object>());
    app.MapGet("/api/projects/{projectId:guid}/application-handles", () => Array.Empty<object>());
    app.MapGet("/api/projects/{projectId:guid}/application-profile", () => new { version = "fixture", services = Array.Empty<object>() });
    app.MapGet("/api/projects/{projectId:guid}/application-panel", () => new { revision = 0, profileVersion = "fixture", definition = new { launches = Array.Empty<object>(), checks = Array.Empty<object>() } });
    app.MapGet("/api/projects/{projectId:guid}/stage-automation", () => new { revision = 0, definition = new { scripts = Array.Empty<object>(), bindings = Array.Empty<object>() } });
    app.MapGet("/fixture/{plugin}.js", (string plugin) => new[] { "git-commit", "development-chat", "git-worktrees", "gitlab-comments" }.Contains(plugin)
        ? (IResult)Results.File(Path.GetFullPath($"artifacts/project-ai-defaults/plugin-ui/{plugin}/ui/main.js"), "text/javascript") : Results.NotFound());
    app.MapGet("/fixture/pickers", () => Results.Content("<!doctype html><html lang='ru'><head><meta charset='utf-8'><title>Изолированная проверка AI-профилей</title><style>@font-face{font-family:'Material Symbols Rounded';font-style:normal;font-weight:100 700;src:url('/fonts/material-symbols-rounded-10ecc147.woff2') format('woff2')} body {font-family:system-ui;margin:32px;background:#f4f6f3} main {max-width:1100px;margin:auto} section {background:white;border:1px solid #ddd;padding:24px;margin-bottom:16px;border-radius:12px}</style></head><body><main><h1>Изолированная проверка AI-профилей</h1><div id='pickers'></div><div id='consumer'></div></main></body></html>", "text/html; charset=utf-8"));
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : (IResult)Results.File(Path.Combine(ui, "index.html"), "text/html"));
    return app;
}
static async Task<T> Get<T>(HttpClient http, string path) => (await http.GetFromJsonAsync<T>(path))!;
static async Task Put(HttpClient http, string path, WriteAiProfile body) { using var response = await http.PutAsJsonAsync(path, body); if (!response.IsSuccessStatusCode) throw new Exception(await response.Content.ReadAsStringAsync()); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
public class CatalogProxy : DispatchProxy
{
    public static Func<Task>? BeforeRead;
    public static readonly IReadOnlyList<OpenCodeModelOption> Models = [new("fixture/fast", "fixture", "Быстрая", ["low"]), new("fixture/deep", "fixture", "Глубокая", ["high"])];
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name == nameof(IOpenCodeSessionClient.ListAvailableModelsAsync)
        ? Read() : throw new Exception("Unexpected AI execution: " + method?.Name);
    private static async Task<IReadOnlyList<OpenCodeModelOption>> Read() { if (BeforeRead is { } before) await before(); return Models; }
}
