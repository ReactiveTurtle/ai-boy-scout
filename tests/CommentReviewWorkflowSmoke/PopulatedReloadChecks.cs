using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Plugins.Host;

internal static class PopulatedReloadChecks
{
    internal static async Task RunAsync(IServiceProvider services, HttpClient http, string packages, Guid projectId,
        string directory, Guid commentId, object acceptedRequest, long acceptedId, string output, CancellationToken token)
    {
        var runtime = services.GetRequiredService<IsolatedPluginRuntime>();
        var path = Path.Combine(packages, "git-changes", "plugin.json");
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(path, token))!.AsObject();
        var original = Version.Parse(manifest["version"]!.GetValue<string>()); var expected = original.ToString();
        var prefix = $"/api/plugins/git-changes/projects/{projectId}";
        var query = "?directory=" + Uri.EscapeDataString(directory);
        var endpoints = new[] { prefix + "/review/comments" + query, prefix + $"/review/comments/{commentId}",
            prefix + $"/review/comments/{commentId}/replies", prefix + $"/comments/{commentId}/discussion" + query };
        var baseline = await ReadAsync();
        if (baseline[2]?["items"]?.AsArray().Count is not > 0 || baseline[3]?["items"]?.AsArray().Count is not > 0)
            throw new Exception("Reload must exercise populated replies and actual action history, not an empty source.");
        var sourceFile = baseline[0]!["items"]!.AsArray().Single(item => item!["id"]!.GetValue<Guid>() == commentId)!["target"]!["path"]!.GetValue<string>();
        var fileEndpoint = prefix + "/review/comments/file" + query + "&path=" + Uri.EscapeDataString(sourceFile);
        var cursorEndpoints = new[] { endpoints[0], endpoints[2], fileEndpoint };
        for (var round = 1; round <= 6; round++)
        {
            await ReadAsync();
            foreach (var endpoint in cursorEndpoints)
            {
                var separator = endpoint.Contains('?') ? "&" : "?";
                var all = await http.GetFromJsonAsync<JsonObject>(endpoint, token);
                var present = await http.GetFromJsonAsync<JsonObject>(endpoint + separator + "before=" + long.MaxValue, token);
                if (!JsonNode.DeepEquals(all, present)) throw new Exception("A before cursor above all sequences must preserve the full page and totals.");
                var empty = await http.GetFromJsonAsync<JsonObject>(endpoint + separator + "before=1", token);
                if (empty!["items"]!.AsArray().Count != 0) throw new Exception("An exclusive before cursor must omit newer/equal entries.");
                if (all!["totalCount"] is { } count && !JsonNode.DeepEquals(count, empty["totalCount"]))
                    throw new Exception("Pagination must not change the source's complete totalCount.");
                using var invalid = await http.GetAsync(endpoint + separator + "before=0", token);
                if (invalid.StatusCode != System.Net.HttpStatusCode.BadRequest) throw new Exception("Nonpositive cursor must still be rejected.");
            }
            using (var replay = await http.PostAsJsonAsync(prefix + $"/comments/{commentId}/actions", acceptedRequest, token))
            {
                replay.EnsureSuccessStatusCode();
                var receipt = JsonNode.Parse(await replay.Content.ReadAsStringAsync(token));
                if (receipt?["id"]?.GetValue<long>() != acceptedId) throw new Exception("Exact acceptance replay changed its durable receipt.");
            }
            var next = new Version(original.Major, original.Minor + round, 0).ToString();
            PluginRuntimeStatus state;
            try
            {
                state = await runtime.ReloadAsync("git-changes", expected, _ =>
                {
                    manifest["version"] = next; File.WriteAllText(path, manifest.ToJsonString()); return Task.CompletedTask;
                }, TimeSpan.FromSeconds(20), token);
            }
            catch (Exception error)
            {
                var diagnosis = PrivateCacheDiagnosis.Read();
                await File.WriteAllTextAsync(Path.Combine(output, "populated-reload-failure.json"), JsonSerializer.Serialize(new
                { round, error = error.Message, runtime = runtime.Read("git-changes"), diagnosis, installed = false }), CancellationToken.None);
                Console.Error.WriteLine("Populated collection failed: " + output + "\n" + string.Join("\n", diagnosis));
                await PrivateCacheDiagnosis.CaptureOwnedDumpAsync(output); throw;
            }
            if (state.State != "Running" || state.RetiredGenerations != round) throw new Exception("Actual populated generation was not collected.");
            var after = await ReadAsync();
            if (!baseline.Zip(after).All(pair => JsonNode.DeepEquals(pair.First, pair.Second)))
                throw new Exception("Owner comments/replies/discussion changed across code-only reload.");
            expected = next; Console.WriteLine("PASS populated comment/action package collection " + round);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "populated-reload.json"), JsonSerializer.Serialize(new
        { passed = true, collections = 6, populatedReads = endpoints, exactActionReplay = true, historyPreserved = true, installed = false }), token);

        async Task<JsonNode?[]> ReadAsync()
        {
            var items = new List<JsonNode?>();
            foreach (var endpoint in endpoints)
            {
                using var response = await http.GetAsync(endpoint, token); response.EnsureSuccessStatusCode();
                items.Add(JsonNode.Parse(await response.Content.ReadAsStringAsync(token)));
            }
            return items.ToArray();
        }
    }
}
