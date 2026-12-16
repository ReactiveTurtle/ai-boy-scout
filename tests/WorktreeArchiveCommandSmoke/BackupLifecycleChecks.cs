using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;
using TodoGraph.PluginSupport;

internal static class BackupLifecycleChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-archive-lifecycle", "backups-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "repository"); var data = Path.Combine(output, "queue"); var directory = Path.Combine(output, "worktree");
        Directory.CreateDirectory(root); await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Backup fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "tracked.txt"), "base", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "base");
        await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", "feature/backup", "--", directory, "HEAD");
        await File.WriteAllTextAsync(Path.Combine(directory, "unique.txt"), "unmerged commit", token); await Git(directory, "add", "."); await Git(directory, "commit", "-m", "unique"); var head = await Git(directory, "rev-parse", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(directory, "tracked.txt"), "staged", token); await Git(directory, "add", "tracked.txt"); await File.WriteAllTextAsync(Path.Combine(directory, "tracked.txt"), "working", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "untracked.txt"), "untracked", token);
        var target = Path.Combine(output, "external-target"); Directory.CreateDirectory(target); await File.WriteAllTextAsync(Path.Combine(target, "secret.txt"), "external", token);
        if (OperatingSystem.IsWindows()) await Process(root, "cmd.exe", "/d", "/c", "mklink", "/J", Path.Combine(directory, "node_modules"), target);
        else Directory.CreateSymbolicLink(Path.Combine(directory, "node_modules"), target);
        var project = Guid.NewGuid(); var projects = new Projects(project, root); var settings = new Settings();
        var store = new RemovalQueueStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = data }).Build());
        using var availability = new ArchiveAvailabilityReader(store, TimeProvider.System); using var admission = new WorktreeBackupAdmission();
        var registrations = new ServiceCollection(); registrations.AddSingleton<IPluginProjectScope>(new Scope(project)); registrations.AddSingleton<IPluginProjectSettings>(settings); registrations.AddSingleton(availability); registrations.AddSingleton(admission);
        registrations.AddSingleton<IPluginWorktreeMutations, OwnMutationImport>();
        using var services = registrations.BuildServiceProvider(); var backups = new WorktreeBackups(store, projects, services); var archived = new ArchivedRemoval(store, new ArchiveSettings(store), projects, services); var commands = new ArchiveCommands(store, projects, services, TimeProvider.System);
        QueuedRemoval Current(QueuedRemoval job) => store.Read().Single(row => row.Request.RequestId == job.Request.RequestId);
        WorktreeArchive Zip(QueuedRemoval job) => Current(job).Archive!.Archives.Last();
        async Task<QueuedRemoval> Enqueue(params BackupArchiveReference[] replacements) => await backups.Enqueue(project, new(Guid.NewGuid(), directory, head, "feature/backup", replacements.Length == 0 ? null : replacements), token);
        async Task Complete(QueuedRemoval job)
        {
            await store.SetState(job.Request.RequestId, "Waiting", "Running", null, token); var result = await archived.Run(Current(job), token); Check(result.State == "Completed", result.State + ": " + result.Message);
            Check(Directory.Exists(directory) && await Git(directory, "rev-parse", "HEAD") == head && await Git(directory, "show", ":tracked.txt") == "staged", "Backup deleted/changed worktree, branch or index");
            await store.SetState(job.Request.RequestId, "Running", "Completed", result.Message, token);
            Check((await archived.Recover(Current(job), token)).State == "Completed", "Exact backup receipt did not recover");
        }
        var before = await Git(root, "worktree", "list", "--porcelain"); var config = await Git(root, "config", "--local", "--list");
        var first = await Enqueue(); await Complete(first);
        Check(Zip(first).Complete && Zip(first).History is not null && Zip(first).ContainsLinks && File.Exists(Zip(first).Path), "Backup did not preserve full history/files/link descriptor");
        Check(before == await Git(root, "worktree", "list", "--porcelain") && config == await Git(root, "config", "--local", "--list"), "Backup changed registrations or tracking");
        var replay = await backups.Enqueue(project, new(first.Request.RequestId, directory, head, "feature/backup"), token); Check(replay.Request.RequestId == first.Request.RequestId && store.Read().Count == 1, "Backup admission replay duplicated job");
        var blockedBranch = await archived.Run(Current(first) with { Request = first.Request with { DeleteBranch = true } }, token); Check(blockedBranch.State == "Failed" && Directory.Exists(directory), "Archive-only allowed branch/worktree deletion");

        await File.WriteAllTextAsync(Path.Combine(directory, "tracked.txt"), "new working", token);
        var reference = new BackupArchiveReference(first.Request.RequestId, Zip(first).Id); var second = await Enqueue(reference);
        var protectedView = (await availability.Read([Current(first)], token))[reference.ArchiveId]; Check(!protectedView.CanDelete && !protectedView.CanRestore, "Old ZIP not protected while backup queued");
        await commands.ProcessNext(token); Check(File.Exists(Zip(first).Path), "Old ZIP removed before verified replacement");
        await Complete(second); Check(File.Exists(Zip(first).Path), "Old ZIP removed before durable Completed/cleanup turn");
        await store.SetState(second.Request.RequestId, "Completed", "Unknown", "fixture unknown final write", token); await commands.ProcessNext(token); Check(File.Exists(Zip(first).Path), "Unknown backup removed old ZIP");
        await store.SetState(second.Request.RequestId, "Unknown", "Completed", "exact receipt checked", token); await commands.ProcessNext(token);
        Check(!File.Exists(Zip(first).Path) && File.Exists(Zip(second).Path) && Directory.Exists(directory), "Verified replacement did not replace only ZIP");
        Check(await File.ReadAllTextAsync(Path.Combine(directory, "tracked.txt"), token) == "new working", "Backup changed working bytes");

        // Deleting worktree is a separate intent. Keep the saved ZIP even when the
        // user explicitly chooses deletion of its local unmerged branch.
        var delete = new Remove(Guid.NewGuid(), directory, head, "feature/backup", Permanent: true, DeleteBranch: true);
        var guard = typeof(ArchivedRemoval).Assembly.GetType("TodoGraph.GitWorktreesPlugin.UnavailableWorktree")!.GetMethod("Guard", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var common = Path.Combine(root, ".git"); var identity = await (Task<(string Admin, string Identity)>)guard.Invoke(null, [root, common, delete, data, token])!;
        var deletion = new QueuedRemoval(project, root, common, delete, identity.Identity, DateTimeOffset.UtcNow, "Running", Archive: new([])); await store.Change(rows => { rows.Add(deletion); return true; }, token);
        var removed = await archived.Run(deletion, token); Check(removed.State == "Completed", removed.Message ?? "Deletion failed"); await store.SetState(delete.RequestId, "Running", "Completed", removed.Message, token); await commands.ProcessNext(token);
        Check(!Directory.Exists(directory) && File.Exists(Zip(second).Path), "Delete worktree removed archive or left directory");
        try { await Enqueue(); throw new Exception("Missing worktree archived"); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        await Git(root, "reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all"); await Git(root, "gc", "--prune=now");
        var restoreId = Guid.NewGuid(); await commands.Enqueue(project, second.Request.RequestId, Zip(second).Id, "restore", restoreId, token); await commands.ProcessNext(token);
        var restored = Zip(second); Check(restored.Commands!.Single(command => command.RequestId == restoreId).State == "Completed", restored.Commands!.Last().Message ?? "Restore failed");
        Check(Directory.Exists(directory) && File.Exists(restored.Path) && restored.RestoredAt is not null && await File.ReadAllTextAsync(Path.Combine(directory, "tracked.txt"), token) == "new working" && await Git(directory, "show", ":tracked.txt") == "staged" && await File.ReadAllTextAsync(Path.Combine(directory, "untracked.txt"), token) == "untracked", "Full restore lost working/staged/untracked or archive");
        Check(new DirectoryInfo(Path.Combine(directory, "node_modules")).LinkTarget == target && await File.ReadAllTextAsync(Path.Combine(target, "secret.txt"), token) == "external", "Literal link not restored or target changed");
        Check(string.IsNullOrEmpty(await Git(root, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/backup")), "Full restore assigned upstream");
        var final = await Enqueue(new BackupArchiveReference(second.Request.RequestId, restored.Id)); await Complete(final); await commands.ProcessNext(token);
        Check(!File.Exists(restored.Path) && Directory.Exists(directory) && File.Exists(Zip(final).Path), "Re-archive after restore deleted worktree or retained replaced ZIP");
        var removeZip = Guid.NewGuid(); await commands.Enqueue(project, final.Request.RequestId, Zip(final).Id, "delete", removeZip, token); await commands.ProcessNext(token);
        Check(!File.Exists(Zip(final).Path) && Directory.Exists(directory) && await Git(directory, "rev-parse", "HEAD") == head, "Delete archive touched worktree/branch");
        var overlapOld = await Enqueue(); await Complete(overlapOld);
        var overlapNew = await Enqueue(new BackupArchiveReference(overlapOld.Request.RequestId, Zip(overlapOld).Id)); await Complete(overlapNew);
        await commands.Enqueue(project, overlapNew.Request.RequestId, Zip(overlapNew).Id, "delete", Guid.NewGuid(), token);
        await commands.ProcessNext(token);
        Check(File.Exists(Zip(overlapOld).Path) && Zip(overlapOld).Commands!.Last() is { State: "Failed", MutationStarted: false }, "Cleanup ignored pending action on replacement owned by a different queue job");
        await commands.ProcessNext(token); Check(File.Exists(Zip(overlapOld).Path) && !File.Exists(Zip(overlapNew).Path) && Directory.Exists(directory), "Overlapping explicit new-ZIP deletion lost the retained old ZIP/worktree");
        settings.Disabled = true; try { await Enqueue(); throw new Exception("Disabled owner accepted backup"); } catch (InvalidOperationException) { } settings.Disabled = false;
        var enter = typeof(WorktreeBackupAdmission).GetMethod("Enter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Task<IDisposable> Enter(CancellationToken ct) => (Task<IDisposable>)enter.Invoke(admission, [ct])!;
        using (var held = await Enter(token))
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var waiters = new List<Task<IDisposable>>(); for (var i = 0; i < 16; i++) waiters.Add(Enter(cancel.Token));
            Check(waiters.All(task => !task.IsCompleted), "Admission did not enforce one active request");
            try { using var excess = await Enter(token); throw new Exception("Admission queue was unbounded"); } catch (InvalidOperationException e) { Check(e.Message.Contains("заполнена"), e.Message); }
            cancel.Cancel(); foreach (var waiter in waiters) { try { using var value = await waiter; throw new Exception("Canceled waiter entered"); } catch (OperationCanceledException) { } }
        }
        using (var reusable = await Enter(token)) { }
        using (var gitLease = PluginGit.Lease(common))
        { try { await Enqueue(); throw new Exception("Backup API bypassed worker repository lease"); } catch (InvalidOperationException e) { Check(e.Message.Contains("уже выполняется"), e.Message); } }
        Check(await File.ReadAllTextAsync(Path.Combine(target, "secret.txt"), token) == "external", "External target changed");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, userDataChanged = false, checks = new[] { "backup keeps files/index/registration/ref", "full history + literal links", "selected old ZIP protected while pending/Unknown", "only verified successful replacement deletes old ZIP", "archive-only rejects branch deletion", "separate worktree deletion keeps ZIP", "missing worktree rejected", "full restore after source GC with staged/working/untracked and literal links", "no upstream", "re-archive restored worktree replaces ZIP only", "delete ZIP keeps worktree", "disabled owner denied" } }), token);
        Console.WriteLine("PASS backup/full restore/independent archive-worktree lifecycle: " + output);

        Task<string> Git(string path, params string[] args) => Process(path, "git", args);
        async Task<string> Process(string path, string executable, params string[] args)
        { var start = new ProcessStartInfo(executable) { WorkingDirectory = path, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in args) start.ArgumentList.Add(arg); using var process = System.Diagnostics.Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token); var text = await stdout; var error = await stderr; Check(process.ExitCode == 0, executable + ": " + error); return text.Trim(); }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class Projects(Guid id, string root) : IPluginProjectContext
    { public Task<string> RepositoryAsync(Guid project, CancellationToken token) => project == id ? Task.FromResult(root) : throw new KeyNotFoundException(); public Task DemandIdleAsync(Guid project, string path, CancellationToken token) => project == id ? Task.CompletedTask : throw new KeyNotFoundException(); }
    private sealed class Settings : IPluginProjectSettings
    { internal bool Disabled; public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled ? new HashSet<string> { "git-worktrees" } : new HashSet<string>()); public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException(); }
}
