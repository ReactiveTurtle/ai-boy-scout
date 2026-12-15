using System.Text.Json;
using TodoGraph.Api.Workshop;

internal static class ProcessChecks
{
    internal static async Task RunAsync(string output)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var runner = Path.GetFullPath(Path.Combine("tools/WorkshopBuildIntegrationRunner/bin", configuration, "net10.0/WorkshopBuildIntegrationRunner.dll"));
        if (!File.Exists(runner)) throw new Exception("The trusted integration runner was not built by the project dependency.");
        var fixture = await JournalChecks.Fixture(output); var id = Guid.NewGuid();
        var journal = new WorkshopBuildIntegrationJournal(fixture.Journal);
        await journal.ProposeAsync(id, fixture.Plan, token); await JournalChecks.Bind(journal, id, fixture.Plan);
        var authorityChecks = 0;
        var process = new WorkshopBuildIntegrationProcess(fixture.Plan.Root, runner, Path.GetFullPath("."));
        using (JournalChecks.Lock(fixture.Plan.Root))
        {
            var result = await process.RunAsync(id, "apply", fixture.Journal, fixture.Plugin, JournalChecks.Answer(id, fixture.Plan),
                ct => { ct.ThrowIfCancellationRequested(); Interlocked.Increment(ref authorityChecks); return Task.CompletedTask; }, token);
            Check(result.Confirmed && result.State == "Completed" && authorityChecks >= 4, "The real helper did not obtain fresh host authority for all phases.");
        }
        Check(File.Exists(Path.Combine(fixture.Plugin.Directory, "IntegrationProof.csproj")), "The real child did not apply the owned source project.");

        var revoked = await JournalChecks.Fixture(output); var revokedId = Guid.NewGuid();
        var revokedJournal = new WorkshopBuildIntegrationJournal(revoked.Journal);
        await revokedJournal.ProposeAsync(revokedId, revoked.Plan, token); await JournalChecks.Bind(revokedJournal, revokedId, revoked.Plan);
        var denied = false;
        using (JournalChecks.Lock(revoked.Plan.Root))
        {
            try
            {
                await new WorkshopBuildIntegrationProcess(revoked.Plan.Root, runner, Path.GetFullPath(".")).RunAsync(revokedId, "apply", revoked.Journal,
                    revoked.Plugin, JournalChecks.Answer(revokedId, revoked.Plan), _ => throw new UnauthorizedAccessException("Owned authority revoked after queue admission"), token);
            }
            catch (UnauthorizedAccessException) { denied = true; }
        }
        Check(denied && !File.Exists(Path.Combine(revoked.Plugin.Directory, "IntegrationProof.csproj")), "Revocation did not stop the owned child before source effects.");
        var observation = await revokedJournal.ReconcileAsync(revokedId, revoked.Plugin, _ => Task.CompletedTask, token);
        Check(observation.Files.All(state => state == "Before"), "The helper wrote metadata without the first permit.");
        await File.WriteAllTextAsync(Path.Combine(output, "process-result.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualDotnetChild = true, freshAuthorityBeforeEveryPhase = true, authorityChecks,
            revokedBeforeEffects = true, ownedSourceOnly = true,
            limits = new[] { "Constructor-only fixture uses the real outer verify lock and an owned fake-root handle", "Production FIFO invocation is not bypassed by config/env/API", "No live AInbox, model or installed plugin" }
        }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS real integration child: per-phase host permits, exact intent/result, revocation before effects: " + output);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
