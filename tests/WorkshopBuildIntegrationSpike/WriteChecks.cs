using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Inbox;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.PluginSupport;

internal static class WriteChecks
{
    internal static async Task RunAsync(string output)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var runner = Path.GetFullPath(Path.Combine("tools/WorkshopBuildIntegrationRunner/bin", configuration, "net10.0/WorkshopBuildIntegrationRunner.dll"));
        var fixture = await Fixture("happy"); var id = Guid.NewGuid();
        var modulesBefore = await File.ReadAllBytesAsync(Path.Combine(fixture.Plugin.Repository, "src/Modules/modules.json"), token);
        var slnBefore = await File.ReadAllBytesAsync(Path.Combine(fixture.Plugin.Repository, "BoyScout.sln"), token);
        fixture.Inbox.PausePublication = true;
        await using var tools = fixture.Tools(); await Rules(tools);
        var pending = tools.WriteAsync(id, fixture.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        await fixture.Inbox.Publishing.Task.WaitAsync(token);
        var publishing = (await WorkshopProjectWrite.ReportsAsync(fixture.Receipts, token)).Single();
        Check(publishing.Status == "Publishing" && publishing.InboxRequestId is null && publishing.Files.Count == 3 && publishing.RequestMessage.Contains(publishing.Fingerprint), "Full bounded plan must exist before publication is acknowledged.");
        var modulesWhileWaiting = await File.ReadAllBytesAsync(Path.Combine(fixture.Plugin.Repository, "src/Modules/modules.json"), token);
        var slnWhileWaiting = await File.ReadAllBytesAsync(Path.Combine(fixture.Plugin.Repository, "BoyScout.sln"), token);
        Check(!File.Exists(ProjectPath(fixture)) && modulesBefore.SequenceEqual(modulesWhileWaiting) &&
            slnBefore.SequenceEqual(slnWhileWaiting), "Unapproved write changed source/inventory.");
        await tools.CatalogAsync(token).WaitAsync(TimeSpan.FromSeconds(3), token);
        var duplicate = await tools.WriteAsync(id, fixture.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        Check(duplicate.State == "Publishing" && fixture.Inbox.Publishes == 1, "Concurrent exact replay duplicated delivery or process.");
        await Reject(() => tools.WriteAsync(id, fixture.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content + " ", token));
        await Reject(() => tools.WriteAsync(Guid.NewGuid(), fixture.Plugin.Key, "README.md", "absent", "bypass", token));
        await using (var nextTurn = fixture.Tools(Path.Combine(fixture.Receipts, "next-turn")))
        {
            await Rules(nextTurn);
            await Reject(() => nextTurn.WriteAsync(Guid.NewGuid(), fixture.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token));
        }
        Check(!File.Exists(ProjectPath(fixture)), "A new turn escaped the pending integration fence.");
        fixture.Inbox.ReleasePublication.TrySetResult();
        await fixture.Inbox.Published.Task.WaitAsync(token);
        using (JournalChecks.Lock(fixture.Plugin.Repository))
        {
            fixture.Inbox.Answer("Включить в сборку " + publishing.Fingerprint);
            Check((await pending).State == "Completed", "Addressed approved write did not pass through the real child.");
        }
        Check(await File.ReadAllTextAsync(ProjectPath(fixture), token) == JournalChecks.Content && fixture.Inbox.Resolves == 1, "Wrong project bytes or missing AInbox apply acknowledgement.");
        await File.WriteAllTextAsync(ProjectPath(fixture), "LATER USER EDIT", token);
        Check((await tools.WriteAsync(id, fixture.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)).State == "Completed" && await File.ReadAllTextAsync(ProjectPath(fixture), token) == "LATER USER EDIT", "Completed tool replay overwrote later source.");
        Check((await tools.WriteAsync(Guid.NewGuid(), fixture.Plugin.Key, "README.md", "absent", "ordinary after enrollment", token)).State == "Completed", "Completed fence blocked unrelated ordinary source editing forever.");

        foreach (var decision in new[] { ("Отказаться", "Rejected"), ("Отложить", "Deferred"), ("Отмена", "Cancelled") })
        {
            var denied = await Fixture(decision.Item2); await using var deniedTools = denied.Tools(); await Rules(deniedTools);
            var deniedId = Guid.NewGuid(); var work = deniedTools.WriteAsync(deniedId, denied.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
            await denied.Inbox.Published.Task.WaitAsync(token); denied.Inbox.Answer(decision.Item1);
            Check((await work).State == decision.Item2 && !File.Exists(ProjectPath(denied)), "Non-consent was applied as approval.");
            Check(decision.Item2 == "Rejected" ? denied.Inbox.Resolves == 1 : denied.Inbox.Cancels == 1, "Non-consent was not acknowledged in the original AInbox request.");
            Check((await deniedTools.WriteAsync(deniedId, denied.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)).State == decision.Item2 && denied.Inbox.Publishes == 1, "Refusal/deferral/cancellation was requested again.");
            await Reject(() => deniedTools.WriteAsync(Guid.NewGuid(), denied.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token));
        }

        var stopped = await Fixture("stop"); await using var stoppedTools = stopped.Tools(); await Rules(stoppedTools);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stoppedId = Guid.NewGuid(); var stopping = stoppedTools.WriteAsync(stoppedId, stopped.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, stop.Token);
        await stopped.Inbox.Published.Task.WaitAsync(token); stop.Cancel();
        try { await stopping; throw new Exception("Stopped write completed unexpectedly."); } catch (OperationCanceledException) { }
        Check(!File.Exists(ProjectPath(stopped)), "Stop before consent wrote source.");
        await using (var restored = stopped.Tools(Path.Combine(stopped.Receipts, "recovered-turn")))
        {
            await Rules(restored);
            await Reject(() => restored.WriteAsync(Guid.NewGuid(), stopped.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token));
        }
        var missing = await Fixture("missing-channel", missingInbox: true); await using var missingTools = missing.Tools(); await Rules(missingTools);
        var missingId = Guid.NewGuid();
        Check((await missingTools.WriteAsync(missingId, missing.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)).State == "Blocked" && !File.Exists(ProjectPath(missing)), "Missing channel was treated as consent or delivered wait.");
        var lost = await Fixture("lost-publish"); lost.Inbox.FailPublish = true; await using var lostTools = lost.Tools(); await Rules(lostTools);
        var lostId = Guid.NewGuid();
        Check((await lostTools.WriteAsync(lostId, lost.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)).State == "Unknown", "Unknown publication was reported as delivered.");
        await lostTools.WriteAsync(lostId, lost.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        Check(lost.Inbox.Publishes == 1 && !File.Exists(ProjectPath(lost)), "Unknown publication was blindly repeated.");

        var lostRefusal = await Fixture("lost-refusal-ack"); lostRefusal.Inbox.FailResolve = true;
        await using var refusalTools = lostRefusal.Tools(); await Rules(refusalTools);
        var refusalId = Guid.NewGuid(); var refusing = refusalTools.WriteAsync(refusalId, lostRefusal.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        await lostRefusal.Inbox.Published.Task.WaitAsync(token); lostRefusal.Inbox.Answer("Отказаться");
        Check((await refusing).State == "Rejected" && !File.Exists(ProjectPath(lostRefusal)), "Lost refusal acknowledgement erased the human decision.");
        Check((await refusalTools.WriteAsync(refusalId, lostRefusal.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)).State == "Rejected" && lostRefusal.Inbox.Resolves == 1, "Unknown refusal acknowledgement was blindly retried.");

        var lostCompletion = await Fixture("lost-completion-ack"); lostCompletion.Inbox.FailResolve = true;
        await using var completionTools = lostCompletion.Tools(); await Rules(completionTools);
        var completionId = Guid.NewGuid(); var completing = completionTools.WriteAsync(completionId, lostCompletion.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        await lostCompletion.Inbox.Published.Task.WaitAsync(token);
        var completionReport = (await WorkshopProjectWrite.ReportsAsync(lostCompletion.Receipts, token)).Single();
        using (JournalChecks.Lock(lostCompletion.Plugin.Repository))
        {
            lostCompletion.Inbox.Answer("Включить в сборку " + completionReport.Fingerprint);
            Check((await completing).State == "Completed", "Lost resolve acknowledgement erased committed integration.");
        }
        await File.WriteAllTextAsync(ProjectPath(lostCompletion), "EDIT AFTER LOST RESOLVE", token);
        Check((await completionTools.WriteAsync(completionId, lostCompletion.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)).State == "Completed" &&
            lostCompletion.Inbox.Resolves == 1 && await File.ReadAllTextAsync(ProjectPath(lostCompletion), token) == "EDIT AFTER LOST RESOLVE", "Lost resolve caused a blind apply/ack replay.");

        var foreign = await Fixture("foreign-ainbox"); foreign.Inbox.ForeignReads = true;
        await using var foreignTools = foreign.Tools(); await Rules(foreignTools);
        var foreignResult = await foreignTools.WriteAsync(Guid.NewGuid(), foreign.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        Check(foreignResult.State == "Unknown" && !File.Exists(ProjectPath(foreign)), "Foreign AInbox address was treated as the original consent.");

        var partial = await Fixture("actual-partial"); partial.Authority.DenyAfterMetadata = true;
        await using var partialTools = partial.Tools(); await Rules(partialTools);
        var partialId = Guid.NewGuid(); var partialWork = partialTools.WriteAsync(partialId, partial.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        await partial.Inbox.Published.Task.WaitAsync(token);
        var partialReport = (await WorkshopProjectWrite.ReportsAsync(partial.Receipts, token)).Single();
        using (JournalChecks.Lock(partial.Plugin.Repository))
        {
            partial.Inbox.Answer("Включить в сборку " + partialReport.Fingerprint);
            Check((await partialWork).State == "Unknown", "Revoked phase after first metadata write became automatic completion.");
        }
        Check((await File.ReadAllTextAsync(Path.Combine(partial.Plugin.Repository, "src/Modules/modules.json"), token)).Contains("WorkshopPlugin:integration-proof") && !File.Exists(ProjectPath(partial)), "The owned interruption did not create the intended classified-but-absent partial fixture.");
        partial.Authority.DenyAfterMetadata = false;
        await using (var nextTurn = partial.Tools(Path.Combine(partial.Receipts, "new-turn")))
        { await Rules(nextTurn); await Reject(() => nextTurn.WriteAsync(Guid.NewGuid(), partial.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)); }
        Check(!File.Exists(ProjectPath(partial)) && partial.Inbox.Publishes == 1, "An already-classified absent project escaped its original partial fence.");

        var stale = await Fixture("source-changed"); await using var staleTools = stale.Tools(); await Rules(staleTools);
        var staleWork = staleTools.WriteAsync(Guid.NewGuid(), stale.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token);
        await stale.Inbox.Published.Task.WaitAsync(token);
        await File.WriteAllTextAsync(Path.Combine(stale.Plugin.Directory, "README.md"), "EXTERNAL USER EDIT", token);
        var staleReport = (await WorkshopProjectWrite.ReportsAsync(stale.Receipts, token)).Single();
        using (JournalChecks.Lock(stale.Plugin.Repository))
        {
            stale.Inbox.Answer("Включить в сборку " + staleReport.Fingerprint);
            Check((await staleWork).State == "Unknown", "Changed source inherited prior consent.");
        }
        Check(!File.Exists(ProjectPath(stale)) && await File.ReadAllTextAsync(Path.Combine(stale.Plugin.Directory, "README.md"), token) == "EXTERNAL USER EDIT", "Stale source was written or user work lost.");
        await using (var nextTurn = stale.Tools(Path.Combine(stale.Receipts, "new-turn")))
        { await Rules(nextTurn); await Reject(() => nextTurn.WriteAsync(Guid.NewGuid(), stale.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token)); }

        var unsupported = await Fixture("no-handler", noHandler: true); await using var unsupportedTools = unsupported.Tools(); await Rules(unsupportedTools);
        await Reject(() => unsupportedTools.WriteAsync(Guid.NewGuid(), unsupported.Plugin.Key, "IntegrationProof.csproj", "absent", JournalChecks.Content, token));
        Check(!File.Exists(ProjectPath(unsupported)), "Unconnected host silently used the old plain-write bypass.");
        var descriptor = WorkshopClientMcp.Catalog()["tools"]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == "plugin_write")!["description"]!.GetValue<string>();
        Check(descriptor.Contains("addressed AInbox consent") && descriptor.Contains("another UUID, turn") && descriptor.Contains("source is NOT written"), "Pre-use tool contract does not expose the source-integration boundary.");

        await File.WriteAllTextAsync(Path.Combine(output, "write-result.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualFileToolAndChild = true, unapprovedSourceAndMetadataUntouched = true,
            reportBeforePublication = true, noInputGateWhileWaiting = true, noDuplicateConcurrentApply = true,
            separateTurnCannotBypass = true, refusalDeferralCancellationPreserved = true, stoppedAndUnknownFence = true,
            actualPartialClassifiedButAbsentFence = true, foreignAInboxRejected = true, lostOwnerAcknowledgementsDoNotReplay = true,
            exactCompletedReplay = true, staleSourcePreserved = true, missingHandlerFailsClosed = true,
            limits = new[] { "Owned IInboxTextRequests contract double, not live AInbox/Telegram", "No production callback, inline UI or recovery endpoints wired yet", "Native caller/permissions and browser not exercised by this fixture" }
        }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS project-write admission: unapproved source absent, exact AInbox consent, real child, cross-turn fence, stop/refusal/unknown/stale-source guards: " + output);

        async Task<Setup> Fixture(string label, bool missingInbox = false, bool noHandler = false)
        {
            var fixture = await JournalChecks.Fixture(output); var root = fixture.Plan.Root;
            var project = Project.Create("TodoGraph " + label, root);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = root }).Build();
            var catalog = new WorkshopPluginCatalog(new WorkshopOwners(new Projects(project), config));
            var plugin = (await catalog.PluginsAsync(token)).Single(); var inbox = new ControlledInbox();
            var receipts = Path.Combine(root, "data", "turn-one"); var fence = Path.Combine(root, "data", "fences"); var authority = new ControlledAuthority(root);
            WorkshopFileTools Tools(string? otherReceipts)
            {
                var service = new WorkshopProjectWrite(root, fence, missingInbox ? null : inbox, "owned-native", new WorkshopBuildIntegrationProcess(root, runner, Path.GetFullPath(".")));
                return new(catalog, otherReceipts ?? receipts, authority.Enter, (_, _) => Task.CompletedTask,
                    (_, _) => Task.CompletedTask, projectWrite: noHandler ? null : service.WriteAsync);
            }
            return new(plugin, receipts, inbox, authority, Tools);
        }
    }
    private sealed record Setup(WorkshopSourcePlugin Plugin, string Receipts, ControlledInbox Inbox, ControlledAuthority Authority, Func<string?, WorkshopFileTools> Factory)
    { internal WorkshopFileTools Tools(string? journal = null) => Factory(journal); }
    private static string ProjectPath(Setup value) => Path.Combine(value.Plugin.Directory, "IntegrationProof.csproj");
    private static async Task Rules(WorkshopFileTools tools)
    {
        var offset = 0;
        while (true)
        {
            var page = JsonSerializer.SerializeToElement(await tools.RulesAsync("todograph", CancellationToken.None, offset));
            if (page.GetProperty("nextOffset").ValueKind == JsonValueKind.Null) return;
            offset = page.GetProperty("nextOffset").GetInt32();
        }
    }
    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or ArgumentException) { return; }
        throw new Exception("Denied source mutation was accepted.");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class Nothing : IDisposable { public void Dispose() { } }
    private sealed class ControlledAuthority(string root)
    {
        internal bool DenyAfterMetadata;
        internal async Task<IDisposable> Enter(CancellationToken token)
        {
            if (DenyAfterMetadata && (await File.ReadAllTextAsync(Path.Combine(root, "src/Modules/modules.json"), token)).Contains("WorkshopPlugin:integration-proof"))
                throw new UnauthorizedAccessException("Owned authority revoked after the first metadata write");
            return new Nothing();
        }
    }
    private sealed class Projects(Project project) : IProjectRepository
    {
        public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<Project>>([project]);
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult(id == project.Id ? project : null);
        public Task AddAsync(Project item, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class ControlledInbox : IInboxTextRequests
    {
        private readonly object gate = new(); private InboxTextRequest? request;
        internal bool PausePublication, FailPublish, FailResolve, ForeignReads;
        internal int Publishes, Resolves, Cancels;
        internal TaskCompletionSource Publishing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleasePublication { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Published { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<InboxTextRequest> PublishAsync(PublishTextRequest value, CancellationToken token)
        {
            Interlocked.Increment(ref Publishes); Publishing.TrySetResult();
            if (PausePublication) await ReleasePublication.Task.WaitAsync(token);
            if (FailPublish) throw new IOException("Owned lost publication acknowledgement");
            lock (gate) { request ??= new(42, value.ExternalId, "pending", null); Published.TrySetResult(); return request; }
        }
        public Task<InboxTextRequest?> GetAsync(long id, CancellationToken token)
        { lock (gate) return Task.FromResult(request?.Id == id ? ForeignReads ? request with { ExternalId = "foreign" } : request : null); }
        internal void Answer(string text) { lock (gate) request = request! with { Status = "answered", Reply = new(text, "owned-human") }; }
        public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token)
        { lock (gate) { if (request?.Id != id) throw new IOException("Wrong AInbox ID"); Resolves++; if (FailResolve) throw new IOException("Owned lost resolve acknowledgement"); request = request with { Status = outcome }; } return Task.CompletedTask; }
        public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) => throw new NotSupportedException();
        public Task CancelAsync(long id, CancellationToken token)
        { lock (gate) { if (request?.Id != id) throw new IOException("Wrong cancel ID"); Cancels++; request = request with { Status = "cancelled" }; } return Task.CompletedTask; }
    }
}
