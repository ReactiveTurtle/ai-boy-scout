using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal static class ActionRuntimeChecks
{
    internal static async Task RunAsync(string origin, Guid project, string directory, string output, bool recovery, CancellationToken token, Func<Task>? stopRuntime = null)
    {
        using var http = new HttpClient { BaseAddress = new(origin), Timeout = TimeSpan.FromSeconds(45) };
        var endpoint = $"/api/projects/{project}/worktree/application";
        var query = "?directory=" + Uri.EscapeDataString(directory); var checks = new List<string>();
        var first = await Status(); var web = Service(first, "Web"); var definition = web.GetProperty("actions")[0];
        var request = new { directory, component = "Web", actionId = definition.GetProperty("id").GetString(), expectedContract = definition.GetProperty("contract").GetString(),
            operationId = Guid.NewGuid(), expectedProfileVersion = first.GetProperty("profileVersion").GetString(), expectedBindingRevision = first.GetProperty("bindingRevision").GetInt64() };
        if (stopRuntime is not null)
        {
            await Post(endpoint + "/components/start", new { directory, component = "Web", operationId = Guid.NewGuid(), request.expectedProfileVersion, request.expectedBindingRevision });
            await Until(async () => Service(await Status(), "Web").GetProperty("processIds").GetArrayLength() > 1, "Owned UI did not start before shutdown test");
            await Post("/fixture/build/wait", new { }); await Post(endpoint + "/components/actions/run", request);
            await Until(async () => (await Get(endpoint + "/components/actions/" + request.operationId + query)).GetProperty("state").GetString() == "Running", "Action did not reach managed before host shutdown");
            await stopRuntime();
            await Terminal(request.operationId, "Cancelled");
            Check(Service(await Status(), "Web").GetProperty("processIds").GetArrayLength() == 0, "Host shutdown left a component Job live");
            Check(File.ReadAllLines(Path.Combine(directory, "build.callbacks")).Length == 1, "Host shutdown replayed an action callback");
            checks.Add("actual hosted runtime shutdown cancels and awaits tracked native action, stores terminal cancellation and cleans component Job without action replay");
            await File.WriteAllTextAsync(Path.Combine(output, "action-shutdown-result.json"), JsonSerializer.Serialize(new { passed = true, checks }), token);
            return;
        }
        if (recovery)
        {
            var operation = web.GetProperty("actions")[0].GetProperty("operation");
            Check(operation.GetProperty("state").GetString() == "Unknown" && !web.GetProperty("actions")[0].GetProperty("canRun").GetBoolean(), "Old action was resumed or shown as repeatable");
            Check(!File.Exists(Path.Combine(directory, "build.callbacks")), "Read dispatched an abandoned callback");
            var response = await http.PostAsJsonAsync(endpoint + "/components/actions/run", request, token);
            Check(response.StatusCode == HttpStatusCode.Conflict, "Abandoned action was bypassed with a new UUID");
            var recoveryResponse = await http.GetAsync(endpoint + "/recovery/preview" + query + "&attemptId=" + operation.GetProperty("operationId").GetGuid(), token);
            Check(recoveryResponse.StatusCode == HttpStatusCode.Conflict, "Launch recovery accepted an unrelated build action");
            Check(!File.Exists(Path.Combine(directory, "build.callbacks")), "Recovery read replayed a callback");
            checks.Add("older runtime action restored as Unknown without callback; new UUID refused; launch-manifest reconciliation cannot close a build action");
        }
        else
        {
            foreach (var component in new[] { "Api", "Web", "Tools", "InternalApi", "PublicApi" })
            {
                await Post(endpoint + "/components/start", new { directory, component, operationId = Guid.NewGuid(), expectedProfileVersion = request.expectedProfileVersion, expectedBindingRevision = request.expectedBindingRevision });
                await Until(async () => Service(await Status(), component).GetProperty("processIds").GetArrayLength() > 1, "Own component did not start");
            }
            var before = await Status(); var identities = before.GetProperty("services").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!, item => item.GetProperty("processIds").GetRawText());
            await Post("/fixture/action-storage/false", new { });
            var storageRefusal = await http.PostAsJsonAsync(endpoint + "/components/actions/run", request with { operationId = Guid.NewGuid() }, token);
            Check(storageRefusal.StatusCode == HttpStatusCode.ServiceUnavailable, "Refused action INSERT was not fail-closed HTTP503");
            Check(!File.Exists(Path.Combine(directory, "build.callbacks")), "Failed INSERT reached native callback");
            await Post("/fixture/action-storage/true", new { });
            Check(Service(await Status(), "Web").GetProperty("actions")[0].GetProperty("canRun").GetBoolean(), "Failed INSERT left phantom local admission");
            await Preserve();
            checks.Add("write-ahead INSERT refusal returns503 before callback; no phantom local admission; explicit new action works only after storage repair");
            await Post("/fixture/build/wait", new { });
            var receipt = await Post(endpoint + "/components/actions/run", request);
            Check(receipt.GetProperty("operationId").GetGuid() == request.operationId, "Action UUID lost");
            var startedAt = receipt.GetProperty("startedAt").GetDateTimeOffset();
            Check(!receipt.TryGetProperty("completedAt", out _), "Pending action advertised a completion timestamp");
            await Until(() => Task.FromResult(File.Exists(Path.Combine(directory, "build.count"))), "Build did not reach native execution");
            Check((await http.PostAsJsonAsync(endpoint + "/components/actions/run", request with { operationId = Guid.NewGuid() }, token)).StatusCode == HttpStatusCode.Conflict, "Parallel duplicate action admitted");
            await Post(endpoint + "/components/actions/run", request); // Same UUID reads, never replays.
            Check(File.ReadAllLines(Path.Combine(directory, "build.callbacks")).Length == 1, "Same UUID replayed callback");
            Check((await http.PostAsJsonAsync(endpoint + "/components/start", new { directory, component = "Web", operationId = Guid.NewGuid(), request.expectedProfileVersion, request.expectedBindingRevision }, token)).StatusCode == HttpStatusCode.Conflict, "Start bypassed active target action");
            Check((await http.PostAsJsonAsync(endpoint + "/components/actions/run", request with { expectedContract = "stale", operationId = Guid.NewGuid() }, token)).StatusCode == HttpStatusCode.Conflict, "Stale contract admitted");
            await Preserve(); await Post("/fixture/build/release", new { });
            var success = await Terminal(request.operationId, "Succeeded"); Check(success.GetProperty("exitCode").GetInt32() == 0, "Success without real exit zero");
            Check(success.GetProperty("startedAt").GetDateTimeOffset() == startedAt && success.GetProperty("completedAt").GetDateTimeOffset() >= startedAt,
                "Terminal action lost durable start/completion timestamp");
            await Post(endpoint + "/components/actions/run", request); Check(File.ReadAllLines(Path.Combine(directory, "build.callbacks")).Length == 1, "Terminal UUID replayed callback");
            var stored = await Get(endpoint + "/components/actions/" + request.operationId + query); Check(stored.GetProperty("output").GetArrayLength() > 0, "Action output lost");
            await Preserve();
            checks.Add("real HTTP/SQLite write-ahead action beside five real managed components; exact UUID receipt/replay; duplicate/stale/target Start fences; native exit-zero result and output; all component PIDs preserved");

            await Post("/fixture/build/fail", new { }); var failed = request with { operationId = Guid.NewGuid() };
            await Post(endpoint + "/components/actions/run", failed); await Terminal(failed.operationId, "Failed");
            await Preserve(); Check((await Status()).GetProperty("services").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Web").GetProperty("actions")[0].GetProperty("canRun").GetBoolean(), "Known build failure cannot be retried explicitly");
            await Post("/fixture/build/wait", new { }); var cancelled = request with { operationId = Guid.NewGuid() };
            await Post(endpoint + "/components/actions/run", cancelled); await Until(async () => (await Get(endpoint + "/components/actions/" + cancelled.operationId + query)).GetProperty("state").GetString() == "Running", "Build did not become managed");
            await Post("/fixture/provider/false", new { });
            var cancel = await Post(endpoint + "/components/actions/cancel", new { directory, operationId = cancelled.operationId });
            Check(cancel.GetProperty("state").GetString() == "Cancelled", "Disabled owner could not cancel its own action handle");
            await Post("/fixture/provider/true", new { }); await Preserve();
            checks.Add("nonzero native exit is a failed finished build, explicit retry only; cancellation cleans only action Job even after disable, target/sibling processes unchanged");

            await Post("/fixture/build/throw", new { }); var unknown = request with { operationId = Guid.NewGuid() };
            await Post(endpoint + "/components/actions/run", unknown); var uncertain = await Terminal(unknown.operationId, "Unknown");
            Check(uncertain.GetProperty("decision").GetProperty("attemptId").GetGuid() == unknown.operationId, "Unknown action has no addressed decision");
            var counter = File.ReadAllLines(Path.Combine(directory, "build.callbacks")).Length;
            Check((await http.PostAsJsonAsync(endpoint + "/components/actions/run", request with { operationId = Guid.NewGuid() }, token)).StatusCode == HttpStatusCode.Conflict, "Unknown action allowed callback replay");
            Check(File.ReadAllLines(Path.Combine(directory, "build.callbacks")).Length == counter, "Refusal reached unknown callback");
            await Preserve(); checks.Add("unknown callback remains fenced with addressed AInbox context; other live components unaffected; no automatic retry");

            async Task Preserve()
            {
                var current = await Status();
                foreach (var item in current.GetProperty("services").EnumerateArray())
                {
                    Check(item.GetProperty("processIds").GetRawText() == identities[item.GetProperty("name").GetString()!], "Rebuild changed a component PID");
                    using var response = await http.GetAsync("http://127.0.0.1:" + item.GetProperty("ports")[0].GetProperty("port").GetInt32() + "/", token);
                    Check(response.StatusCode == HttpStatusCode.NoContent, "Rebuild broke an existing component HTTP");
                }
            }
        }
        await File.WriteAllTextAsync(Path.Combine(output, "action-runtime-result.json"), JsonSerializer.Serialize(new { passed = true, recoveredOldAction = recovery,
            realServiceManagementStarted = false, installed = false, checks }), token);
        async Task<JsonElement> Status() => await Get(endpoint + query);
        async Task<JsonElement> Get(string path) { var response = await http.GetAsync(path, token); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token)); return (await response.Content.ReadFromJsonAsync<JsonElement>(token))!; }
        async Task<JsonElement> Post(string path, object body) { var response = await http.PostAsJsonAsync(path, body, token); Check(response.IsSuccessStatusCode, $"{path}: HTTP {(int)response.StatusCode} " + await response.Content.ReadAsStringAsync(token)); return path.StartsWith("/fixture/") ? default : await response.Content.ReadFromJsonAsync<JsonElement>(token); }
        async Task<JsonElement> Terminal(Guid id, string state) { JsonElement value = default; await Until(async () => { value = await Get(endpoint + "/components/actions/" + id + query); return value.GetProperty("state").GetString() == state; }, "Action did not reach " + state); return value; }
        async Task Until(Func<Task<bool>> condition, string error) { var end = DateTime.UtcNow.AddSeconds(40); while (DateTime.UtcNow < end) { if (await condition()) return; await Task.Delay(100, token); } throw new Exception(error); }
    }
    private static JsonElement Service(JsonElement value, string name) => value.GetProperty("services").EnumerateArray().Single(item => item.GetProperty("name").GetString() == name);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
