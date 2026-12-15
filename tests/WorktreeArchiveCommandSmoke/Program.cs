using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;
using TodoGraph.PluginSupport;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--compare-pdb", var previousPdb, var nextPdb]) { PdbBaselineChecks.Compare(previousPdb, nextPdb); return; }
if (args is ["--verify-recovery-pdb", var oldRecoveryPdb, var newRecoveryPdb]) { PdbBaselineChecks.Compare(oldRecoveryPdb, newRecoveryPdb, recoveryOnly: true); return; }
if (args is ["--verify-recovery-actions-pdb", var oldActionsPdb, var newActionsPdb]) { PdbBaselineChecks.Compare(oldActionsPdb, newActionsPdb, recoveryOnly: true, recoveryActions: true); return; }
if (args is ["--verify-backup-pdb", var oldBackupPdb, var newBackupPdb]) { PdbBaselineChecks.Compare(oldBackupPdb, newBackupPdb, recoveryOnly: true, recoveryActions: true, backupLifecycle: true); return; }
if (args.Contains("--availability")) { await ArchiveAvailabilityChecks.Run(); return; }
if (args.Contains("--delete-unverified")) { await UnverifiedDeleteChecks.Run(); return; }
if (args.Contains("--links-and-cleanup")) { await LinkArchiveCleanupChecks.Run(); return; }
if (args.Contains("--branches")) { await BranchLifecycleChecks.Run(); return; }
if (args.Contains("--recovery-branches")) { await BranchLifecycleChecks.Run(includeRecovery: true); return; }
if (args.Contains("--recovery-permanent")) { await BranchLifecycleChecks.Run(includeRecovery: true, includePermanentRecovery: true); return; }
if (args.Contains("--backups")) { await BackupLifecycleChecks.Run(); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-archive-lifecycle", "receipt-" + Guid.NewGuid().ToString("N")));
var repository = Path.Combine(output, "repository"); Directory.CreateDirectory(repository);
var queue = Path.Combine(output, "queue");
await Git("init", "--initial-branch=main");
var project = Guid.NewGuid(); var common = Path.Combine(repository, ".git");
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = queue }).Build();
var store = new RemovalQueueStore(config);
var serviceCollection = new ServiceCollection();
serviceCollection.AddSingleton<IPluginProjectScope>(new Scope(project)); serviceCollection.AddSingleton<IPluginProjectSettings>(new Settings());
using var services = serviceCollection.BuildServiceProvider();
var commands = new ArchiveCommands(store, new Projects(project, repository), services, TimeProvider.System);
// Test ONLY the owning command service. Do not register/activate unrelated plugin
// workers or the concurrently edited AI-creation module/manifest in this fixture.
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web); var callbacks = 0;
var fixtures = new Dictionary<string, (QueuedRemoval Job, WorktreeArchive File, ArchiveCommand Command)>();
foreach (var name in new[] { "own", "foreign-payload", "wrong-archive", "missing-receipt", "before-mutation" })
{
    var command = new ArchiveCommand(Guid.NewGuid(), "restore", DateTimeOffset.UtcNow, "Running", MutationStarted: name != "before-mutation");
    var file = new WorktreeArchive(Guid.NewGuid(), Path.Combine(queue, name + ".zip"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), true,
        "snapshot", [], new(new string('A', 64), 100, 1, 1), Commands: [command]);
    var removal = new Remove(Guid.NewGuid(), Path.Combine(output, name), new string('b', 40), "feature/" + name, ArchiveWorktree: true);
    var job = new QueuedRemoval(project, repository, common, removal, "identity", DateTimeOffset.UtcNow, "Completed", Archive: new([file]));
    await store.Change(jobs => { jobs.Add(job); return true; }, token); fixtures[name] = (job, file, command);
    if (name is "missing-receipt" or "before-mutation") continue;
    var payload = name == "foreign-payload" ? new JsonObject { ["kind"] = "create-worktree-not-archive" } : new JsonObject {
        ["archiveId"] = name == "wrong-archive" ? Guid.NewGuid() : file.Id, ["action"] = command.Action, ["sha256"] = file.FileStamp!.Hash, ["removalId"] = job.Request.RequestId };
    await MutationJournal.Execute(PluginGit.DataDirectory(common, "git-worktrees/" + project.ToString("N")), command.RequestId, payload,
        _ => { callbacks++; return Task.FromResult<object>(new JsonObject { ["fixtureOnly"] = true }); }, token, json);
}
await commands.Recover(token);
foreach (var (name, fixture) in fixtures)
{
    var job = store.Read().Single(value => value.Request.RequestId == fixture.Job.Request.RequestId); var file = job.Archive!.Archives.Single(); var command = file.Commands!.Single();
    Check(command.State == (name == "own" ? "Completed" : name == "before-mutation" ? "Waiting" : "Unknown"), "Unexpected recovery " + name + ": " + command.State);
    Check((file.RestoredAt is not null) == (name == "own"), "Unrelated receipt falsely confirmed archive restoration: " + name);
}
Check(callbacks == 3, "Recovery replayed a mutation callback");
var existingId = Guid.NewGuid();
await MutationJournal.Execute(PluginGit.DataDirectory(common, "git-worktrees/" + project.ToString("N")), existingId, new JsonObject { ["kind"] = "different-operation" },
    _ => Task.FromResult<object>(new JsonObject()), token, json);
var target = fixtures["before-mutation"];
try { await commands.Enqueue(project, target.Job.Request.RequestId, target.File.Id, "delete", existingId, token); throw new Exception("Existing foreign receipt admitted as a new archive action"); }
catch (InvalidOperationException error) { Check(error.Message.Contains("RequestId"), "Unexpected refusal"); }
Check(store.Read().Single(value => value.Request.RequestId == target.Job.Request.RequestId).Archive!.Archives.Single().Commands!.Count == 1, "Refused foreign RequestId changed command history");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, directOwnerService = true, unrelatedWorkersActivated = false,
    installed = false, checks = new[] { "exact payload/owner archive only, not UUID alone", "foreign/wrong archive/missing receipt remain Unknown and preserve ZIP metadata", "pre-mutation interruption returns Waiting", "no native callback replay", "already used Git receipt rejected before admission" } }), token);
Console.WriteLine("PASS archive-command exact receipt recovery (source only, not installed): " + output);

void Check(bool value, string message) { if (!value) throw new Exception(message); }
async Task Git(params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = repository, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in args) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(token); var error = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); if (process.ExitCode != 0) throw new Exception(await error); await output;
}
sealed class Scope(Guid project) : IPluginProjectScope { public bool Allows(string pluginId, Guid projectId) => pluginId == "git-worktrees" && projectId == project; }
sealed class Settings : IPluginProjectSettings
{
    public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
}
sealed class Projects(Guid project, string repository) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid id, CancellationToken token) => id == project ? Task.FromResult(repository) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid id, string directory, CancellationToken token) => throw new Exception("Receipt recovery must never perform native worktree actions");
}
