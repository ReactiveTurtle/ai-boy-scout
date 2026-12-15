using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Plugins.Host;

internal static class MigrationReloadChecks
{
    internal static async Task RunAsync(IServiceProvider services, HttpClient http, string packages, Guid projectId, string worktree, string output, CancellationToken token, string? selectedId = null)
    {
        var runtime = services.GetRequiredService<IsolatedPluginRuntime>(); var checkedIds = new List<string>(); var startup = new List<string>();
        var tasks = new List<Task>();
        foreach (var id in new[] { "git-changes", "git-commit", "git-worktrees", "development-chat", "gitlab-comments" })
        {
            if (selectedId is not null && id != selectedId) continue;
            if (runtime.Read(id) is null) { startup.Add(id); continue; }
            Check(runtime.Read(id)?.State == "Running", "Migration package failed to start: " + id);
            var path = Path.Combine(packages, id, "plugin.json"); var manifest = JsonNode.Parse(await File.ReadAllTextAsync(path, token))!.AsObject();
            var original = Version.Parse(manifest["version"]!.GetValue<string>()); var expected = original.ToString();
            for (var round = 1; round <= 6; round++)
            {
                var query = "?directory=" + Uri.EscapeDataString(worktree);
                var endpoint = id switch
                {
                    "git-changes" or "git-commit" => $"/api/plugins/{id}/projects/{projectId}/state" + query,
                    "git-worktrees" => "/api/plugins/git-worktrees/settings",
                    "development-chat" => $"/api/plugins/development-chat/projects/{projectId}/dialog" + query,
                    _ => $"/api/plugins/gitlab-comments/projects/{projectId}/connection"
                };
                var read = http.GetAsync(endpoint, token); tasks.Add(read); using var response = await read;
                Check(response.IsSuccessStatusCode, "Actual migrated GET failed: " + endpoint + " " + await response.Content.ReadAsStringAsync(token));
                if (id == "git-changes")
                {
                    using var rejected = await http.PostAsJsonAsync($"/api/plugins/{id}/projects/{projectId}/comments/{Guid.NewGuid()}/actions",
                        new { requestId = Guid.Empty, action = "invalid", expectedRevision = 0, replySequence = 0, text = "", model = "fixture/model" }, token);
                    Check(rejected.StatusCode == HttpStatusCode.BadRequest, "Private guard request binding/validation changed");
                }
                if (id == "git-worktrees")
                {
                    using var queue = await http.GetAsync($"/api/plugins/{id}/projects/{projectId}/removal-queue", token); Check(queue.IsSuccessStatusCode, "Private queue projection failed");
                }
                if (id == "gitlab-comments")
                {
                    using var subscriptions = await http.GetAsync($"/api/plugins/{id}/projects/{projectId}/subscriptions", token);
                    Check(subscriptions.IsSuccessStatusCode, "Private subscription array projection failed");
                    using var rejected = await http.PostAsJsonAsync($"/api/plugins/{id}/projects/{projectId}/connection/disconnect", new { expectedRevision = "stale-owned-fixture" }, token);
                    Check(rejected.StatusCode == HttpStatusCode.Conflict, "Private connection body binding/revision guard changed");
                }
                var next = new Version(original.Major, original.Minor + round, 0).ToString();
                PluginRuntimeStatus state;
                try { state = await runtime.ReloadAsync(id, expected, _ => { manifest["version"] = next; File.WriteAllText(path, manifest.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token); }
                catch
                {
                    var diagnosis = PrivateCacheDiagnosis.Read();
                    await File.WriteAllTextAsync(Path.Combine(output, "migration-failure.json"), JsonSerializer.Serialize(new { id, round, runtime = runtime.Read(id), diagnosis }), CancellationToken.None);
                    Console.Error.WriteLine("Actual package collection failed: " + id + " round " + round + "\n" + string.Join("\n", diagnosis));
                    await PrivateCacheDiagnosis.CaptureOwnedDumpAsync(output); throw;
                }
                Check(state.State == "Running" && state.RetiredGenerations == round, "Actual package collection/reload failed: " + id); expected = next;
                Console.WriteLine("Collected actual package " + id + " generation " + round);
            }
            checkedIds.Add(id);
        }
        Check(checkedIds.Count >= (selectedId is null ? 3 : 1), "No migrated packages were exercised");
        await File.WriteAllTextAsync(Path.Combine(output, "migration-reload.json"), JsonSerializer.Serialize(new { passed = true, checkedIds, collectionsPerPackage = 6,
            startupStillPending = startup, installed = false, mutationScope = "Owned Git/SQLite/config fixtures only; no user remote or model prompt." }, new JsonSerializerOptions { WriteIndented = true }), token);
        GC.KeepAlive(tasks); Console.WriteLine("PASS actual migrated package HTTP/6 collections each: " + string.Join(", ", checkedIds) + ". Remaining startup: " + string.Join(", ", startup) + ". " + output);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
