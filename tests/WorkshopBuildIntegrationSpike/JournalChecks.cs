using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using ModuleContracts.Inbox;
using TodoGraph.Api.Workshop;

internal static class JournalChecks
{
    internal const string Content = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>IntegrationProof</AssemblyName><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App"/><ProjectReference Include="../../../Modules/Contracts/ModuleContracts.csproj"/></ItemGroup></Project>""";

    internal static async Task RunAsync(string output)
    {
        var normal = await Fixture(output);
        var id = Guid.NewGuid();
        var journal = new WorkshopBuildIntegrationJournal(normal.Journal);
        await journal.ProposeAsync(id, normal.Plan, CancellationToken.None);
        Check((await journal.ProposeAsync(id, normal.Plan, CancellationToken.None)).State == "Proposed", "Exact proposal replay changed its receipt.");
        Check(!File.Exists(Path.Combine(normal.Plugin.Directory, "IntegrationProof.csproj")), "Proposal created an unapproved source project.");
        using (Lock(normal.Plan.Root)) await Reject(() => journal.ApplyAsync(id, normal.Plugin, Answer(id, normal.Plan), Current, CancellationToken.None));
        await Bind(journal, id, normal.Plan);
        using (Lock(normal.Plan.Root))
        {
            var yes = Answer(id, normal.Plan);
            await Reject(() => journal.ApplyAsync(id, normal.Plugin, yes with { ExternalId = "foreign" }, Current, CancellationToken.None));
            await Reject(() => journal.ApplyAsync(id, normal.Plugin, yes with { Id = 999 }, Current, CancellationToken.None));
            await Reject(() => journal.BindRequestAsync(id, yes with { Id = 999 }, false, CancellationToken.None));
            await Reject(() => journal.ApplyAsync(id, normal.Plugin, yes with { Status = "pending" }, Current, CancellationToken.None));
            await Reject(() => journal.ApplyAsync(id, normal.Plugin, yes with { Reply = new("Отказаться", "fixture-human") }, Current, CancellationToken.None));
            await Reject(() => journal.ApplyAsync(id, normal.Plugin with { ProjectId = Guid.NewGuid() }, yes, Current, CancellationToken.None));
            await Reject(() => journal.ApplyAsync(id, normal.Plugin, yes, _ => throw new UnauthorizedAccessException("Stopped original fixture assignment"), CancellationToken.None));
            var applied = await journal.ApplyAsync(id, normal.Plugin, yes, Current, CancellationToken.None);
            Check(applied.State == "Completed", "Approved metadata transaction did not complete.");
        }
        Check(await File.ReadAllTextAsync(Path.Combine(normal.Plugin.Directory, "IntegrationProof.csproj")) == Content, "Wrong project content was applied.");
        var projectPath = Path.Combine(normal.Plugin.Directory, "IntegrationProof.csproj");
        await File.WriteAllTextAsync(projectPath, "USER EDIT AFTER COMPLETION");
        var replay = await journal.ApplyAsync(id, normal.Plugin, Answer(id, normal.Plan), Current, CancellationToken.None);
        Check(replay.State == "Completed" && await File.ReadAllTextAsync(projectPath) == "USER EDIT AFTER COMPLETION", "Completed replay overwrote later user work.");

        var stale = await Fixture(output);
        var staleId = Guid.NewGuid(); var staleJournal = new WorkshopBuildIntegrationJournal(stale.Journal);
        await staleJournal.ProposeAsync(staleId, stale.Plan, CancellationToken.None);
        await Bind(staleJournal, staleId, stale.Plan);
        await File.WriteAllTextAsync(Path.Combine(stale.Plugin.Directory, "README.md"), "Changed after consent scope was prepared");
        using (Lock(stale.Plan.Root)) await Reject(() => staleJournal.ApplyAsync(staleId, stale.Plugin, Answer(staleId, stale.Plan), Current, CancellationToken.None));
        Check(!File.Exists(Path.Combine(stale.Plugin.Directory, "IntegrationProof.csproj")), "Stale source was integrated.");

        var partial = await Fixture(output);
        var partialId = Guid.NewGuid();
        var interrupted = new WorkshopBuildIntegrationJournal(partial.Journal, index => index == 0 ? throw new IOException("Owned interruption after first metadata write") : Task.CompletedTask);
        await interrupted.ProposeAsync(partialId, partial.Plan, CancellationToken.None);
        await Bind(interrupted, partialId, partial.Plan);
        using (Lock(partial.Plan.Root)) await Reject(() => interrupted.ApplyAsync(partialId, partial.Plugin, Answer(partialId, partial.Plan), Current, CancellationToken.None));
        var restored = new WorkshopBuildIntegrationJournal(partial.Journal);
        var observation = await restored.ReconcileAsync(partialId, partial.Plugin, Current, CancellationToken.None);
        Check(observation.State == "RepairRequired" && observation.Files.SequenceEqual(["After", "Before", "Before"]), "Partial write was hidden or replayed during reconciliation.");
        Check(!File.Exists(Path.Combine(partial.Plugin.Directory, "IntegrationProof.csproj")), "An unclassified source project escaped before metadata commit.");
        using (Lock(partial.Plan.Root))
        {
            await Reject(() => restored.ApplyAsync(partialId, partial.Plugin, Answer(partialId, partial.Plan), Current, CancellationToken.None));
            await Reject(() => restored.CompleteAfterReapprovalAsync(partialId, partial.Plugin, Answer(partialId, partial.Plan), Current, CancellationToken.None));
            await Reject(() => restored.CompleteAfterReapprovalAsync(partialId, partial.Plugin, Answer(partialId, partial.Plan, repair: true), Current, CancellationToken.None));
            await Bind(restored, partialId, partial.Plan, repair: true);
            Check((await restored.CompleteAfterReapprovalAsync(partialId, partial.Plugin, Answer(partialId, partial.Plan, repair: true), Current, CancellationToken.None)).State == "Completed", "Exact repair approval did not finish the original plan.");
        }

        var committed = await Fixture(output); var committedId = Guid.NewGuid();
        var lostAck = new WorkshopBuildIntegrationJournal(committed.Journal, index => index == 2 ? throw new IOException("Owned lost acknowledgement after project write") : Task.CompletedTask);
        await lostAck.ProposeAsync(committedId, committed.Plan, CancellationToken.None);
        await Bind(lostAck, committedId, committed.Plan);
        using (Lock(committed.Plan.Root)) await Reject(() => lostAck.ApplyAsync(committedId, committed.Plugin, Answer(committedId, committed.Plan), Current, CancellationToken.None));
        Check((await new WorkshopBuildIntegrationJournal(committed.Journal).ReconcileAsync(committedId, committed.Plugin, Current, CancellationToken.None)).State == "Completed", "Fully committed lost acknowledgement was not reconciled by observation.");

        var conflict = await Fixture(output); var conflictId = Guid.NewGuid();
        var crashing = new WorkshopBuildIntegrationJournal(conflict.Journal, _ => throw new IOException("Owned interruption"));
        await crashing.ProposeAsync(conflictId, conflict.Plan, CancellationToken.None);
        await Bind(crashing, conflictId, conflict.Plan);
        using (Lock(conflict.Plan.Root)) await Reject(() => crashing.ApplyAsync(conflictId, conflict.Plugin, Answer(conflictId, conflict.Plan), Current, CancellationToken.None));
        var modules = Path.Combine(conflict.Plan.Root, "src/Modules/modules.json");
        await File.WriteAllTextAsync(modules, "INDEPENDENT USER EDIT");
        var recovery = new WorkshopBuildIntegrationJournal(conflict.Journal);
        await Bind(recovery, conflictId, conflict.Plan, repair: true);
        Check((await recovery.ReconcileAsync(conflictId, conflict.Plugin, Current, CancellationToken.None)).State == "Conflict", "Diverged metadata was presented as recoverable without a decision.");
        using (Lock(conflict.Plan.Root)) await Reject(() => recovery.CompleteAfterReapprovalAsync(conflictId, conflict.Plugin, Answer(conflictId, conflict.Plan, repair: true), Current, CancellationToken.None));
        Check(await File.ReadAllTextAsync(modules) == "INDEPENDENT USER EDIT", "Recovery overwrote another author's metadata.");

        var unlocked = await Fixture(output); var unlockedId = Guid.NewGuid();
        var noLock = new WorkshopBuildIntegrationJournal(unlocked.Journal);
        await noLock.ProposeAsync(unlockedId, unlocked.Plan, CancellationToken.None);
        await Bind(noLock, unlockedId, unlocked.Plan);
        using (Lock(unlocked.Plan.Root)) { }
        await Reject(() => noLock.ApplyAsync(unlockedId, unlocked.Plugin, Answer(unlockedId, unlocked.Plan), Current, CancellationToken.None));

        var alreadyWritten = await Fixture(output, existingProject: true); var existingId = Guid.NewGuid();
        var existing = new WorkshopBuildIntegrationJournal(alreadyWritten.Journal);
        await existing.ProposeAsync(existingId, alreadyWritten.Plan, CancellationToken.None);
        await Bind(existing, existingId, alreadyWritten.Plan);
        using (Lock(alreadyWritten.Plan.Root)) Check((await existing.ApplyAsync(existingId, alreadyWritten.Plugin, Answer(existingId, alreadyWritten.Plan), Current, CancellationToken.None)).State == "Completed", "An existing unchanged unclassified project could not be enrolled.");

        var tampered = await Fixture(output);
        tampered.Plan.Files[0].After[0] ^= 1;
        await Reject(() => new WorkshopBuildIntegrationJournal(tampered.Journal).ProposeAsync(Guid.NewGuid(), tampered.Plan, CancellationToken.None));
        await Reject(() => noLock.ProposeAsync(unlockedId, normal.Plan, CancellationToken.None));

        var duringWrite = await Fixture(output); var duringWriteId = Guid.NewGuid();
        var foreignSolution = Path.Combine(duringWrite.Plan.Root, "BoyScout.sln");
        var changing = new WorkshopBuildIntegrationJournal(duringWrite.Journal, async index => { if (index == 0) await File.WriteAllTextAsync(foreignSolution, "USER EDIT BETWEEN PHASES"); });
        await changing.ProposeAsync(duringWriteId, duringWrite.Plan, CancellationToken.None);
        await Bind(changing, duringWriteId, duringWrite.Plan);
        using (Lock(duringWrite.Plan.Root)) await Reject(() => changing.ApplyAsync(duringWriteId, duringWrite.Plugin, Answer(duringWriteId, duringWrite.Plan), Current, CancellationToken.None));
        Check(await File.ReadAllTextAsync(foreignSolution) == "USER EDIT BETWEEN PHASES" && !File.Exists(Path.Combine(duringWrite.Plugin.Directory, "IntegrationProof.csproj")), "A between-phase edit was overwritten or source escaped admission.");

        await File.WriteAllTextAsync(Path.Combine(output, "journal-result.json"), JsonSerializer.Serialize(new
        {
            passed = true, ownedFixturesOnly = true, exactAddressedAnswerRequired = true, noExecutionOrInstallation = true,
            sourceWrittenAfterInventory = true, durablePartialIntent = true, noAutomaticReplay = true,
            observationAcknowledgesCommittedPlan = true, separateRepairConsent = true, changedSourceAndMetadataPreserved = true,
            completedReplayPreservesLaterUserEdits = true, actualLockHandleRequired = true,
            limits = new[] { "Human answers are owned contract fixtures, not live AInbox", "No workshop/UI/agent wiring yet", "No real repository metadata mutated" }
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS owned integration journal: exact approval, interruption/reopen/repair/conflict/lost-ack/no-replay/lock guards: " + output);
    }

    private static Task Current(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    internal static InboxTextRequest Answer(Guid id, WorkshopBuildIntegrationPlan plan, bool repair = false) =>
        new(repair ? 2 : 1, (repair ? "workshop-build-repair-" : "workshop-build-") + id.ToString("N"), "answered", new((repair ? "Завершить интеграцию " : "Включить в сборку ") + plan.Fingerprint, "fixture-human"));
    internal static async Task Bind(WorkshopBuildIntegrationJournal journal, Guid id, WorkshopBuildIntegrationPlan plan, bool repair = false) =>
        _ = await journal.BindRequestAsync(id, Answer(id, plan, repair) with { Status = "pending", Reply = null }, repair, CancellationToken.None);

    internal static async Task<(WorkshopSourcePlugin Plugin, WorkshopBuildIntegrationPlan Plan, string Journal)> Fixture(string output, bool existingProject = false)
    {
        var root = Path.Combine(output, "transaction-" + Guid.NewGuid().ToString("N"));
        var modules = Path.Combine(root, "src/Modules/modules.json"); Directory.CreateDirectory(Path.GetDirectoryName(modules)!);
        await File.WriteAllBytesAsync(modules, await File.ReadAllBytesAsync("src/Modules/modules.json"));
        await File.WriteAllBytesAsync(Path.Combine(root, "BoyScout.sln"), await File.ReadAllBytesAsync("BoyScout.sln"));
        var directory = Path.Combine(root, "src/Plugins/Optional/integration-proof"); Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), """{"id":"integration-proof","name":"Owned journal proof","version":"1.0.0","apiVersion":1,"assembly":"IntegrationProof.dll","contributions":[]}""");
        if (existingProject) await File.WriteAllTextAsync(Path.Combine(directory, "IntegrationProof.csproj"), Content);
        var plugin = new WorkshopSourcePlugin(WorkshopPluginCatalog.Key("todograph", root, directory), "todograph", "Owned", Guid.NewGuid(), root, directory, "integration-proof", "Owned journal proof");
        var expectedRevision = existingProject ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Content))) : "absent";
        var plan = await WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, "IntegrationProof.csproj", expectedRevision, Content, CancellationToken.None);
        return (plugin, plan, Path.Combine(root, "owned-journal"));
    }
    internal static FileStream Lock(string root)
    {
        // The outer test already owns the real invoke-verify lock. This additional
        // handle models that same admission for metadata in the owned fake root.
        var directory = Path.Combine(root, "artifacts"); Directory.CreateDirectory(directory);
        var stream = new FileStream(Path.Combine(directory, "build-test.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { sessionId = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION") });
        stream.Write(bytes); stream.Flush(true); return stream;
    }
    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or IOException) { return; }
        throw new Exception("A denied/stale/interrupted transaction was incorrectly accepted.");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
