using System.Text.Json;
using ModuleContracts.Inbox;
using TodoGraph.Api.Workshop;

internal static class RecoveryChecks
{
    internal static async Task RunAsync(string output)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var runner = Path.GetFullPath(Path.Combine("tools/WorkshopBuildIntegrationRunner/bin", configuration, "net10.0/WorkshopBuildIntegrationRunner.dll"));
        var fixture = await JournalChecks.Fixture(output); var receipts = Path.Combine(fixture.Plan.Root, "data", "original-turn");
        var fence = Path.Combine(fixture.Plan.Root, "data", "fences"); var id = Guid.NewGuid();
        await new WorkshopProjectWrite(fixture.Plan.Root, fence, null, "ORIGINAL-ATTRIBUTION").WriteAsync(id, fixture.Plugin, "IntegrationProof.csproj", "absent", JournalChecks.Content, receipts, Current, token);
        var inbox = new Requests();
        WorkshopProjectWrite Engine() => new(fixture.Plan.Root, fence, inbox, "MUST-NOT-REPLACE-ATTRIBUTION", new WorkshopBuildIntegrationProcess(fixture.Plan.Root, runner, Path.GetFullPath(".")));
        var engine = Engine(); var initial = await engine.ViewAsync(receipts, id, token);
        Check(initial.Actions.Contains("publish") && initial.RequestStatus is null, "Undelivered request was treated as consent.");
        await engine.RecoverAsync(receipts, id, fixture.Plugin, "publish", Current, token);
        Check(inbox.Drafts.Single().Value.SessionId == "ORIGINAL-ATTRIBUTION", "Recovery changed the original idempotent publication payload.");
        var published = await engine.ViewAsync(receipts, id, token);
        Check(published.Actions.Contains("agree") && !File.Exists(Path.Combine(fixture.Plugin.Directory, "IntegrationProof.csproj")), "Recovered pending address wrote source before reply.");
        await engine.ReplyAsync(receipts, id, "agree", token);
        var approved = await engine.ViewAsync(receipts, id, token);
        Check(approved.Actions.Contains("apply") && inbox.Replies == 1, "Addressed inline answer did not permit explicit application.");
        var journal = Path.Combine(receipts, "integrations");
        var answer = await inbox.GetAsync(approved.Report.InboxRequestId!.Value, token) ?? throw new Exception("No original answer");
        var interrupted = new WorkshopBuildIntegrationJournal(journal, index => index == 0 ? throw new IOException("Owned crash after inventory write") : Task.CompletedTask);
        using (JournalChecks.Lock(fixture.Plan.Root))
        {
            try { await interrupted.ApplyAsync(id, fixture.Plugin, answer, Current, token); throw new Exception("Partial fixture did not interrupt."); }
            catch (IOException) { }
        }
        engine = Engine(); // Fresh instance, no live model/tool/parent state.
        using (JournalChecks.Lock(fixture.Plan.Root)) await engine.RecoverAsync(receipts, id, fixture.Plugin, "reconcile", Current, token);
        var partial = await engine.ViewAsync(receipts, id, token);
        Check(partial.Report.Status == "RepairRequired" && partial.Actions.Contains("prepare-repair") && !partial.Actions.Contains("repair"), "Partial state was silently completed or inherited original consent for repair.");
        Check(!File.Exists(Path.Combine(fixture.Plugin.Directory, "IntegrationProof.csproj")), "Reconciliation replayed source writes.");
        await engine.RecoverAsync(receipts, id, fixture.Plugin, "prepare-repair", Current, token);
        var repair = await engine.ViewAsync(receipts, id, token);
        Check(repair.Report.RepairRequestId != repair.Report.InboxRequestId && repair.Report.RepairMessage!.Contains(repair.Report.Fingerprint) && !repair.Actions.Contains("repair"), "Repair did not require its own exact AInbox address/consent.");
        await engine.ReplyAsync(receipts, id, "agree", token);
        Check((await engine.ViewAsync(receipts, id, token)).Actions.Contains("repair"), "Separate repair answer did not expose bounded completion.");
        using (JournalChecks.Lock(fixture.Plan.Root)) await engine.RecoverAsync(receipts, id, fixture.Plugin, "repair", Current, token);
        Check((await engine.ViewAsync(receipts, id, token)).Report.Status == "Completed" && inbox.Replies == 2 && inbox.Drafts.Count == 2, "Fresh-instance repair did not complete the original intent exactly once.");
        await File.WriteAllTextAsync(Path.Combine(fixture.Plugin.Directory, "IntegrationProof.csproj"), "LATE USER EDIT", token);
        using (JournalChecks.Lock(fixture.Plan.Root)) await engine.RecoverAsync(receipts, id, fixture.Plugin, "reconcile", Current, token);
        Check(await File.ReadAllTextAsync(Path.Combine(fixture.Plugin.Directory, "IntegrationProof.csproj"), token) == "LATE USER EDIT", "Completed reconciliation overwrote later source changes.");
        var flow = Path.Combine(receipts, "integrations", id.ToString("N") + "-flow.json"); var savedFlow = await File.ReadAllBytesAsync(flow, token);
        await File.WriteAllTextAsync(flow, "{broken-json", token);
        var unreadable = (await WorkshopProjectWrite.ReportsAsync(receipts, token)).Single();
        Check(unreadable.RequestId == id && unreadable.Status == "Unknown" && unreadable.InboxRequestId is null, "Unreadable integration report hid the transcript or invented a delivered request.");
        await File.WriteAllBytesAsync(flow, savedFlow, token);

        await File.WriteAllTextAsync(Path.Combine(output, "recovery-result.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualChildRepair = true, freshServiceInstance = true, originalAttributionPinned = true,
            inlineReplyUsesOriginalAInboxId = true, reconciliationNoSourceWrites = true, separateRepairConsent = true,
            completedObservationPreservesUserEdits = true, limits = new[] { "Owned typed AInbox double", "No native model, production HTTP/Chrome or installed execution" }
        }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS addressed source recovery: fresh instance, original publication, explicit reply, observe-only reconcile, separate repair, real child completion: " + output);
    }
    private static Task Current(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class Requests : IInboxTextRequests
    {
        internal readonly Dictionary<long, PublishTextRequest> Drafts = [];
        private readonly Dictionary<long, InboxTextRequest> requests = [];
        internal int Replies;
        public Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token)
        {
            var previous = Drafts.FirstOrDefault(pair => pair.Value.ExternalId == request.ExternalId);
            if (previous.Key != 0) { if (previous.Value != request) throw new IOException("Changed idempotent payload"); return Task.FromResult(requests[previous.Key]); }
            var id = Drafts.Count + 100L; Drafts[id] = request;
            return Task.FromResult(requests[id] = new(id, request.ExternalId, "pending", null));
        }
        public Task<InboxTextRequest?> GetAsync(long id, CancellationToken token) => Task.FromResult(requests.GetValueOrDefault(id));
        public Task<InboxTextRequest> ReplyAsync(long id, string text, CancellationToken token)
        {
            var prior = requests[id]; if (prior.Status != "pending") throw new IOException("Already answered"); Replies++;
            return Task.FromResult(requests[id] = prior with { Status = "answered", Reply = new(text, "owned-consumerApi") });
        }
        public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) { requests[id] = requests[id] with { Status = outcome }; return Task.CompletedTask; }
        public Task CancelAsync(long id, CancellationToken token) { requests[id] = requests[id] with { Status = "cancelled" }; return Task.CompletedTask; }
        public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) => throw new NotSupportedException();
    }
}
