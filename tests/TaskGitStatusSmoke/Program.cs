using System.Diagnostics;
using Process = System.Diagnostics.Process;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.FileComments;
using GitWorkspaces;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Contains("--profile-diff")) { await DiffLoadingProfile.RunAsync(); return; }
if (args.Contains("--profile-diff-fixture")) { await DiffLoadingProfile.RunFixtureAsync(); return; }
var root = Path.GetFullPath(Path.Combine("artifacts", "task-git-status", Guid.NewGuid().ToString("N")));
var seed = Path.Combine(root, "seed"); var origin = Path.Combine(root, "origin.git");
var repository = Path.Combine(root, "project"); var worktree = Path.Combine(root, "рабочая папка задачи");
Directory.CreateDirectory(seed); Directory.CreateDirectory(origin); Directory.CreateDirectory(repository);
if (args.Contains("--comments-browser") && (!args.Contains("--diff") || !args.Contains("--comments")))
    throw new ArgumentException("Use --diff --comments --comments-browser for the saved whole-file comment E2E.");
if (args.Contains("--panes-browser") && !args.Contains("--diff")) throw new ArgumentException("Use --diff --panes-browser for the Diff pane E2E.");
if (args.Contains("--inline-browser") && !args.Contains("--diff")) throw new ArgumentException("Use --diff --inline-browser for inline comment E2E.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--comments-browser") || args.Contains("--inline-browser") ? 8 : 5)); var token = deadline.Token;
if (args.Contains("--diff")) InlineValidatorChecks.Run();
await Git(seed, "init", "--initial-branch=main");
await Git(seed, "config", "user.name", "TodoGraph fixture"); await Git(seed, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(seed, "shared.txt"), "common\n");
await File.WriteAllTextAsync(Path.Combine(seed, "rename.txt"), "rename content\nunchanged second line\n");
await File.WriteAllTextAsync(Path.Combine(seed, "deleted.txt"), "deleted content\n");
await File.WriteAllTextAsync(Path.Combine(seed, "-восстановленный & файл.txt"), "original restored-path content\n");
await File.WriteAllTextAsync(Path.Combine(seed, ".gitignore"), "ignored-*.txt\n");
await Git(seed, "add", "."); await Git(seed, "commit", "-m", "initial");
await Git(seed, "switch", "--no-track", "-c", "feature/base");
await File.WriteAllTextAsync(Path.Combine(seed, "base.txt"), "base\n");
await Git(seed, "add", "."); await Git(seed, "commit", "-m", "base"); var oldBase = await Git(seed, "rev-parse", "HEAD");
await Git(seed, "switch", "--no-track", "-c", "task/source");
await File.WriteAllTextAsync(Path.Combine(seed, "shared.txt"), "task change\n");
await Git(seed, "add", "."); await Git(seed, "commit", "-m", "task one");
await File.WriteAllTextAsync(Path.Combine(seed, "task.txt"), "task two\n");
await Git(seed, "mv", "rename.txt", "переименованный & файл.txt");
File.Delete(Path.Combine(seed, "deleted.txt"));
File.Delete(Path.Combine(seed, "-восстановленный & файл.txt"));
await Git(seed, "add", "."); await Git(seed, "commit", "-m", "task two"); var taskHead = await Git(seed, "rev-parse", "HEAD");
await Git(seed, "switch", "feature/base");
await File.WriteAllTextAsync(Path.Combine(seed, "shared.txt"), "remote change\n");
await Git(seed, "add", "."); await Git(seed, "commit", "-m", "new origin base"); var newBase = await Git(seed, "rev-parse", "HEAD");
// Populate a disposable bare origin through fetch, never push or publish user commits.
await Git(origin, "init", "--bare", "--initial-branch=main");
await Git(origin, "fetch", seed, "+refs/heads/*:refs/heads/*");
await Git(origin, "update-ref", "refs/heads/feature/base", oldBase);
await Git(repository, "init", "--initial-branch=initial-checkout");
await Git(repository, "remote", "add", "origin", origin);
await Git(repository, "fetch", "origin", "+refs/heads/*:refs/remotes/origin/*");
await Git(repository, "switch", "--no-track", "-c", "main", "origin/main");
await Git(repository, "config", "user.name", "TodoGraph fixture"); await Git(repository, "config", "user.email", "fixture@example.invalid");
await Git(repository, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", "task/actual", worktree, "origin/task/source");

var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
builder.Services.AddGitWorkspaces();
builder.Services.AddGitWorkspaceRegistry(Path.Combine(root, "test.db"));
builder.Services.AddScoped<TaskFileCommentService>();
builder.Services.AddScoped<TaskFileReviewService>();
builder.Services.AddSingleton<TodoGraph.Api.OpenCode.ProcessRunCancellation>();
await using var app = builder.Build(); app.MapTaskGitEndpoints(); app.MapTaskGitRegistryEndpoints(); app.MapTaskGitCreationEndpoints(); app.MapTaskFileCommentEndpoints();
await app.Services.InitializeGitWorkspaceRegistryAsync(token);
Guid projectId, taskId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "Migration snapshot matches runtime model");
    var process = TodoGraph.Domain.Processes.Process.Create("Git fixture", "Подготовить рабочую папку");
    process.SetOpenCodeProfile("fixture/model", "No native agent", null); process.Blocks[0].AddStage("Дальнейшая работа");
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
    var project = Project.Create("Изолированная Git-проверка", repository); projectId = project.Id;
    var task = project.CreateTask("Задача с фактическим worktree и пустыми legacy-полями", []); taskId = task.Id;
    task.SetTaskContext(null, "feature/base"); task.StartProcess(process);
    task.CompleteCurrentProcessStage(new(null, null, null, "Рабочая папка подготовлена", null) { WorkingDirectory = worktree });
    Check(task.WorktreePath is null && task.WorktreeBranch is null, "Legacy fields intentionally absent");
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
}
app.MapGet("/api/projects", async (IProjectRepository projects) => await projects.ListAsync(token));
app.MapGet("/api/projects/{project:guid}/tasks", async (Guid project, IProjectRepository projects) =>
    (await projects.GetByIdAsync(project, token))!.Tasks.Select(task => ProjectTaskDto.From(project, task)));
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}", async (Guid project, Guid task, IProjectRepository projects) =>
    ProjectTaskDto.From(project, (await projects.GetByIdAsync(project, token))!.Tasks.Single(item => item.Id == task)));
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/process-run", async (Guid project, Guid task, ProcessRunHandler handler) => await handler.GetAsync(project, task, token));
app.MapGet("/api/processes", async (IProcessRepository processes) => (await processes.ListAsync(token)).Select(ProcessDto.From));
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<object>(), nextNotificationsBefore = (string?)null });
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/application", () => new { taskId, taskLabel = "Git fixture", worktreePath = worktree,
    profile = new { services = Array.Empty<object>(), version = "v1", startComponents = Array.Empty<object>() }, services = Array.Empty<object>(), canStart = false, canStop = false, observedAt = DateTimeOffset.UtcNow });
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/analyses", () => new { items = Array.Empty<object>(), nextCursor = (string?)null });
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/supplements", () => new { items = Array.Empty<object>(), nextCursor = (string?)null });
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/timeline", () => new { items = Array.Empty<object>(), nextCursor = (string?)null });
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/process-run/history", () => Array.Empty<object>());
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/process-runs/{run:guid}/artifact-comments", () => Array.Empty<object>());
app.MapGet("/api/{**unknown}", () => Results.NotFound());
var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
app.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html"));
await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
var path = $"/api/projects/{projectId}/tasks/{taskId}/git";
async Task<GitStatusSnapshot> Snapshot(bool fetch = false)
{
    using var response = fetch ? await http.PostAsJsonAsync(path + "/fetch", new { }, token) : await http.GetAsync(path, token);
    Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true, "Task scoped no-store Git API");
    return (await response.Content.ReadFromJsonAsync<GitStatusSnapshot>(cancellationToken: token))!;
}
var reader = app.Services.GetRequiredService<IGitStatusReader>();
var initial = await Snapshot();
Check(initial.State == "Ready" && initial.Branch == "task/actual" && initial.WorktreePath == worktree && initial.OriginBaseRef == "origin/feature/base", "Actual worktree/branch and dynamic origin base, not legacy fields/main");
Check(initial.Ahead == 2 && initial.Behind == 0 && initial.OriginFetchedAt is null && !initial.IsDirty, "Local remote tracking is not presented as fresh");
var beforeHead = await Git(worktree, "rev-parse", "HEAD"); var mainRef = await Git(repository, "rev-parse", "origin/main");
var fetchHead = await File.ReadAllTextAsync(Path.Combine(repository, ".git", "FETCH_HEAD"), token);
await Git(origin, "update-ref", "refs/heads/feature/base", newBase);
await Git(origin, "update-ref", "refs/heads/main", newBase);
Check((await Snapshot()).Behind == 0, "GET does not fetch or change origin refs");
var fetched = await Snapshot(true);
Check(fetched.Ahead == 2 && fetched.Behind == 1 && fetched.OriginFetchedAt is not null && fetched.OriginError is null, "Explicit fetch sees changed origin base");
Check(await Git(worktree, "rev-parse", "HEAD") == beforeHead && await Git(repository, "rev-parse", "origin/main") == mainRef, "Fetch does not change HEAD or unrelated origin refs");
Check(await File.ReadAllTextAsync(Path.Combine(repository, ".git", "FETCH_HEAD"), token) == fetchHead, "FETCH_HEAD left untouched");
Check((await TryGit(worktree, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}")).Code != 0, "No upstream assigned");
Check((await Snapshot()).OriginFetchedAt == fetched.OriginFetchedAt, "Successful fetch timestamp survives reads");
await using (var restarted = new ServiceCollection().AddLogging().AddGitWorkspaces().BuildServiceProvider())
    Check((await restarted.GetRequiredService<IGitStatusReader>().ReadAsync(repository, worktree, "feature/base", false, token)).OriginFetchedAt is null, "Restart does not invent fetch freshness");
foreach (var baseName in new[] { "origin/feature/base", "refs/remotes/origin/feature/base", "refs/heads/feature/base" })
    Check((await reader.ReadAsync(repository, worktree, baseName, false, token)).OriginBaseRef == "origin/feature/base", "No duplicate origin prefix");
var missingBase = await reader.ReadAsync(repository, worktree, null, true, token);
Check(missingBase.Ahead is null && missingBase.OriginBaseRef is null && missingBase.OriginError is not null, "Missing base never silently becomes main");
var invalidBase = await reader.ReadAsync(repository, worktree, "--bad..base", true, token);
Check(invalidBase.OriginBaseRef is null && invalidBase.OriginError is not null, "Invalid ref rejected before fetch");
var absentBase = await reader.ReadAsync(repository, worktree, "feature/missing", false, token);
Check(absentBase.Ahead is null && absentBase.OriginError is not null, "Missing origin ref is not zero ahead/behind");
Check((await reader.ReadAsync(repository, null, null, false, token)).State == "NoDirectory", "No guessed project directory");
Check((await reader.ReadAsync(repository, Path.Combine(root, "missing"), null, false, token)).State == "MissingDirectory", "Missing directory explained");
var nonGit = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath(), "Temp", "opencode", "task-git-nonrepo-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(nonGit);
Check((await reader.ReadAsync(repository, nonGit, null, false, token)).State == "NotGit", "Non-Git directory explained");
Check((await reader.ReadAsync(repository, root, null, false, token)).State == "WrongRepository", "Ancestor checkout discovery cannot escape project ownership");
Check((await reader.ReadAsync(repository, repository, null, false, token)).State == "ProjectCheckout", "Main checkout is not a task worktree");
Check((await reader.ReadAsync(repository, seed, null, true, token)).State == "WrongRepository", "Foreign repository rejected before fetch");
var subdirectory = Path.Combine(worktree, "subdir"); Directory.CreateDirectory(subdirectory);
Check((await reader.ReadAsync(repository, subdirectory, "feature/base", false, token)).WorktreePath == worktree, "Nested working directory resolves to registered worktree root");
var untracked = Path.Combine(worktree, "новый файл.txt"); await File.WriteAllTextAsync(untracked, "new", token);
Check((await Snapshot()).IsDirty, "Untracked file detected"); File.Delete(untracked);
await File.WriteAllTextAsync(Path.Combine(worktree, "task.txt"), "staged\n", token); await Git(worktree, "add", "task.txt");
Check((await Snapshot()).IsDirty, "Staged changes detected");
await File.WriteAllTextAsync(Path.Combine(worktree, "task.txt"), "task two\n", token); await Git(worktree, "add", "task.txt");
await Git(worktree, "checkout", "--detach", taskHead); Check((await Snapshot()).Detached && (await Snapshot()).Branch is null, "Detached HEAD explicitly represented");
await Git(worktree, "switch", "task/actual");
Check((await TryGit(worktree, "rebase", "origin/feature/base")).Code != 0, "Owned fixture has a real rebase conflict");
var conflicted = await Snapshot(); Check(conflicted.HasConflicts && conflicted.Operation == "Rebase" && conflicted.IsDirty, "Real unresolved rebase/conflict state");
await Git(worktree, "rebase", "--abort");
await Git(repository, "remote", "set-url", "origin", Path.Combine(root, "missing-origin"));
var failedFetch = await Snapshot(true);
Check(failedFetch.State == "Ready" && failedFetch.OriginError is not null && failedFetch.OriginFetchedAt == fetched.OriginFetchedAt, "Fetch failure retains last successful date and explicit stale warning");
Check((await Snapshot()).OriginError is not null, "Polling does not hide a failed refresh");
await Git(repository, "remote", "set-url", "origin", origin); Check((await Snapshot(true)).OriginError is null, "Successful explicit refresh clears failure");
using (var crossOrigin = new HttpRequestMessage(HttpMethod.Post, path + "/fetch"))
{
    crossOrigin.Headers.Add("Origin", "https://malicious.example");
    Check((await http.SendAsync(crossOrigin, token)).StatusCode == HttpStatusCode.Forbidden, "Cross-origin fetch rejected");
}
Check((await http.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/git", token)).StatusCode == HttpStatusCode.NotFound, "Task cannot escape project ownership");
await GitStatusConcurrencyChecks.RunAsync(reader, repository, worktree, token);
Check(await Git(worktree, "rev-parse", "HEAD") == beforeHead && !(await Snapshot()).IsDirty, "All reads/fetches leave original files/index/HEAD clean");
if (args.Contains("--registry"))
    await RegistryChecks.RunAsync(http, path, app.Services, root, repository, worktree, projectId, taskId, Git, token);
if (args.Contains("--create"))
    await CreationChecks.RunAsync(http, path, app.Services, root, repository, worktree, projectId, taskId, Git, token);
GitDiffSnapshot? diffResult = null;
if (args.Contains("--diff"))
{
    async Task<GitDiffSnapshot> Diff(bool fetch = false)
    {
        using var response = fetch ? await http.PostAsJsonAsync(path + "/diff/refresh", new { }, token) : await http.GetAsync(path + "/diff", token);
        Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true, "No-store task Diff API");
        return (await response.Content.ReadFromJsonAsync<GitDiffSnapshot>(cancellationToken: token))!;
    }
    await File.WriteAllTextAsync(Path.Combine(worktree, "task.txt"), "staged input\n", token); await Git(worktree, "add", "task.txt");
    await File.WriteAllTextAsync(Path.Combine(worktree, "task.txt"), "final worktree\n", token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "новый & файл.txt"), "<img src=x onerror=\"globalThis.__diffXss=1\">\nНовая строка\n", token);
    await File.WriteAllBytesAsync(Path.Combine(worktree, "binary.bin"), [0, 255, 1, 0, 3], token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "пустой.txt"), "", token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "no-newline.txt"), "no newline", token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "-leading.txt"), "leading filename\n", token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "много-строк.txt"), string.Join('\n', Enumerable.Range(1, 950).Select(i => "строка " + i)) + "\n", token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "очень-длинное-русское-имя-файла-проверки.txt"), new string('Ж', 1200) + "\n", token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "ignored-secret.txt"), "must not appear", token);
    await File.WriteAllTextAsync(Path.Combine(worktree, "большой.txt"), new string('a', 2 * 1024 * 1024 + 10), token);
    await File.WriteAllBytesAsync(Path.Combine(worktree, "legacy.txt"), [65, 66, 67, 0x80, 68, 69, 10], token);
    if (args.Contains("--panes-browser"))
    {
        var paneFiles = Path.Combine(worktree, "pane-fixture"); Directory.CreateDirectory(paneFiles);
        for (var i = 0; i < 50; i++) await File.WriteAllTextAsync(Path.Combine(paneFiles, $"очень-длинное-имя-файла-{i:00}.ts"), $"export const value{i} = 'Проверка';\n", token);
        await File.WriteAllTextAsync(Path.Combine(paneFiles, "sample.cs"), "public class Example { public int Value => 42; }\n", token);
        await File.WriteAllTextAsync(Path.Combine(paneFiles, "sample.xml"), "<script onload=\"globalThis.__syntaxXss=1\">&amp;</script>\n", token);
        await File.WriteAllTextAsync(Path.Combine(paneFiles, "sample.json"), "{\"name\": \"<img src=x onerror=alert(1)>\", \"value\": 12}\n", token);
    }
    var nested = Path.Combine(worktree, "docs", "changes", "длинная-папка"); Directory.CreateDirectory(nested);
    await File.WriteAllTextAsync(Path.Combine(nested, "proposal.md"), "# Предложение\nДве строки\n", token);
    await File.WriteAllTextAsync(Path.Combine(nested, "tasks.md"), "# Задачи\nПроверить дерево\n", token);
    Directory.CreateDirectory(Path.Combine(nested, "specs"));
    await File.WriteAllTextAsync(Path.Combine(nested, "specs", "очень-длинное-русское-имя-документа.md"), "# Спецификация\n", token);
    await Git(repository, "config", "diff.external", "todograph-forbidden-diff-driver");
    var gitDirectory = await Git(worktree, "rev-parse", "--absolute-git-dir");
    var indexBefore = await File.ReadAllBytesAsync(Path.Combine(gitDirectory, "index"), token);
    var worktreeBefore = await File.ReadAllBytesAsync(Path.Combine(worktree, "task.txt"), token);
    diffResult = await Diff();
    Check(diffResult.State == "Ready", "Diff read: " + JsonSerializer.Serialize(diffResult));
    Check(diffResult.BaseRef == "origin/feature/base" && diffResult.BaseCommit == newBase, "Dynamic remote base tip, not main/merge-base");
    var shared = diffResult.Files.Single(file => file.Path == "shared.txt");
    Check(shared.Patch!.Contains("-remote change") && shared.Patch.Contains("+task change"), "Direct comparison with remote tip, not common ancestor");
    var combined = diffResult.Files.Single(file => file.Path == "task.txt");
    Check(combined.Patch!.Contains("+final worktree") && !combined.Patch.Contains("+staged input"), "Committed + staged/unstaged net working content");
    Check(diffResult.Files.Single(file => file.Path == "deleted.txt").Status == "Deleted", "Committed deletion");
    Check(diffResult.Files.Single(file => file.Path == "переименованный & файл.txt") is { Status: "Renamed", OldPath: "rename.txt" }, "Committed rename and Unicode path");
    Check(diffResult.Files.Single(file => file.Path == "новый & файл.txt") is { Source: "Untracked", Kind: "Text" }, "New file content without git add");
    Check(diffResult.Files.Single(file => file.Path == "binary.bin") is { Kind: "Binary", Patch: null }, "Binary file is not rendered as code");
    Check(diffResult.Files.Single(file => file.Path == "большой.txt") is { Kind: "Unavailable", Patch: null } && diffResult.Warning is not null, "Large file has explicit limitation, not silent truncation");
    Check(diffResult.Files.Single(file => file.Path == "legacy.txt").Kind != "Text", "Non-UTF8 text is never silently corrupted");
    Check(diffResult.Files.Single(file => file.Path == "no-newline.txt").Patch!.Contains("No newline at end of file"), "EOF newline note preserved");
    Check(diffResult.Files.Any(file => file.Path == "пустой.txt") && diffResult.Files.Any(file => file.Path == "-leading.txt"), "Empty and option-like names preserved");
    Check(!diffResult.Files.Any(file => file.Path == "ignored-secret.txt"), "Ignored files excluded");
    await RecreatedDiffChecks.RunAsync(() => Diff(), repository, worktree, root, Git, token);
    await DiffVersionChecks.RunAsync(() => Diff(), diffResult, repository, worktree, root, Git, token);
    if (args.Contains("--comments"))
        await FileCommentChecks.RunAsync(http, path, () => Diff(), app.Services, repository, worktree, root, projectId, taskId, token);
    var indexAfterDiff = await File.ReadAllBytesAsync(Path.Combine(gitDirectory, "index"), token);
    var fileAfterDiff = await File.ReadAllBytesAsync(Path.Combine(worktree, "task.txt"), token);
    Check(indexBefore.SequenceEqual(indexAfterDiff) && worktreeBefore.SequenceEqual(fileAfterDiff) &&
        await Git(worktree, "rev-parse", "HEAD") == beforeHead, "Diff never changes index bytes/worktree/HEAD");
    await Git(repository, "update-ref", "refs/remotes/origin/feature/base", oldBase);
    var oldBaseDiff = await Diff();
    Check(oldBaseDiff.Files.Single(file => file.Path == "shared.txt").Patch!.Contains("-common"), "GET uses explicit local origin copy without network");
    Check(oldBaseDiff.Version != diffResult.Version && oldBaseDiff.Files.Single(file => file.Path == "shared.txt").Version != shared.Version,
        "Changing the dynamic base changes snapshot and file version evidence");
    var refreshed = await Diff(true);
    Check(refreshed.BaseCommit == newBase && refreshed.OriginFetchedAt is not null && refreshed.Files.Single(file => file.Path == "shared.txt").Patch!.Contains("-remote change"), "Explicit Diff refresh fetches actual origin base");
    Check(refreshed.Version == diffResult.Version, "Freshness timestamps do not change the restored content version");
    await Git(repository, "remote", "set-url", "origin", Path.Combine(root, "missing-origin"));
    Check((await Diff(true)) is { State: "OriginUnavailable", Files.Count: 0, Version: null }, "Failed fetch cannot pretend old Diff is current");
    Check((await Diff()).Warning is not null, "Local fallback has explicit origin failure warning");
    await Git(repository, "remote", "set-url", "origin", origin); await Diff(true);
    var diffReader = app.Services.GetRequiredService<IGitDiffReader>();
    Check((await diffReader.ReadAsync(repository, seed, "feature/base", true, token)).State == "WrongRepository", "Diff cannot read/fetch a foreign repository");
    Check((await diffReader.ReadAsync(repository, worktree, null, false, token)).State == "MissingBase", "Diff never defaults an absent base to main");
    var limitDirectory = Path.Combine(worktree, "file-limit"); Directory.CreateDirectory(limitDirectory);
    for (var i = 0; i < 501; i++) await File.WriteAllTextAsync(Path.Combine(limitDirectory, i + ".txt"), "limit", token);
    Check((await Diff()) is { State: "TooManyFiles", Version: null }, "Too many files rejected without a partial list or usable version");
    foreach (var file in Directory.EnumerateFiles(limitDirectory)) File.Delete(file); Directory.Delete(limitDirectory);
    // A symlink tree entry needs no Windows symlink privilege: construct it only
    // in this fixture's private index/tree, then compare to a normal working file.
    var typeFile = Path.Combine(worktree, "type-change.txt");
    await File.WriteAllTextAsync(typeFile, "link-target\n", token);
    var blob = await Git(worktree, "hash-object", "-w", "--", "type-change.txt");
    await Git(worktree, "update-index", "--add", "--cacheinfo", "120000," + blob + ",type-change.txt");
    var typeTree = await Git(worktree, "write-tree");
    var typeCommit = await Git(worktree, "commit-tree", typeTree, "-p", beforeHead, "-m", "isolated symlink base");
    await Git(repository, "update-ref", "refs/remotes/origin/type-base", typeCommit);
    await File.WriteAllBytesAsync(Path.Combine(gitDirectory, "index"), indexBefore, token);
    await Git(worktree, "add", "--", "type-change.txt");
    var typeDiff = await diffReader.ReadAsync(repository, worktree, "type-base", false, token);
    Check(typeDiff.State == "Ready" && typeDiff.Files.Single(file => file.Path == "type-change.txt").Status == "TypeChanged", "Symlink/regular type change is a stable supported Diff: " + typeDiff.Message);
    await File.WriteAllBytesAsync(Path.Combine(gitDirectory, "index"), indexBefore, token); File.Delete(typeFile);
    if (args.Contains("--browser"))
    {
        await Git(repository, "update-ref", "refs/remotes/origin/feature/base", oldBase);
        var recreatedBrowserFile = Path.Combine(worktree, "-восстановленный & файл.txt");
        await File.WriteAllTextAsync(recreatedBrowserFile, "restored final content\n", token);
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/TaskGitDiffSmoke/browser.mjs", app.Urls.Single() + $"/projects/{projectId}/tasks/{taskId}?panel=progress", root }) start.ArgumentList.Add(argument);
        try
        {
            using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome Diff HTTP/Git E2E");
        }
        finally { File.Delete(recreatedBrowserFile); }
        var indexAfterBrowser = await File.ReadAllBytesAsync(Path.Combine(gitDirectory, "index"), token);
        var fileAfterBrowser = await File.ReadAllBytesAsync(Path.Combine(worktree, "task.txt"), token);
        Check(indexBefore.SequenceEqual(indexAfterBrowser) && worktreeBefore.SequenceEqual(fileAfterBrowser) &&
            await Git(worktree, "rev-parse", "HEAD") == beforeHead, "Browser Diff read/fetch leaves index/files/HEAD unchanged");
    }
    if (args.Contains("--comments-browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/TaskGitDiffSmoke/file-comments-browser.mjs", app.Urls.Single() + $"/projects/{projectId}/tasks/{taskId}?panel=progress", root }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome whole-file comments E2E");
        var indexAfterComments = await File.ReadAllBytesAsync(Path.Combine(gitDirectory, "index"), token);
        var fileAfterComments = await File.ReadAllBytesAsync(Path.Combine(worktree, "task.txt"), token);
        Check(indexBefore.SequenceEqual(indexAfterComments) && worktreeBefore.SequenceEqual(fileAfterComments) &&
            await Git(worktree, "rev-parse", "HEAD") == beforeHead, "Comment UI does not stage/switch or alter source files");
    }
    if (args.Contains("--panes-browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/TaskGitDiffSmoke/panes-browser.mjs", app.Urls.Single() + $"/projects/{projectId}/tasks/{taskId}?panel=diff", root }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome resizable independently scrollable Diff panes");
    }
    if (args.Contains("--inline-browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/TaskGitDiffSmoke/inline-comments-browser.mjs", app.Urls.Single() + $"/projects/{projectId}/tasks/{taskId}?panel=diff", root }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome inline comments old/new/stale/replay");
    }
    Console.WriteLine("PASS task Diff API: actual origin base tip, committed/working/untracked/rename/delete/binary/empty/EOF/large/UTF8 cases, ignored exclusion, no external diff drivers or index/HEAD/files changes, stale/error/limit/ownership states.");
}
else if (args.Contains("--browser"))
{
    // Restore only the local origin copy; the bare origin stays ahead for the UI fetch action.
    await Git(repository, "update-ref", "refs/remotes/origin/feature/base", oldBase);
    var start = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var argument in new[] { "tests/TaskGitStatusSmoke/browser.mjs", app.Urls.Single() + $"/projects/{projectId}/tasks/{taskId}?panel=progress", root }) start.ArgumentList.Add(argument);
    using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome HTTP/Git E2E");
    Check(await Git(worktree, "rev-parse", "HEAD") == beforeHead && !(await Snapshot()).IsDirty, "Browser fetch leaves HEAD/files/index unchanged");
}
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { initial, fetched, conflicted, failedFetch, diffResult, taskId, projectId }, new JsonSerializerOptions { WriteIndented = true }), token);
Console.WriteLine("PASS actual Git task API: dynamic origin base, real fetch, ahead/behind, no HEAD/files/upstream changes, stale/error states, foreign/main checkout guards, detached/conflicts, CSRF/ownership; evidence " + root);
await app.StopAsync(token);

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
async Task<string> Git(string path, params string[] arguments)
{
    var result = await TryGit(path, arguments); Check(result.Code == 0, "Fixture git " + string.Join(' ', arguments) + ": " + result.Error); return result.Output.Trim();
}
async Task<(int Code, string Output, string Error)> TryGit(string path, params string[] arguments)
{
    var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git.exe" : "git") { WorkingDirectory = path, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    start.Environment["GIT_TERMINAL_PROMPT"] = "0";
    using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(token); var errors = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); return (process.ExitCode, await output, await errors);
}
