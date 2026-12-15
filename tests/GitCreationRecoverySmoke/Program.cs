using System.Diagnostics;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = budget.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "git-creation-recovery", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Recovery fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
await Git(root, "config", "core.longpaths", "false");
var relative = Path.Combine("long", new string('a', 70), new string('b', 70), "tracked-file-with-long-name.txt");
var longFile = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(longFile)!); await File.WriteAllTextAsync(longFile, "preserve this long path", token);
Check(!OperatingSystem.IsWindows() || longFile.Length > 260, "Fixture must exceed MAX_PATH");
await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
var head = await Git(root, "rev-parse", "HEAD");
var common = Path.TrimEndingDirectorySeparator(Path.GetFullPath(await Git(root, "rev-parse", "--path-format=absolute", "--git-common-dir")));
var database = Path.Combine(output, "registry.db");
var services = new ServiceCollection().AddLogging().AddGitWorkspaces().AddGitWorkspaceRegistry(database);
await using var provider = services.BuildServiceProvider(); await provider.InitializeGitWorkspaceRegistryAsync(token);
await using var scope = provider.CreateAsyncScope(); var creator = scope.ServiceProvider.GetRequiredService<IGitWorkspaceCreator>();
var config = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "config"), token); var index = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token);
var first = new CreateGitWorkspace(Guid.NewGuid(), "feature/long-path", "long-path-checkout", head);
var created = await creator.CreateAsync(root, "fixture:long-path", first, token);
Check(created.State == "Completed", "Creation must checkout/verify long paths without changing core.longpaths: " + JsonSerializer.Serialize(created));
Check(await File.ReadAllTextAsync(Path.Combine(created.WorktreePath, relative), token) == "preserve this long path", "Long tracked file was not checked out");
Check((await creator.CreateAsync(root, "fixture:long-path", first, token)).OperationId == created.OperationId, "Normal replay duplicated creation");
Console.WriteLine("PASS native long-path creation, exact replay, invocation-local config");

const string consumer = "fixture:recover";
var seeded = await Seed("recover", consumer); var original = seeded.Request;
var observed = await creator.InspectRecoveryAsync(root, consumer, original.RequestId, token);
Check(observed.CanRecover && observed.Creation.State == "Uncertain", "Missing path + pinned existing branch must be eligible");
Check((await creator.CreateAsync(root, consumer, original, token)).State == "Uncertain" && !Directory.Exists(seeded.Path), "Ordinary replay retried failed native Git");
await Reject(async () => await creator.InspectRecoveryAsync(root, "other:consumer", original.RequestId, token));
var alternative = await Git(root, "commit-tree", head + "^{tree}", "-p", head, "-m", "alternate head");
await Git(root, "update-ref", "refs/heads/" + original.Branch, alternative);
Check(!(await creator.InspectRecoveryAsync(root, consumer, original.RequestId, token)).CanRecover, "Changed branch offered recovery");
await Reject(async () => await creator.RecoverAsync(root, consumer, original.RequestId, Guid.NewGuid(), token));
await Git(root, "update-ref", "refs/heads/" + original.Branch, head);
Directory.CreateDirectory(seeded.Path); var marker = Path.Combine(seeded.Path, "foreign.txt"); await File.WriteAllTextAsync(marker, "keep me", token);
Check(!(await creator.InspectRecoveryAsync(root, consumer, original.RequestId, token)).CanRecover, "Existing directory offered recovery");
await Reject(async () => await creator.RecoverAsync(root, consumer, original.RequestId, Guid.NewGuid(), token));
Check(await File.ReadAllTextAsync(marker, token) == "keep me", "Preflight overwrote a foreign directory");
File.Delete(marker); Directory.Delete(seeded.Path);
var occupied = Path.Combine(output, "occupied"); await Git(root, "worktree", "add", "--", occupied, original.Branch);
Check(!(await creator.InspectRecoveryAsync(root, consumer, original.RequestId, token)).CanRecover, "Occupied branch offered recovery");
await Reject(async () => await creator.RecoverAsync(root, consumer, original.RequestId, Guid.NewGuid(), token));
await Git(root, "worktree", "remove", "--", occupied);
var recoveryId = Guid.NewGuid(); var recovered = await creator.RecoverAsync(root, consumer, original.RequestId, recoveryId, token);
Check(recovered.State == "Completed" && recovered.OperationId == seeded.OperationId && recovered.RecordedAt == observed.Creation.RecordedAt, "Recovery did not finish ORIGINAL durable intent");
Check(await Git(seeded.Path, "rev-parse", "HEAD") == head && await Git(seeded.Path, "symbolic-ref", "--short", "HEAD") == original.Branch && await Git(seeded.Path, "status", "--porcelain") == "", "Recovery selected another branch/SHA or dirty checkout");
Check(await Git(seeded.Path, "for-each-ref", "--format=%(upstream)", "refs/heads/" + original.Branch) == "", "Recovery set upstream");
var audit = Path.Combine(common, "todograph-workspace-create-recoveries", seeded.OperationId.ToString("N") + ".json");
using (var saved = JsonDocument.Parse(await File.ReadAllTextAsync(audit, token)))
{ Check(saved.RootElement.GetProperty("requestId").GetGuid() == recoveryId && saved.RootElement.GetProperty("previous").GetProperty("state").GetString() == "Uncertain", "Previous outcome/explicit recovery ID not preserved"); }
Check((await creator.RecoverAsync(root, consumer, original.RequestId, recoveryId, token)).ConfirmedAt == recovered.ConfirmedAt, "Recovery replay changed confirmation");
await Reject(async () => await creator.RecoverAsync(root, consumer, original.RequestId, Guid.NewGuid(), token));
await Git(root, "worktree", "remove", "--", seeded.Path); Directory.CreateDirectory(seeded.Path); await File.WriteAllTextAsync(marker, "replacement", token);
await creator.RecoverAsync(root, consumer, original.RequestId, recoveryId, token);
Check(await File.ReadAllTextAsync(marker, token) == "replacement", "Historical recovery replay touched a replacement");
Console.WriteLine("PASS explicit original-intent recovery: consumer/HEAD/path/occupied guards, preserved history/branch, replay and replacement protection");

var interrupted = await Seed("interrupted", "fixture:interrupted"); var interruptedRecoveryId = Guid.NewGuid();
var interruptedView = await creator.ReadAsync(root, "fixture:interrupted", interrupted.Request.RequestId, token);
Directory.CreateDirectory(Path.Combine(common, "todograph-workspace-create-recoveries"));
await File.WriteAllTextAsync(Path.Combine(common, "todograph-workspace-create-recoveries", interrupted.OperationId.ToString("N") + ".json"),
    JsonSerializer.Serialize(new { requestId = interruptedRecoveryId, previous = interruptedView, startedAt = DateTimeOffset.UtcNow }, new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
var stopped = await creator.InspectRecoveryAsync(root, "fixture:interrupted", interrupted.Request.RequestId, token);
Check(!stopped.CanRecover && stopped.RecoveryRequestId == interruptedRecoveryId, "Interrupted recovery offered another native attempt");
Check((await creator.RecoverAsync(root, "fixture:interrupted", interrupted.Request.RequestId, interruptedRecoveryId, token)).State == "Uncertain" && !Directory.Exists(interrupted.Path), "Interrupted recovery repeated native Git");
await Reject(async () => await creator.RecoverAsync(root, "fixture:interrupted", interrupted.Request.RequestId, Guid.NewGuid(), token));
var afterConfig = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "config"), token);
var afterIndex = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token);
Check(config.SequenceEqual(afterConfig) && index.SequenceEqual(afterIndex) && await Git(root, "rev-parse", "HEAD") == head, "Canonical config/index/HEAD changed");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, created, recovered, stopped, nativeGitOnlyInOwnedFixture = true }), token);
Console.WriteLine("PASS interrupted-recovery no replay; root config/index/HEAD preserved. " + output);

async Task<(Guid OperationId, CreateGitWorkspace Request, string Path)> Seed(string name, string owner)
{
    var id = Guid.NewGuid(); var request = new CreateGitWorkspace(Guid.NewGuid(), "feature/" + name, name, head);
    var directory = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-worktrees", name);
    await Git(root, "-c", "branch.autoSetupMerge=false", "branch", "--no-track", request.Branch, head);
    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString()); await connection.OpenAsync(token);
    await using var command = connection.CreateCommand();
    command.CommandText = "INSERT INTO git_workspace_creations (Id,RepositoryKey,ConsumerReference,RequestId,Branch,DirectoryName,WorktreePath,WorktreeKey,StartCommit,State,Message,RecordedAt,ConfirmedAt) VALUES ($id,$repo,$consumer,$request,$branch,$name,$path,$key,$head,'Uncertain','Fixture original checkout failed',$at,NULL)";
    foreach (var (key, value) in new (string, object)[] { ("$id", id.ToString().ToUpperInvariant()), ("$repo", OperatingSystem.IsWindows() ? common.ToUpperInvariant() : common), ("$consumer", owner), ("$request", request.RequestId.ToString().ToUpperInvariant()), ("$branch", request.Branch), ("$name", name), ("$path", directory), ("$key", OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory), ("$head", head), ("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) }) command.Parameters.AddWithValue(key, value);
    await command.ExecuteNonQueryAsync(token); return (id, request, directory);
}
static async Task Reject(Func<Task> action) { try { await action(); } catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException) { return; } throw new Exception("Unsafe recovery was accepted"); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task<string> Git(string directory, params string[] args)
{ var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in new[] { "--no-optional-locks", "-c", "core.longpaths=true" }.Concat(args)) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(await error); return (await output).Trim(); }
