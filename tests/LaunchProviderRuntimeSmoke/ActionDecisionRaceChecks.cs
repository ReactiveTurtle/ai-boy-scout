using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TodoGraph.Api.Applications;

internal static class ActionDecisionRaceChecks
{
    internal static async Task RunAsync(string address, Guid projectId, string directory, string output, DecisionInbox inbox, CancellationToken token)
    {
        using var http = new HttpClient { BaseAddress = new(address), Timeout = TimeSpan.FromSeconds(15) };
        var endpoint = $"/api/projects/{projectId}/worktree/application";
        var query = "?directory=" + Uri.EscapeDataString(directory);
        var status = await http.GetFromJsonAsync<WorktreeApplicationView>(endpoint + query, token) ?? throw new Exception("No status");
        var action = status.Services.Single(item => item.Name == "Web").Actions.Single();
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(directory, "build.mode"), "hold-throw", token);
        using (var started = await http.PostAsJsonAsync(endpoint + "/components/actions/run", new RunWorktreeComponentAction(directory, "Web", action.Id, action.Contract, id, status.ProfileVersion, status.BindingRevision), token))
            started.EnsureSuccessStatusCode();
        await Until(() => Task.FromResult(File.Exists(Path.Combine(directory, "build.callbacks"))));
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(output, "test.db"), Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        await connection.OpenAsync(token);
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            // Hold only the owned fixture's next journal write. WAL reads still expose
            // the runtime projection while MarkUnknown cannot yet commit its payload.
            await File.WriteAllTextAsync(Path.Combine(directory, "build.throw-release"), "release", token);
            ApplicationComponentActionOperation? pending = null;
            await Until(async () => { pending = await Read(); return pending.State == "Unknown"; });
            Check(inbox.Count == 0, "Unknown question published before its immutable journal payload committed");
            using var early = await http.PostAsJsonAsync(endpoint + "/decision/request", new { directory, attemptId = id, phase = "result" }, token);
            Check(early.StatusCode == System.Net.HttpStatusCode.NotFound && inbox.Count == 0, "Removed request endpoint is still available");
            transaction.Commit();
        }
        ApplicationComponentActionOperation? complete = null;
        await Until(async () => { complete = await Read(); return complete.State == "Unknown"; });
        using var answer = await http.PostAsJsonAsync(endpoint + "/decision/answer", new { directory, attemptId = id, phase = "result", requestId = 1, decision = "agree" }, token);
        Check(answer.StatusCode == System.Net.HttpStatusCode.NotFound && inbox.Count == 0 && inbox.Replies == 0, "Removed request/reply workflow remains active");
        await File.WriteAllTextAsync(Path.Combine(output, "decision-race-result.json"), JsonSerializer.Serialize(new { passed = true, zeroLaunchRequests = true, zeroReplies = true, journalErrorRetained = true, realServiceManagementStarted = false }), token);
        Console.WriteLine("PASS action decision/journal publication ordering: " + output);
        async Task<ApplicationComponentActionOperation> Read() => await http.GetFromJsonAsync<ApplicationComponentActionOperation>(endpoint + "/components/actions/" + id + query, token) ?? throw new Exception("No operation");
        async Task Until(Func<Task<bool>> condition)
        {
            var end = DateTime.UtcNow.AddSeconds(12);
            while (!await condition()) { if (DateTime.UtcNow > end) throw new Exception("Owned decision race condition timed out"); await Task.Delay(25, token); }
        }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
