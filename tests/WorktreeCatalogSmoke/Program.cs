using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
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

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Contains("--launch-identity")) { await LaunchIdentityChecks.RunAsync(); return; }
if (args.Contains("--membership")) { await MembershipChecks.RunAsync(); return; }
if (args.Length == 3 && args[0] == "--profile-catalog")
{
    await CatalogReadProfile.RunAsync(args[1], args[2]);
    return;
}
var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-catalog", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(7)); var token = budget.Token;
var root = Path.Combine(output, "репозиторий & основной"); Directory.CreateDirectory(root);
await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Catalog fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "original\n", token); await Git(root, "add", ".");
await Git(root, "commit", "-m", "fixture baseline");
var clean = await Tree("clean", "feature/Вторая-ветка");
var branch = "feature/TRAVELLINE-34756-service-hours-prices-длинное-название-для-проверки-переносов";
var dirty = await Tree("dirty с пробелами & #", branch);
var missing = await Tree("missing", "feature/нет-каталога"); Directory.Move(missing, missing + "-relocated");
var detached = Path.Combine(output, "detached"); await Git(root, "worktree", "add", "--detach", detached, "HEAD");
File.Move(Path.Combine(dirty, "file.txt"), Path.Combine(dirty, "новое имя.txt")); await Git(dirty, "add", "-A");
Directory.CreateDirectory(Path.Combine(dirty, "untracked")); await File.WriteAllTextAsync(Path.Combine(dirty, "untracked", "one.txt"), "one", token); await File.WriteAllTextAsync(Path.Combine(dirty, "untracked", "two.txt"), "two", token);
var beforeHead = await Git(root, "rev-parse", "HEAD"); var beforeIndex = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token);
var beforeConfig = await File.ReadAllTextAsync(Path.Combine(root, ".git", "config"), token);
var dirtyGitDir = (await Git(dirty, "rev-parse", "--absolute-git-dir")).Trim(); var dirtyIndex = await File.ReadAllBytesAsync(Path.Combine(dirtyGitDir, "index"), token);
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "test.db")).AddGitWorkspaces().AddGitWorkspaceRegistry(Path.Combine(output, "test.db"));
await using var app = builder.Build(); app.MapRepositoryGitEndpoints();
app.MapGet("/api/projects", async (IProjectRepository projects) => (await projects.ListAsync(token)).Select(ProjectDto.From));
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
app.MapGet("/api/opencode/status", () => new { state = "Connected" });
var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) }); app.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html"));
await app.Services.InitializeGitWorkspaceRegistryAsync(token);
Guid projectId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
    var project = Project.Create("Каталог worktree", root); projectId = project.Id; await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
}
var reader = app.Services.GetRequiredService<IGitWorktreeSummaryReader>();
var first = reader.ReadAsync(root, token); var second = reader.ReadAsync(root, token); var observations = await Task.WhenAll(first, second);
Check(ReferenceEquals(observations[0], observations[1]), "Concurrent repository reads were not coalesced");
var snapshot = observations[0]; Check(snapshot.Worktrees.Count == 5, "Inventory lost entries");
await TargetedWorktreeChecks.RunAsync(output, reader, snapshot, dirty, clean, detached, missing, token);
var dirtyRow = snapshot.Worktrees.Single(x => x.Path == dirty); Check(dirtyRow.Summary.State == "Ready" && dirtyRow.Summary.IsDirty == true && dirtyRow.Summary.ChangedFileCount == 3, "Rename or untracked file count wrong");
var cleanRow = snapshot.Worktrees.Single(x => x.Path == clean); Check(cleanRow.Summary.IsDirty == false && cleanRow.Summary.UpstreamState == "None" && cleanRow.Summary.Ahead is null && cleanRow.Summary.Behind is null, "No upstream was treated as ahead=0");
Check(cleanRow.Summary.LastCommitAt is not null && cleanRow.Head == beforeHead, "Commit metadata absent");
Check(snapshot.Worktrees.Single(x => x.Path == missing).Summary.Accessible == false, "Missing registration hidden or marked available");
Check(snapshot.Worktrees.Single(x => x.Path == detached).Summary.UpstreamState == "Detached", "Detached guessed upstream");
var longDirectory = Path.Combine(dirty, new string('a', 70), new string('b', 70), new string('c', 70));
Directory.CreateDirectory(longDirectory); var longFile = Path.Combine(longDirectory, "long-untracked.txt");
await File.WriteAllTextAsync(longFile, "long path", token);
Check(longFile.Length > 260 && (await reader.ReadAsync(root, token)).Worktrees.Single(x => x.Path == dirty).Summary.ChangedFileCount == 4,
    "Long path produced a partial or fabricated status");
File.Delete(longFile);
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel(); var survivor = reader.ReadAsync(root, token);
    try { await reader.ReadAsync(root, cancelled.Token); throw new Exception("Cancelled observer completed"); } catch (OperationCanceledException) { }
    Check((await survivor).Worktrees.Single(x => x.Path == dirty).Summary.ChangedFileCount == 3, "Departing observer cancelled shared read");
}
var unborn = Path.Combine(output, "unborn"); Directory.CreateDirectory(unborn); await Git(unborn, "init", "--initial-branch=main");
var initial = (await reader.ReadAsync(unborn, token)).Worktrees.Single(); Check(initial.Head is null && initial.Summary.UpstreamState == "Unborn" && initial.Summary.Ahead is null, "Unborn HEAD fabricated a commit or upstream count");
var targetedInitial = await reader.ReadWorktreeAsync(unborn, unborn, token);
Check(targetedInitial.Head is null && targetedInitial.Summary.UpstreamState == "Unborn", "Targeted observer fabricated an unborn HEAD");
try { await reader.ReadWorktreeAsync(unborn, dirty, token); throw new Exception("Targeted observer accepted a worktree of another repository"); }
catch (ArgumentException) { }
var parser = typeof(GitWorkspacesModule).Assembly.GetType("GitWorkspaces.GitWorktreeSummaryReader")!;
var counts = parser.GetMethod("ParseCounts", BindingFlags.NonPublic | BindingFlags.Static)!;
Check(((ValueTuple<long, long>)counts.Invoke(null, ["+3 -7"])!) == (3L, 7L), "Ahead/behind direction reversed");
foreach (var text in new[] { "-3 +7", "+x -2", "+2 -1 extra", "+-2 -1" })
{ try { counts.Invoke(null, [text]); throw new Exception("Malformed counters accepted"); } catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { } }
var parse = parser.GetMethod("ParseStatus", BindingFlags.NonPublic | BindingFlags.Static)!;
var parsed = (ValueTuple<Dictionary<string, string>, int, bool>)parse.Invoke(null, ["# branch.oid abc\0# branch.head feature/test\0# branch.upstream other/topic\0# branch.ab +3 -7\0" +
    "2 R. N... 100644 100644 100644 a b R100 new name\0? old name with newline\n\0? untracked/file\0u UU N... conflict\0", ""])!;
Check(parsed.Item2 == 3 && parsed.Item3 && parsed.Item1["branch.upstream"] == "other/topic", "Porcelain-v2 rename source was counted as another changed file");
try { parse.Invoke(null, ["# branch.oid abc\0# branch.head main\0", "warning: could not open directory: Filename too long"]); throw new Exception("Partial status accepted as clean"); }
catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { }
await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
var path = $"/api/projects/{projectId}/git/worktrees";
using (var detailed = await http.GetAsync(path + "?details=true", token)) { Check(detailed.IsSuccessStatusCode, await detailed.Content.ReadAsStringAsync(token)); }
using (var lightweight = await http.GetAsync(path, token)) Check(lightweight.IsSuccessStatusCode, "Legacy lightweight inventory broke");
Directory.CreateDirectory(Path.Combine(root, "nested"));
foreach (var invalid in new[] { missing, Path.Combine(root, "nested"), unborn, "relative/path" })
{
    using var response = await http.PostAsJsonAsync(path + "/open-folder", new { directory = invalid }, token);
    Check(response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotImplemented, "Invalid folder dispatched Explorer: " + invalid);
}
using (var unknownField = await http.PostAsJsonAsync(path + "/open-folder", new { directory = clean, force = true }, token))
    Check(unknownField.StatusCode == HttpStatusCode.BadRequest, "Explorer accepted unknown mutation fields");
using (var unknownProject = await http.GetAsync($"/api/projects/{Guid.NewGuid()}/git/worktrees?details=true", token))
    Check(unknownProject.StatusCode == HttpStatusCode.NotFound, "Missing project did not return 404");
using (var crossOrigin = new HttpRequestMessage(HttpMethod.Post, path + "/open-folder") { Content = JsonContent.Create(new { directory = clean }) })
{ crossOrigin.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(crossOrigin, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin Explorer dispatch allowed"); }
if (args.Contains("--explorer") && OperatingSystem.IsWindows())
{
    using var response = await http.PostAsJsonAsync(path + "/open-folder", new { directory = clean }, token); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
}
if (args.Contains("--browser"))
{
    var start = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var arg in new[] { "tests/WorktreeCatalogSmoke/browser.mjs", app.Urls.Single(), projectId.ToString(), output, clean, dirty, beforeHead }) start.ArgumentList.Add(arg);
    using var process = System.Diagnostics.Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Catalog visible Chrome failed");
}
var afterIndex = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token);
var afterDirtyIndex = await File.ReadAllBytesAsync(Path.Combine(dirtyGitDir, "index"), token);
Check(await Git(root, "rev-parse", "HEAD") == beforeHead && beforeIndex.SequenceEqual(afterIndex) && beforeConfig == await File.ReadAllTextAsync(Path.Combine(root, ".git", "config"), token), "Reads changed HEAD/index/config");
Check(dirtyIndex.SequenceEqual(afterDirtyIndex), "Status rewrote the worktree index");
Check(await File.ReadAllTextAsync(Path.Combine(dirty, "untracked", "one.txt"), token) == "one", "Working files changed");
Check(string.IsNullOrWhiteSpace(await Git(root, "for-each-ref", "--format=%(upstream)", "refs/heads/")), "Fixture acquired upstream/tracking");
await BatchedIdentityChecks.RunAsync(output, root, reader, token);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, projectId, nativeSnapshot = snapshot, noTrackingChanges = true,
    upstreamCoverage = "production parser with controlled +3/-7; fixture branches deliberately have no upstream; installed native comparison verified separately" }), token);
await app.StopAsync(token); Console.WriteLine("PASS catalog: native Git/HTTP, bounded coalesced reads, dirty/clean/rename/untracked/detached/missing/unborn, nullable upstream, commit dates, production parser direction, Explorer guards; immutable Git/index/config/files. " + output);

async Task<string> Tree(string name, string branchName)
{ var directory = Path.Combine(output, name); await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", branchName, directory, "main"); return directory; }
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task<string> Git(string directory, params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in args) start.ArgumentList.Add(arg); using var process = System.Diagnostics.Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new Exception(string.Join(' ', args) + ": " + await error); return (await output).Trim();
}
