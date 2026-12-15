using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Host;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.GitChangesPlugin;
using ModuleContracts.Sessions;
using ModuleContracts.Plugins;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Contains("--browser")) throw new NotSupportedException("The old built-in Remarks/browser fixture is obsolete after plugin extraction. See tests/RepositoryWorkspaceSmoke/README.md; this direct-owner fixture is not a real isolated plugin UI host.");
var output = Path.GetFullPath(Path.Combine("artifacts", "repository-workspace", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
if (args.Length == 2 && args[0] == "--inspect-native") { await RealReviewCheck.InspectAsync(Path.GetFullPath(args[1]), token); return; }
if (args.Length > 0 && args[0] == "--native-live") { await RealReviewCheck.RunAsync(output, args.ElementAtOrDefault(1), token); return; }
if (args.Contains("--review-wire-only")) { await ReviewNativeChecks.RunAsync(token); return; }
var repository = Path.Combine(output, "репозиторий & основной"); Directory.CreateDirectory(repository);
var worktree = Path.Combine(output, "worktree с пробелами & #");
var foreign = Path.Combine(output, "foreign"); Directory.CreateDirectory(foreign);
var origin = Path.Combine(output, "origin.git"); Directory.CreateDirectory(origin);
await Git(repository, "init", "--initial-branch=main");
await Git(repository, "config", "user.name", "Workspace fixture"); await Git(repository, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(repository, "пример.ts"), "export const value = 1;\n", token);
await Git(repository, "add", "."); await Git(repository, "commit", "-m", "base");
await Git(origin, "init", "--bare", "--initial-branch=main"); await Git(origin, "fetch", repository, "+refs/heads/main:refs/heads/main");
await Git(repository, "remote", "add", "origin", origin); await Git(repository, "fetch", "origin", "+refs/heads/main:refs/remotes/origin/main");
await Git(repository, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", "feature/длинное-русское-описание-рабочей-копии-для-проверки-переносов", worktree, "main");
await File.WriteAllTextAsync(Path.Combine(worktree, "пример.ts"), "export const value = 2;\n", token);
await File.WriteAllTextAsync(Path.Combine(repository, "пример.ts"), "export const value = 4;\n", token);
await Git(repository, "add", "пример.ts");
await File.WriteAllTextAsync(Path.Combine(repository, "пример.ts"), "export const value = 3;\n", token);
Directory.CreateDirectory(Path.Combine(worktree, "nested"));
await Git(foreign, "init", "--initial-branch=main");
var beforeHead = await Git(repository, "rev-parse", "HEAD");
var beforeIndex = await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "index"), token);
var beforeConfig = await File.ReadAllTextAsync(Path.Combine(repository, ".git", "config"), token);
var database = Path.Combine(output, "test.db");
var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Configuration["GitChanges:DataDirectory"] = Path.Combine(output, "git-changes-data");
builder.Configuration["Plugins:DataDirectory"] = Path.Combine(output, "plugin-data");
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database);
// Explicit direct-owner regression fixture, not installation or collectible-runtime proof.
builder.Services.AddSingleton<RepositoryReviewPersistence>();
builder.Services.AddScoped<RepositoryReviewDbContext>(provider => { var store = provider.GetRequiredService<RepositoryReviewPersistence>(); store.DemandReady(); return store.Open(); });
builder.Services.AddScoped<RepositoryReviewService>(); builder.Services.AddScoped<RepositoryReviewRunner>();
builder.Services.AddHostedService<RepositoryReviewStartup>();
builder.Services.AddScoped<TodoGraph.Api.Worktrees.RepositoryWorkspaceService>();
builder.Services.AddSingleton<ReviewFixtureAgent>();
builder.Services.AddSingleton<IChatSessions>(provider => provider.GetRequiredService<ReviewFixtureAgent>());
builder.Services.AddSingleton<IReadOnlyChatRuns>(provider => provider.GetRequiredService<ReviewFixtureAgent>());
builder.Services.AddScoped<IPluginProjectContext, ReviewFixtureProjects>();
builder.Services.AddSingleton<ReviewFixtureAdmission>();
builder.Services.AddSingleton<IPluginProjectScope>(provider => provider.GetRequiredService<ReviewFixtureAdmission>());
builder.Services.AddSingleton<IPluginProjectSettings>(provider => provider.GetRequiredService<ReviewFixtureAdmission>());
builder.Services.AddSingleton<IPluginProjectAvailability>(provider => provider.GetRequiredService<ReviewFixtureAdmission>());
var assignedImport = new ReviewFixtureSnapshots(); builder.Services.AddSingleton<IPluginImportSnapshots>(assignedImport);
await using var app = builder.Build(); app.MapRepositoryGitEndpoints(); app.MapRepositoryReviewEndpoints(); app.MapRepositoryWorkspaceEndpoints();
new ChangesPlugin().MapEndpoints(app.MapGroup("/api/plugins/git-changes"));
await app.Services.InitializeGitWorkspaceRegistryAsync(token);
Guid projectId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
    var project = Project.Create("Репозиторий без задач и процесса", repository); projectId = project.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    assignedImport.Assign(await new TodoGraph.Api.RepositoryReviews.LegacyRepositoryReviewMigration(db).ExportAsync(token));
}
app.MapGet("/api/projects", async (IProjectRepository projects) => await projects.ListAsync(token));
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<object>(), nextNotificationsBefore = (string?)null });
app.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/reviewer", name = "Fixture reviewer", providerId = "fixture", variants = Array.Empty<string>() } });
app.MapGet("/api/{**unknown}", () => Results.NotFound());
var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
app.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html"));
await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
var path = $"/api/projects/{projectId}/git";
var inventory = await http.GetAsync(path + "/worktrees", token); Check(inventory.IsSuccessStatusCode && inventory.Headers.CacheControl?.NoStore == true, "Inventory no-store");
using (var json = JsonDocument.Parse(await inventory.Content.ReadAsStringAsync(token)))
{
    var trees = json.RootElement.GetProperty("worktrees"); Check(trees.GetArrayLength() == 2, "Native main + linked worktree, without associations");
    Check(trees.EnumerateArray().Any(tree => tree.GetProperty("isMainWorktree").GetBoolean() && tree.GetProperty("path").GetString() == repository), "Primary checkout");
    Check(trees.EnumerateArray().All(tree => tree.GetProperty("exists").GetBoolean()), "Exists");
}
async Task<GitDiffSnapshot> Diff(string directory, string? baseBranch)
{
    using var response = await http.GetAsync(path + "/diff?directory=" + Uri.EscapeDataString(directory) + (baseBranch is null ? "" : "&baseBranch=" + Uri.EscapeDataString(baseBranch)), token);
    Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true, "Diff GET");
    return (await response.Content.ReadFromJsonAsync<GitDiffSnapshot>(cancellationToken: token))!;
}
Check((await Diff(worktree, "main")) is { State: "Ready", OriginFetchedAt: null } linked && linked.Files.Single().Patch!.Contains("+export const value = 2;"), "Linked worktree Diff");
Check((await Diff(repository, "origin/main")) is { State: "Ready", OriginFetchedAt: null } primary && primary.Files.Single().Patch!.Contains("+export const value = 3;"), "Primary checkout Diff");
Check((await app.Services.GetRequiredService<IGitStatusReader>().ReadAsync(repository, repository, "main", false, token)).State == "ProjectCheckout", "Legacy task primary-checkout guard unchanged");
Check((await Diff(worktree, null)).State == "MissingBase", "No implicit main/HEAD/task base");
Check((await Diff(foreign, "main")).State == "WrongRepository", "Foreign repository denied");
Check((await Diff(Path.Combine(worktree, "nested"), "main")).State == "NotWorktree", "Nested path not a worktree root");
Check((await Diff(Path.Combine(output, "missing"), "main")).State == "MissingDirectory", "Missing directory explicit");
Check((await Diff(worktree, "--upload-pack=unsafe")).State == "MissingBase", "Bad base is not interpreted as an option");
using (var changes = await http.GetAsync(path + "/changes?directory=" + Uri.EscapeDataString(worktree) + "&comparison=Unstaged", token))
    Check(changes.IsSuccessStatusCode && (await changes.Content.ReadFromJsonAsync<GitDiffSnapshot>(cancellationToken: token)) is { State: "Ready", Comparison: "Unstaged" } local && local.Files.Single().Patch!.Contains("+export const value = 2;"), "HTTP changes without base");
using (var invalid = await http.GetAsync(path + "/changes?directory=" + Uri.EscapeDataString(worktree) + "&comparison=Base", token))
    Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Only local comparison values");
await LocalChangesChecks.RunAsync(output, app.Services.GetRequiredService<IGitWorktreeReader>(), token);
await RepositoryReviewChecks.RunAsync(http, projectId, worktree, app.Services, token);
await ReviewNativeChecks.RunAsync(token);
using (var foreignProject = await http.GetAsync($"/api/projects/{Guid.NewGuid()}/git/worktrees", token)) Check(foreignProject.StatusCode == HttpStatusCode.NotFound, "Project ownership");
using (var cross = new HttpRequestMessage(HttpMethod.Get, path + "/worktrees"))
{
    cross.Headers.Add("Origin", "https://untrusted.example"); using var result = await http.SendAsync(cross, token); Check(result.StatusCode == HttpStatusCode.Forbidden, "Same-origin guard");
}
using (var bad = await http.PostAsJsonAsync(path + "/diff/refresh", new { directory = worktree, baseBranch = "main", taskId = Guid.NewGuid() }, token)) Check(bad.StatusCode == HttpStatusCode.BadRequest, "No fake task in body");
using (var fetched = await http.PostAsJsonAsync(path + "/diff/refresh", new ReadRepositoryDiff(worktree, "main"), token))
    Check((await fetched.Content.ReadFromJsonAsync<GitDiffSnapshot>(cancellationToken: token)) is { State: "Ready", OriginFetchedAt: not null }, "Explicit fetch only");
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(!await db.ProcessRuns.AnyAsync(token) && !(await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!.Tasks.Any(), "No task or process invented");
}
Check(await Git(repository, "rev-parse", "HEAD") == beforeHead, "HEAD unchanged");
var afterIndex = await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "index"), token);
Check(beforeIndex.SequenceEqual(afterIndex), "Index unchanged");
Check(await File.ReadAllTextAsync(Path.Combine(repository, ".git", "config"), token) == beforeConfig, "Config and tracking unchanged");
Check(await File.ReadAllTextAsync(Path.Combine(repository, "пример.ts"), token) == "export const value = 3;\n" && await File.ReadAllTextAsync(Path.Combine(worktree, "пример.ts"), token) == "export const value = 2;\n", "Working files unchanged");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, projectId, repository, worktree, noTasksOrProcesses = true }), token);
await app.StopAsync(token); Console.WriteLine("PASS: repository/worktree HTTP + real Git + zero tasks/processes. Evidence: " + output);

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task<string> Git(string directory, params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(await stderr); return (await stdout).Trim();
}
