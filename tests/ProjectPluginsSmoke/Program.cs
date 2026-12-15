using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GitWorkspaces;
using Inbox;
using SessionManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TodoGraph.Api;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;
using ModuleContracts.Plugins;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "project-plugins", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(packages);
foreach (var file in Directory.EnumerateFiles("artifacts/plugins-development", "*", SearchOption.AllDirectories))
{
    var destination = Path.Combine(packages, Path.GetRelativePath("artifacts/plugins-development", file));
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
}
await Package("dependent-proof", "Проверка обязательной зависимости", ["git-changes"]);
await Package("disabled-proof", "Глобально отключённый пакет", []);
await File.WriteAllTextAsync(Path.Combine(packages, "disabled-proof", "disabled"), "Owned fixture", token);
var roots = new[] { Path.Combine(output, "первый проект"), Path.Combine(output, "второй проект") };
foreach (var root in roots)
{
    Directory.CreateDirectory(root); await Git(root, "init", "--initial-branch=main");
    await Git(root, "config", "user.name", "Project plugins fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
    await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "one\n", token);
    await Git(root, "add", "."); await Git(root, "commit", "-m", "fixture baseline");
    await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "two\n", token);
}
var before = await Task.WhenAll(roots.Select(Fingerprint));
var a = Project.Create("Первый проект с длинным русским названием", roots[0]); var b = Project.Create("Второй проект", roots[1]);
Guid first = a.Id, second = b.Id;
var installer = new ProcessStartInfo("powershell.exe") { UseShellExecute = false };
foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "tests/ProjectPluginsSmoke/install-packages.ps1", "-ProjectId", first.ToString(),
    "-PackageDirectory", Path.GetFullPath("artifacts/project-owned-plugin"), "-InstalledDirectory", packages, "-Output", output }) installer.ArgumentList.Add(argument);
using (var process = Process.Start(installer)!) { await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Explicit plugin installer failed"); }
await Package("owned-dependent-proof", "Допустимая зависимость внутри проекта", ["owned-proof"]);
await File.WriteAllTextAsync(Path.Combine(packages, "owned-dependent-proof", PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = first }), token);
await Package("foreign-dependent-proof", "Зависимость от другого проекта запрещена", ["owned-proof"]);
await File.WriteAllTextAsync(Path.Combine(packages, "foreign-dependent-proof", PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = second }), token);
await Package("global-dependent-proof", "Общий пакет не может зависеть от проектного", ["owned-proof"]);
await Package("broken-binding-proof", "Некорректная привязка должна блокировать загрузку", []);
await File.WriteAllTextAsync(Path.Combine(packages, "broken-binding-proof", PluginInstallation.FileName), "{}", token);
await Package("directory-binding-proof", "Каталог вместо привязки не означает общий пакет", []);
Directory.CreateDirectory(Path.Combine(packages, "directory-binding-proof", PluginInstallation.FileName));
await using (var app = Build())
{
    await app.Services.InitializeGitWorkspaceRegistryAsync(token);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!db.Database.HasPendingModelChanges(), "Migration snapshot drift"); await db.Database.MigrateAsync(token);
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); await projects.AddAsync(a, token); await projects.AddAsync(b, token);
    }
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var initial = await Read(http, first);
    Check(Info(initial, "owned-proof").GetProperty("enabled").GetBoolean(), "Owner cannot use installed package");
    Check(Info(initial, "owned-dependent-proof").GetProperty("enabled").GetBoolean(), "Same-owner dependency refused");
    Check(!Info(initial, "global-dependent-proof").GetProperty("available").GetBoolean(), "Global package loaded project-only dependency");
    Check(!Info(await Read(http, second), "foreign-dependent-proof").GetProperty("available").GetBoolean(), "Cross-owner dependency loaded");
    Check(!(await Read(http, second)).GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "owned-proof"), "Another project sees an owned package");
    Check(Info(initial, "global-proof").GetProperty("enabled").GetBoolean() && Info(await Read(http, second), "global-proof").GetProperty("enabled").GetBoolean(), "Explicit global installation lost global scope");
    var catalog = await http.GetFromJsonAsync<JsonElement>("/api/plugins", token);
    Check(catalog.GetProperty("plugins").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "owned-proof").GetProperty("ownerProjectId").GetGuid() == first, "Global catalog lost installed ownership");
    Check(!catalog.GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "broken-binding-proof"), "Invalid binding fell back to global");
    Check(catalog.GetProperty("errors").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "broken-binding-proof"), "Invalid binding has no visible diagnosis");
    Check(!catalog.GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "directory-binding-proof") &&
        catalog.GetProperty("errors").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "directory-binding-proof"), "Directory metadata fell back to global scope");
    var ownership = app.Services.GetRequiredService<IPluginProjectScope>();
    Check(ownership.Allows("owned-proof", first) && !ownership.Allows("owned-proof", second) && !ownership.Allows("missing", first), "Background scope capability incorrect");
    var ownerPath = $"/api/plugins/owned-proof/projects/{first}";
    Check((await http.GetAsync(ownerPath + "/state", token)).IsSuccessStatusCode, "Owned GET refused");
    Check((await http.PostAsync(ownerPath + "/action", null, token)).IsSuccessStatusCode, "Owned POST refused");
    foreach (var path in new[] { $"/api/plugins/owned-proof/projects/{second}/state", "/api/plugins/owned-proof/unscoped" })
        Check((await http.GetAsync(path, token)).StatusCode == HttpStatusCode.Forbidden, "Foreign/unscoped owned endpoint executed");
    Check((await http.PostAsync($"/api/plugins/owned-proof/projects/{second}/action", null, token)).StatusCode == HttpStatusCode.Forbidden, "Foreign mutation executed");
    Check((await http.PostAsJsonAsync(Setting(second, "owned-proof"), new { enabled = true }, token)).StatusCode == HttpStatusCode.Forbidden, "Foreign project claimed installed package");
    Check((await http.GetFromJsonAsync<JsonElement>(ownerPath + "/state", token)).GetProperty("calls").GetInt32() == 1, "Rejected request reached package handler");
    await Set(http, first, "owned-proof", false);
    Check((await http.GetAsync(ownerPath + "/state", token)).StatusCode == HttpStatusCode.Forbidden, "Owned package ignores project disable");
    await Set(http, first, "owned-proof", true);
    Check(Info(initial, "git-changes").GetProperty("enabled").GetBoolean(), "Existing projects must default to enabled");
    Check(!Info(initial, "disabled-proof").GetProperty("available").GetBoolean(), "Global disabled must be unavailable");
    Check((await http.PostAsJsonAsync(Setting(first, "disabled-proof"), new { enabled = true }, token)).StatusCode == HttpStatusCode.Conflict, "Project enabled a globally disabled package");
    Check((await http.GetAsync($"/api/plugins/projects/{Guid.NewGuid()}", token)).StatusCode == HttpStatusCode.NotFound, "Unknown project accepted");
    Check((await http.PostAsJsonAsync(Setting(first, "missing-proof"), new { enabled = false }, token)).StatusCode == HttpStatusCode.NotFound, "Unknown plugin setting accepted");
    using (var request = new HttpRequestMessage(HttpMethod.Post, Setting(first, "git-changes")) { Content = JsonContent.Create(new { enabled = false }) })
    {
        request.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(request, token);
        Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin setting mutation accepted");
    }
    var disabled = await Set(http, first, "git-changes", false);
    Check(!Info(disabled, "git-changes").GetProperty("configuredEnabled").GetBoolean(), "Disable receipt incorrect");
    Check(!Info(disabled, "dependent-proof").GetProperty("enabled").GetBoolean() && Info(disabled, "dependent-proof").GetProperty("configuredEnabled").GetBoolean(), "Dependency disable lost desired state or stayed active");
    Check(Info(await Read(http, second), "git-changes").GetProperty("enabled").GetBoolean(), "Project isolation broken");
    foreach (var id in new[] { "git-changes", "git-commit", "git-worktrees" })
    {
        await Set(http, first, id, false);
        var action = id == "git-worktrees" ? "branches" : "state";
        using var get = await http.GetAsync($"/api/plugins/{id}/projects/{first}/{action}?directory={Uri.EscapeDataString(roots[0])}", token);
        Check(get.StatusCode == HttpStatusCode.Forbidden && (await get.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("code").GetString() == "PluginDisabledForProject", "Direct disabled read executed: " + id);
        var path = $"/api/plugins/{id}/projects/{first}/";
        object body = id switch
        {
            "git-changes" => new { requestId = Guid.NewGuid(), directory = roots[0], expectedToken = "not-read", action = "stage", fileId = "file", expectedVersion = (object?)null },
            "git-commit" => new { requestId = Guid.NewGuid(), directory = roots[0], expectedToken = "not-read", message = "must not run" },
            _ => new { requestId = Guid.NewGuid(), mode = "new", branch = "must-not-exist", directoryName = "must-not-exist", startCommit = new string('0', 40) },
        };
        using var post = await http.PostAsJsonAsync(path + (id == "git-changes" ? "index" : id == "git-commit" ? "commit" : "create"), body, token);
        Check(post.StatusCode == HttpStatusCode.Forbidden, "Direct disabled mutation executed: " + id);
        using var other = await http.GetAsync($"/api/plugins/{id}/projects/{second}/{action}?directory={Uri.EscapeDataString(roots[1])}", token);
        Check(other.IsSuccessStatusCode, "Other project operation blocked: " + id);
    }
    await File.WriteAllTextAsync(Path.Combine(output, "fixture.json"), JsonSerializer.Serialize(new { url = app.Urls.Single(), first, second, directories = roots }), token);
    if (args.Contains("--browser") || args.Contains("--settings-ui"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var arg in new[] { args.Contains("--settings-ui") ? "tests/ProjectPluginsSmoke/settings-browser.mjs" : "tests/ProjectPluginsSmoke/browser.mjs", app.Urls.Single(), first.ToString(), second.ToString(), roots[0], roots[1], output }) start.ArgumentList.Add(arg);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome project settings failed");
    }
    // Leave a persisted disabled preference to verify a real host restart, not just a new DbContext.
    await Set(http, first, "git-changes", false);
    await app.StopAsync(token);
}
await using (var app = Build())
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    Check(!Info(await Read(http, first), "git-changes").GetProperty("enabled").GetBoolean(), "Restart lost project preference");
    Check(Info(await Read(http, second), "git-changes").GetProperty("enabled").GetBoolean(), "Restart lost isolation");
    Check(Info(await Read(http, first), "owned-proof").GetProperty("enabled").GetBoolean(), "Restart lost installed owner");
    Check((await http.GetAsync($"/api/plugins/owned-proof/projects/{second}/state", token)).StatusCode == HttpStatusCode.Forbidden, "Restart lost owned endpoint guard");
    var enabled = await Set(http, first, "git-changes", true);
    Check(Info(enabled, "git-changes").GetProperty("enabled").GetBoolean() && Info(enabled, "dependent-proof").GetProperty("enabled").GetBoolean(), "Re-enable did not restore dependency");
    using var state = await http.GetAsync($"/api/plugins/git-changes/projects/{first}/state?directory={Uri.EscapeDataString(roots[0])}", token);
    Check(state.IsSuccessStatusCode, "Re-enabled endpoint did not work immediately");
    await app.StopAsync(token);
}
var after = await Task.WhenAll(roots.Select(Fingerprint));
Check(before.SequenceEqual(after), "Settings changed Git data, refs, index or config");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, http = true, sqlite = true, restart = true, twoProjects = true, dependency = true, globalGuard = true, explicitPackageInstallation = true, installedProjectOwnership = true, foreignAndUnscopedHandlersBlocked = true, invalidBindingFailClosed = true, gitUnchanged = true, browser = args.Contains("--browser") || args.Contains("--settings-ui"), settingsUi = args.Contains("--settings-ui") }), token);
Console.WriteLine("PASS project plugin enablement: defaults, isolation, persisted immediate API guards, dependency/global/Origin guards, restart/re-enable, Git unchanged. " + output);

WebApplication Build()
{
    var database = Path.Combine(output, "test.db"); var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
    builder.Configuration["GitLabComments:DataDirectory"] = Path.Combine(output, "gitlab-comments-data");
    builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(output, "worktree-removal-queue");
    builder.Services.RemoveAll<IHostedService>();
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var plugins = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
    // Retain IsolatedPluginLifetime: private workers are managed by the actual package host.
    var app = builder.Build();
    app.MapProjectEndpoints(); app.MapApplicationEndpoints(); app.MapStageAutomationEndpoints();
    app.MapRepositoryGitEndpoints(); app.MapRepositoryWorkspaceEndpoints(); app.MapRepositoryReviewEndpoints(); plugins.Map(app);
    app.MapGet("/api/processes", () => Array.Empty<object>());
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
    app.MapGet("/api/opencode/status", () => new { state = "Connected" });
    app.MapGet("/api/opencode/models", () => Array.Empty<object>());
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : (IResult)Results.File(Path.Combine(ui, "index.html"), "text/html"));
    return app;
}
async Task Package(string id, string name, string[] dependencies)
{
    var path = Path.Combine(packages, id); Directory.CreateDirectory(path);
    await File.WriteAllTextAsync(Path.Combine(path, "plugin.json"), JsonSerializer.Serialize(new { id, name, version = "1.0.0", apiVersion = 1, contributions = Array.Empty<object>(), dependencies }), token);
}
static string Setting(Guid project, string id) => $"/api/plugins/projects/{project}/{id}/enabled";
async Task<JsonElement> Read(HttpClient http, Guid id) => await http.GetFromJsonAsync<JsonElement>($"/api/plugins/projects/{id}", token);
async Task<JsonElement> Set(HttpClient http, Guid project, string id, bool enabled)
{
    using var response = await http.PostAsJsonAsync(Setting(project, id), new { enabled }, token); response.EnsureSuccessStatusCode();
    return await response.Content.ReadFromJsonAsync<JsonElement>(token);
}
static JsonElement Info(JsonElement catalog, string id) => catalog.GetProperty("plugins").EnumerateArray().Single(item => item.GetProperty("id").GetString() == id);
async Task<string> Fingerprint(string directory) => string.Join("\n", await Git(directory, "rev-parse", "HEAD"), await Git(directory, "status", "--porcelain=v1"),
    await Git(directory, "show-ref"), await Git(directory, "config", "--local", "--list"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(directory, ".git", "index"), token))));
async Task<string> Git(string directory, params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stderr); return (await stdout).TrimEnd();
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
