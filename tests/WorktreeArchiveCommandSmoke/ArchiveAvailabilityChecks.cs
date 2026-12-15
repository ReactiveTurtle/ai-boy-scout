using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;

internal static class ArchiveAvailabilityChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-archive-lifecycle", "availability-" + Guid.NewGuid().ToString("N")));
        var repository = Path.Combine(output, "repository"); Directory.CreateDirectory(repository);
        var start = new ProcessStartInfo("git") { WorkingDirectory = repository, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "init", "--initial-branch=main" }) start.ArgumentList.Add(argument);
        using (var process = Process.Start(start)!) { var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stderr); await stdout; }
        var project = Guid.NewGuid(); var data = Path.Combine(output, "queue");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = data }).Build();
        var store = new RemovalQueueStore(config); using var reader = new ArchiveAvailabilityReader(store, TimeProvider.System);
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<IPluginProjectScope>(new Scope(project)); serviceCollection.AddSingleton<IPluginProjectSettings>(new Settings());
        serviceCollection.AddSingleton(reader); using var services = serviceCollection.BuildServiceProvider();
        var commands = new ArchiveCommands(store, new Projects(project, repository), services, TimeProvider.System);
        var jobs = new Dictionary<string, QueuedRemoval>();
        foreach (var name in new[] { "complete", "incomplete", "missing", "missing-unverified", "not-created", "unverified", "wrong-path", "directory", "pending" })
        {
            var id = Guid.NewGuid(); var path = Path.Combine(data, "archives", project.ToString("N"), id.ToString("N") + ".zip");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (name == "directory") Directory.CreateDirectory(path);
            else if (name is not ("missing" or "missing-unverified" or "not-created")) await File.WriteAllTextAsync(path, "owned fixture bytes", token);
            var file = new WorktreeArchive(id, name == "not-created" ? null : name == "wrong-path" ? Path.Combine(output, "foreign.zip") : path,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), name != "incomplete", "snapshot", [],
                name is "unverified" or "missing-unverified" ? null : new(new string('A', 64), 19, 1, 1));
            var request = new Remove(Guid.NewGuid(), Path.Combine(output, "worktree-" + name), new string('b', 40), "feature/" + name, ArchiveWorktree: true);
            var job = new QueuedRemoval(project, repository, Path.Combine(repository, ".git"), request, "identity", DateTimeOffset.UtcNow,
                name == "pending" ? "Unknown" : "Completed", Archive: new([file]));
            await store.Change(rows => { rows.Add(job); return true; }, token); jobs[name] = job;
        }
        var statuses = await reader.Read(store.Read(), token);
        ArchiveAvailability Status(string name) => statuses[jobs[name].Archive!.Archives[0].Id];
        Check(Status("complete").State == "Present" && Status("complete").CanRestore && Status("complete").CanDelete, "Complete present archive lost available actions");
        Check(Status("incomplete").State == "Present" && !Status("incomplete").CanRestore && Status("incomplete").CanDelete, "Incomplete archive was treated as absent");
        foreach (var name in new[] { "missing", "missing-unverified" }) Check(Status(name).State == "Missing" && !Status(name).CanDelete && Status(name).Message.Contains("отсутствует"), "Physical missing must take precedence over a missing fingerprint");
        Check(Status("not-created").State == "NotCreated", "No saved ZIP path is not a partial file");
        Check(Status("unverified").State == "Unverified" && Status("unverified").Message.Contains("найден") && Status("unverified").CanDelete && !Status("unverified").CanRestore && Status("unverified").DeleteCurrentVersion is not null, "Legacy ZIP must allow explicitly selected deletion, not restore or fingerprint adoption");
        Check(Status("unverified").Message == "Файл ZIP найден, но его исходная контрольная сумма не сохранена.", "The ZIP status must not repeat actions already visible as buttons");
        foreach (var name in new[] { "wrong-path", "directory" }) Check(Status(name).State == "Unavailable" && Status(name).ObservedAt is null, "Address/type failure is not confirmed absence");
        Check(Status("pending").State == "Present" && !Status("pending").CanDelete && Status("pending").DeleteDisabledReason!.Contains("не завершена"), "Unknown operation lost fencing or was reported as missing");
        var view = store.View(project, availability: statuses);
        Check(view.Single(value => value.RequestId == jobs["missing"].Request.RequestId).Archive!.Archives[0].Availability!.State == "Missing", "Owner queue projection lost physical evidence");
        foreach (var (name, action, expected) in new[] { ("missing", "delete", "отсутствует"), ("missing-unverified", "delete", "отсутствует"),
            ("not-created", "delete", "не создан"), ("unverified", "delete", "Подтвердите удаление"), ("pending", "delete", "не завершена"), ("incomplete", "restore", "успешное создание архива не подтверждено") })
        {
            var job = jobs[name];
            try { await commands.Enqueue(project, job.Request.RequestId, job.Archive!.Archives[0].Id, action, Guid.NewGuid(), token); throw new Exception("Unexpected admission: " + name); }
            catch (InvalidOperationException error) { Check(error.Message.Contains(expected), name + ": " + error.Message); }
        }
        var complete = jobs["complete"]; var archive = complete.Archive!.Archives[0]; var operation = Guid.NewGuid();
        var admitted = await commands.Enqueue(project, complete.Request.RequestId, archive.Id, "delete", operation, token);
        File.Delete(archive.Path!); // Own scratch file only, no worker/native worktree action.
        var replay = await commands.Enqueue(project, complete.Request.RequestId, archive.Id, "delete", operation, token);
        Check(replay == admitted, "A missing file changed exact original admission replay");

        // Hold the real shared lane, not one semaphore per HTTP request. This is
        // reflection-only fixture control; no test callback exists in production.
        var lane = (SemaphoreSlim)typeof(ArchiveAvailabilityReader).GetField("lane", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(reader)!;
        await lane.WaitAsync(token); using var canceled = new CancellationTokenSource();
        var waiting = Enumerable.Range(0, 17).Select(_ => reader.Read([], canceled.Token)).ToArray();
        try { await reader.Read([], token); throw new Exception("Bounded queue admitted request18"); }
        catch (InvalidOperationException error) { Check(error.Message.Contains("занята"), "Wrong backpressure error"); }
        canceled.Cancel();
        foreach (var task in waiting) { try { await task; throw new Exception("Canceled waiter succeeded"); } catch (OperationCanceledException) { } }
        lane.Release(); Check((await reader.Read([jobs["missing"]], token)).Values.Single().State == "Missing", "Canceled waiter leaked admission or lane");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, realUserArchivesChanged = false,
            metadataOnly = true, checks = new[] { "present/incomplete/missing/not-created/unverified/unavailable separate", "specific admission refusal and no legacy fingerprint adoption", "Unknown fence and exact replay preserved after disappearance", "single shared lane/bounded17 admission/canceled waiter cleanup" } }), token);
        Console.WriteLine("PASS native archive availability/precise admission/queue cancellation: " + output);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
