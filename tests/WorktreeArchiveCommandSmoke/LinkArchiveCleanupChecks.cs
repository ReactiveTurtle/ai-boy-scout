using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;

internal static class LinkArchiveCleanupChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-archive-lifecycle", "links-cleanup-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "repository"); var data = Path.Combine(output, "queue"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Archive fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "tracked.txt"), "base", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
        var head = await Git(root, "rev-parse", "HEAD"); var common = Path.Combine(root, ".git"); var project = Guid.NewGuid();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = data }).Build();
        var store = new RemovalQueueStore(config); var projects = new OwnProjects(project, root); using var reader = new ArchiveAvailabilityReader(store, TimeProvider.System);
        var registrations = new ServiceCollection(); registrations.AddSingleton<IPluginProjectScope>(new Scope(project));
        registrations.AddSingleton<IPluginWorktreeMutations, OwnMutationImport>();
        registrations.AddSingleton<IPluginProjectSettings>(new Settings()); registrations.AddSingleton(reader); using var services = registrations.BuildServiceProvider();
        var archived = new ArchivedRemoval(store, new ArchiveSettings(store), projects, services);
        var commands = new ArchiveCommands(store, projects, services, TimeProvider.System);
        var target = Path.Combine(output, "external-target"); Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "external-secret.txt"), "never copy or delete this target", token);
        var guard = typeof(ArchivedRemoval).Assembly.GetType("TodoGraph.GitWorktreesPlugin.UnavailableWorktree")!.GetMethod("Guard", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<QueuedRemoval> Fixture(string name, bool consent = true, bool stamp = true)
        {
            var directory = Path.Combine(output, name); await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", "feature/" + name, "--", directory, head);
            await File.WriteAllTextAsync(Path.Combine(directory, "tracked.txt"), "staged " + name, token); await Git(directory, "add", "tracked.txt");
            await File.WriteAllTextAsync(Path.Combine(directory, "tracked.txt"), "working " + name, token);
            var link = Path.Combine(directory, "node_modules");
            if (OperatingSystem.IsWindows()) await Process(root, "cmd.exe", "/d", "/c", "mklink", "/J", link, target);
            else Directory.CreateSymbolicLink(link, target);
            var request = new Remove(Guid.NewGuid(), directory, head, "feature/" + name, ArchiveWorktree: true);
            var identity = await (Task<(string Admin, string Identity)>)guard.Invoke(null, [root, common, request, data, token])!;
            var id = Guid.NewGuid(); var oldPath = Path.Combine(data, "archives", project.ToString("N"), id.ToString("N") + ".zip"); Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
            using (var zip = ZipFile.Open(oldPath, ZipArchiveMode.Create)) { using var writer = new StreamWriter(zip.CreateEntry("old.txt").Open()); writer.Write("failed prior attempt"); }
            var old = new WorktreeArchive(id, oldPath, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), false, "legacy-snapshot", ["legacy link warning"], stamp ? Stamp(oldPath) : null);
            var job = new QueuedRemoval(project, root, common, request, identity.Identity, DateTimeOffset.UtcNow, "Deferred", Archive: new([old]));
            await store.Change(rows => { rows.Add(job); return true; }, token);
            await archived.Resume(project, request.RequestId, token, consent);
            await store.SetState(request.RequestId, "Waiting", "Running", null, token); return Current(job);
        }
        QueuedRemoval Current(QueuedRemoval job) => store.Read().Single(row => row.Request.RequestId == job.Request.RequestId);
        WorktreeArchive Old(QueuedRemoval job) => Current(job).Archive!.Archives.First();
        WorktreeArchive Latest(QueuedRemoval job) => Current(job).Archive!.Archives.Last();
        async Task<ArchiveRemovalResult> Complete(QueuedRemoval job, string state = "Completed")
        {
            var result = await archived.Run(job, token); Check(result.State == "Completed", result.State + ": " + result.Message);
            await store.SetState(job.Request.RequestId, "Running", state, result.Message, token); return result;
        }

        var links = await Fixture("links"); Check(Current(links).Archive!.FailedAttemptsToDiscard!.SequenceEqual(new[] { Old(links).Id }), "Resume consent did not bind existing failed IDs");
        var result = await archived.Run(links, token); Check(result.State == "Completed", result.State + ": " + result.Message);
        Check(File.Exists(Old(links).Path), "Old ZIP deleted before successful operation was durable"); await commands.ProcessNext(token);
        Check(File.Exists(Old(links).Path), "Running source operation permitted cleanup");
        await store.SetState(links.Request.RequestId, "Running", "Completed", result.Message, token);
        var replacement = Latest(links); Check(replacement.Complete && replacement.ContainsLinks && replacement.Warnings.Count == 0, "A recorded link still stopped archiving or lost restore fence");
        using (var zip = ZipFile.OpenRead(replacement.Path!))
        {
            using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            var entry = manifest.RootElement.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "files/node_modules");
            Check(entry.GetProperty("link").GetBoolean() && !string.IsNullOrWhiteSpace(entry.GetProperty("linkTarget").GetString()), "Literal link address was not stored");
            Check(!zip.Entries.Any(entry => entry.FullName.Contains("external-secret") || entry.FullName.StartsWith("files/node_modules/")), "External target was read/copied into ZIP");
        }
        Check(!Directory.Exists(links.Request.Directory) && await File.ReadAllTextAsync(Path.Combine(target, "external-secret.txt"), token) == "never copy or delete this target", "Unlink deleted an external target or left worktree");
        Check((await reader.Read([Current(links)], token))[replacement.Id].CanRestore, "Literal-link archive cannot restore full worktree");
        await commands.ProcessNext(token); Check(!File.Exists(Old(links).Path) && Old(links).Commands!.Single().State == "Completed", "Verified replacement did not clean failed ZIP");
        Check(File.Exists(replacement.Path) && await Git(root, "rev-parse", "refs/heads/" + links.Request.ExpectedBranch) == head, "Cleanup deleted replacement/history");
        // Same exact receipts recover without redoing the unlink.
        await store.Change(rows => { var index = rows.FindIndex(row => row.Request.RequestId == links.Request.RequestId); var current = rows[index]; var first = current.Archive!.Archives.First();
            rows[index] = current with { Archive = current.Archive with { Archives = current.Archive.Archives.Select(file => file.Id == first.Id ? first with { Commands = [first.Commands!.Single() with { State = "Running" }] } : file).ToArray() } }; return true; }, token);
        await commands.Recover(token); Check(Old(links).Commands!.Single().State == "Completed", "Cleanup receipt recovery lost exact replacement binding");
        var restoreId = Guid.NewGuid(); await commands.Enqueue(project, links.Request.RequestId, replacement.Id, "restore", restoreId, token); await commands.ProcessNext(token);
        Check(Latest(links).Commands!.Single(command => command.RequestId == restoreId).State == "Completed" && Directory.Exists(links.Request.Directory) &&
            new DirectoryInfo(Path.Combine(links.Request.Directory, "node_modules")).LinkTarget == target && File.Exists(replacement.Path), "Literal-link full restore failed or removed ZIP");

        var noConsent = await Fixture("no-consent", consent: false); await Complete(noConsent); await commands.ProcessNext(token);
        Check(File.Exists(Old(noConsent).Path) && Old(noConsent).Commands is null, "Legacy/no-consent operation cleaned old ZIP automatically");
        var unknown = await Fixture("unknown"); await Complete(unknown, "Unknown"); await commands.ProcessNext(token);
        Check(File.Exists(Old(unknown).Path) && Old(unknown).Commands is null, "Unknown source outcome permitted cleanup");
        foreach (var scenario in new[] { "changed-replacement", "missing-replacement", "changed-old", "no-old-stamp" })
        {
            var job = await Fixture(scenario, stamp: scenario != "no-old-stamp"); await Complete(job);
            if (scenario == "missing-replacement") File.Delete(Latest(job).Path!);
            else if (scenario != "no-old-stamp") await File.AppendAllTextAsync(scenario == "changed-old" ? Old(job).Path! : Latest(job).Path!, "tampered", token);
            await commands.ProcessNext(token);
            Check(File.Exists(Old(job).Path) && Old(job).Commands!.Single() is { State: "Failed", MutationStarted: false }, scenario + " deleted the retained ZIP or armed a mutation");
            Check((Old(job).FileStamp is null) == (scenario == "no-old-stamp"), "Legacy fingerprint adopted");
        }

        var permanentSource = await Fixture("permanent-source");
        await store.SetState(permanentSource.Request.RequestId, "Running", "Canceled", "replaced by explicit permanent", token);
        var permanentRequest = new Remove(Guid.NewGuid(), permanentSource.Request.Directory, head, permanentSource.Request.ExpectedBranch, Permanent: true, Replaces: permanentSource.Request.RequestId, CleanupFailedAttempts: true);
        var permanent = new QueuedRemoval(project, root, common, permanentRequest, permanentSource.Identity, DateTimeOffset.UtcNow, "Running", Archive: new([], FailedAttemptsToDiscard: [Old(permanentSource).Id]));
        await store.Change(rows => { rows.Add(permanent); return true; }, token);
        await Complete(permanent); await commands.ProcessNext(token);
        Check(!File.Exists(Old(permanentSource).Path) && Old(permanentSource).Commands!.Single() is { State: "Completed", ReplacementArchiveId: null } &&
            Old(permanentSource).Commands!.Single().CleanupAfterRemovalId == permanentRequest.RequestId, "Successful explicit Permanent did not clean only its failed ZIP");
        Check(await File.ReadAllTextAsync(Path.Combine(target, "external-secret.txt"), token) == "never copy or delete this target", "Permanent cleanup touched the external target");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, realUserWorktreesChanged = false, actualNativeGitAndZip = true,
            checks = new[] { "literal link descriptors/no target traversal", "fresh verified ZIP permits archiving despite links", "link archive restore blocked", "durable successful replacement/explicit Permanent only", "exact cleanup receipt recovery", "no consent/Unknown preserves ZIP", "changed or missing replacement/changed old/no stamp preserves ZIP and does not adopt metadata" } }), token);
        Console.WriteLine("PASS native link archive/failed attempt cleanup: " + output);

        Task<string> Git(string directory, params string[] arguments) => Process(directory, "git", arguments);
        async Task<string> Process(string directory, string executable, params string[] arguments)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); var text = await stdout; var error = await stderr; Check(process.ExitCode == 0, executable + ": " + error); return text.Trim();
        }
    }
    private static ArchiveFileStamp Stamp(string path) => new(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), new FileInfo(path).Length, File.GetCreationTimeUtc(path).Ticks, File.GetLastWriteTimeUtc(path).Ticks);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class OwnProjects(Guid id, string root) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project, CancellationToken token) => project == id ? Task.FromResult(root) : throw new KeyNotFoundException();
        public Task DemandIdleAsync(Guid project, string directory, CancellationToken token) => project == id ? Task.CompletedTask : throw new KeyNotFoundException();
    }
}
