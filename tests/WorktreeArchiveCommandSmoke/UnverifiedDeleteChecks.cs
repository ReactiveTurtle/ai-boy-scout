using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;

internal static class UnverifiedDeleteChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-archive-lifecycle", "delete-unverified-" + Guid.NewGuid().ToString("N")));
        var repository = Path.Combine(output, "repository"); Directory.CreateDirectory(repository);
        var start = new ProcessStartInfo("git") { WorkingDirectory = repository, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "init", "--initial-branch=main" }) start.ArgumentList.Add(argument);
        using (var process = Process.Start(start)!) { var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stderr); await stdout; }
        var project = Guid.NewGuid(); var settings = new SwitchSettings();
        var data = Path.Combine(output, "queue");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = data }).Build();
        var store = new RemovalQueueStore(config); using var reader = new ArchiveAvailabilityReader(store, TimeProvider.System);
        var servicesCollection = new ServiceCollection(); servicesCollection.AddSingleton<IPluginProjectScope>(new Scope(project));
        servicesCollection.AddSingleton<IPluginProjectSettings>(settings); servicesCollection.AddSingleton(reader);
        using var services = servicesCollection.BuildServiceProvider();
        ArchiveCommands Owner() => new(store, new Projects(project, repository), services, TimeProvider.System);
        var commands = Owner();
        var sentinel = Path.Combine(output, "unrelated.zip"); await File.WriteAllTextAsync(sentinel, "not this archive", token);
        async Task<QueuedRemoval> Fixture(string name, bool knownStamp = false)
        {
            var id = Guid.NewGuid(); var path = Path.Combine(data, "archives", project.ToString("N"), id.ToString("N") + ".zip");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) { using var text = new StreamWriter(zip.CreateEntry("own.txt").Open()); text.Write("owned scratch bytes"); }
            var file = new WorktreeArchive(id, path, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), false, "snapshot", ["historical warning"], knownStamp ? Stamp(path) : null);
            var job = new QueuedRemoval(project, repository, Path.Combine(repository, ".git"), new Remove(Guid.NewGuid(), Path.Combine(output, name), new string('b', 40), "feature/" + name, ArchiveWorktree: true),
                "identity", DateTimeOffset.UtcNow, "Completed", Archive: new([file]));
            await store.Change(rows => { rows.Add(job); return true; }, token); return job;
        }
        async Task<ArchiveAvailability> View(QueuedRemoval job) => (await reader.Read([Current(job)], token))[job.Archive!.Archives.Single().Id];
        QueuedRemoval Current(QueuedRemoval job) => store.Read().Single(row => row.Request.RequestId == job.Request.RequestId);
        WorktreeArchive FileRecord(QueuedRemoval job) => Current(job).Archive!.Archives.Single();
        async Task ChangeCommand(QueuedRemoval job, Func<ArchiveCommand, ArchiveCommand> change) => await store.Change(rows => {
            var at = rows.FindIndex(row => row.Request.RequestId == job.Request.RequestId); var current = rows[at]; var file = current.Archive!.Archives.Single();
            rows[at] = current with { Archive = current.Archive with { Archives = [file with { Commands = [change(file.Commands!.Single())] }] } }; return true;
        }, token);
        async Task Refused(Func<Task<ArchiveCommand>> action, string reason)
        { try { await action(); throw new Exception("Unexpected admission: " + reason); } catch (InvalidOperationException error) { Check(error.Message.Contains(reason), error.Message); } }
        Task<ArchiveCommand> Enqueue(QueuedRemoval job, Guid id, string? version, string action = "delete") => commands.Enqueue(project, job.Request.RequestId, job.Archive!.Archives.Single().Id, action, id, token, version);

        var own = await Fixture("own"); var availability = await View(own); var version = availability.DeleteCurrentVersion!;
        Check(availability.State == "Unverified" && availability.CanDelete && !availability.CanRestore && version is not null, "Missing original checksum lost explicit delete or enabled restore");
        await Refused(() => Enqueue(own, Guid.NewGuid(), null), "Подтвердите удаление");
        await Refused(() => Enqueue(own, Guid.NewGuid(), null, "restore"), "контрольная сумма");
        await Refused(() => Enqueue(own, Guid.NewGuid(), version + "changed"), "изменился");
        settings.Disabled = true; await Refused(() => Enqueue(own, Guid.NewGuid(), version), "выключен"); settings.Disabled = false;
        var id = Guid.NewGuid(); var admitted = await Enqueue(own, id, version);
        Check(await Enqueue(own, id, version) == admitted, "Pending exact replay changed admission");
        await Refused(() => Enqueue(own, id, version + "changed"), "RequestId");
        await Owner().ProcessNext(token); var deleted = FileRecord(own); var completed = deleted.Commands!.Single();
        Check(completed.State == "Completed" && completed.MutationStarted && completed.DeletionStamp is not null, "Scratch deletion was not executed/journaled");
        Check(!File.Exists(deleted.Path) && deleted.FileStamp is null && deleted.Complete == false, "Deleted wrong file or adopted original fingerprint/changed history");
        Check((await Enqueue(own, id, version)).State == "Completed", "Replay after disappearance failed");
        await ChangeCommand(own, command => command with { State = "Running" }); await Owner().Recover(token);
        Check(FileRecord(own).Commands!.Single().State == "Completed", "Exact current-file receipt did not recover");
        await ChangeCommand(own, command => command with { State = "Running", DeletionStamp = command.DeletionStamp! with { Hash = new string('A', 64) } });
        await Owner().Recover(token); Check(FileRecord(own).Commands!.Single().State == "Unknown", "Wrong SHA was accepted as exact receipt");
        Check(!(await View(own)).CanDelete, "Unknown mutation lost protection");

        var changed = await Fixture("changed-before-worker"); var selected = (await View(changed)).DeleteCurrentVersion!;
        await Enqueue(changed, Guid.NewGuid(), selected); await File.AppendAllTextAsync(changed.Archive!.Archives.Single().Path!, "changed", token);
        await Owner().ProcessNext(token); var refused = FileRecord(changed);
        Check(File.Exists(refused.Path) && refused.Commands!.Single() is { State: "Failed", MutationStarted: false, DeletionStamp: null }, "Changed queued file was deleted or rebound");

        var bound = await Fixture("changed-after-binding"); var path = bound.Archive!.Archives.Single().Path!; var stamp = Stamp(path);
        await Enqueue(bound, Guid.NewGuid(), (await View(bound)).DeleteCurrentVersion);
        await ChangeCommand(bound, command => command with { State = "Running", DeletionStamp = stamp });
        var bytes = await File.ReadAllBytesAsync(path, token); bytes[^1] ^= 1; await File.WriteAllBytesAsync(path, bytes, token);
        File.SetLastWriteTimeUtc(path, new DateTime(stamp.Modified, DateTimeKind.Utc));
        await Owner().Recover(token); await Owner().ProcessNext(token);
        Check(File.Exists(path) && FileRecord(bound).Commands!.Single() is { State: "Failed", MutationStarted: false }, "Same metadata changed bytes overwrote the bound checksum");
        Check(FileRecord(bound).Commands!.Single().DeletionStamp == stamp && FileRecord(bound).FileStamp is null, "Restart rebound SHA or adopted a legacy archive");

        var known = await Fixture("known-checksum", knownStamp: true);
        await Refused(() => Enqueue(known, Guid.NewGuid(), version), "контрольной суммы");
        await Enqueue(known, Guid.NewGuid(), null); await File.AppendAllTextAsync(known.Archive!.Archives.Single().Path!, "changed", token);
        await Owner().ProcessNext(token);
        Check(File.Exists(FileRecord(known).Path) && FileRecord(known).Commands!.Single() is { State: "Failed", MutationStarted: false }, "Original-checksum mismatch guard was bypassed");
        Check(await File.ReadAllTextAsync(sentinel, token) == "not this archive", "Unrelated ZIP changed");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, installed = false, realUserArchivesChanged = false,
            checks = new[] { "actual scratch ZIP admission/worker/SHA/delete/receipt", "missing consent/stale version/disabled refused", "restore and source fingerprint unchanged", "exact replay after deletion and recovery", "wrong receipt SHA remains Unknown", "changed queued metadata or bound bytes retained", "known original-checksum mismatch retained", "unrelated file unchanged" } }), token);
        Console.WriteLine("PASS native delete-unverified ZIP/lifecycle/hash/replay guards: " + output);
    }
    private static ArchiveFileStamp Stamp(string path) => new(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), new FileInfo(path).Length, File.GetCreationTimeUtc(path).Ticks, File.GetLastWriteTimeUtc(path).Ticks);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class SwitchSettings : IPluginProjectSettings
    {
        public bool Disabled;
        public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled ? new HashSet<string> { "git-worktrees" } : new HashSet<string>());
        public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
    }
}
