using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TodoGraph.Api.Applications;

internal static class ComponentRuntimeChecks
{
    internal static async Task RunAsync(string address, Guid projectId, string directory, ApplicationProfile profile, string output, CancellationToken token)
    {
        using var http = new HttpClient { BaseAddress = new(address), Timeout = TimeSpan.FromMinutes(3) };
        var endpoint = $"/api/projects/{projectId}/worktree/application";
        var query = "?directory=" + Uri.EscapeDataString(directory);
        var checks = new List<string>();
        async Task<WorktreeApplicationView> Read() => await http.GetFromJsonAsync<WorktreeApplicationView>(endpoint + query, token) ?? throw new Exception("Missing worktree view");
        StartWorktreeComponent Input(string component, Guid? operation = null) => new(directory, component, operation ?? Guid.NewGuid(), profile.Version, 1);
        async Task<HttpResponseMessage> Start(StartWorktreeComponent request) => await http.PostAsJsonAsync(endpoint + "/components/start", request, token);
        async Task<HttpResponseMessage> Stop(string component, Guid instance) => await http.PostAsJsonAsync(endpoint + "/components/stop", new StopWorktreeComponent(directory, component, instance), token);
        async Task<WorktreeApplicationService> Owned(string component)
        {
            WorktreeApplicationService? service = null;
            await Until(async () => { service = (await Read()).Services.Single(item => item.Name == component); return service.ProcessIds.Length > 0 && service.Ports.All(port => port.State == "Owned"); });
            return service!;
        }
        async Task Served(string component)
        {
            var port = profile.Services.Single(service => service.Name == component).Ports.Single();
            using var response = await http.GetAsync($"http://127.0.0.1:{port}/", token); Check(response.StatusCode == HttpStatusCode.NoContent, component + " own HTTP failed");
        }
        int Callbacks(string component) => File.Exists(Path.Combine(directory, component + ".callbacks")) ? File.ReadAllLines(Path.Combine(directory, component + ".callbacks")).Length : 0;
        var initial = await Read(); Check(initial.IndependentComponents, "Profile not exposed as independent");
        Check(initial.Services.Single(service => service.Name == "Api").CanStart && initial.Services.Single(service => service.Name == "Tools").CanStart &&
            !initial.Services.Single(service => service.Name == "Web").CanStart, "Initial component prerequisites incorrect");
        using (var unknown = await Start(Input("Unknown"))) Check(unknown.StatusCode == HttpStatusCode.BadRequest, "Unknown component accepted");
        using (var stale = await Start(Input("Api") with { ExpectedBindingRevision = 2 })) Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale binding accepted");
        using (var implicitAll = await http.PostAsJsonAsync(endpoint + "/start", new StartWorktreeApplication(directory, profile.Version, 1, ["Api", "Web"]), token))
            Check(implicitAll.StatusCode == HttpStatusCode.Conflict, "Legacy Start silently launched an independent profile");
        Check(Callbacks("Api") == 0, "Invalid request reached callback");

        await File.WriteAllTextAsync(Path.Combine(directory, "Api.mode"), "wait", token);
        var apiRequest = Input("Api"); var pendingApi = Start(apiRequest);
        await Until(() => Task.FromResult(File.Exists(Path.Combine(directory, "Api.waiting"))));
        var pendingTiming = (await Read()).Services.Single(service => service.Name == "Api");
        Check(pendingTiming.StartedAt is { } started && started <= DateTimeOffset.UtcNow, "Pending component lost durable server start timestamp");
        using (var duplicate = await Start(apiRequest)) Check(duplicate.IsSuccessStatusCode, "Repeated pending command did not observe its reservation");
        Check(Callbacks("Api") == 1, "Repeated pending command dispatched twice");
        await File.WriteAllTextAsync(Path.Combine(directory, "Tools.mode"), "cleanup-wait", token);
        var toolsRequest = Input("Tools"); using (var toolsResponse = await Start(toolsRequest)) Check(toolsResponse.IsSuccessStatusCode, "Independent component blocked by a sibling's suspended callback");
        await Owned("Tools"); await Served("Tools");
        Check(!pendingApi.IsCompleted, "Fixture API callback was not actually suspended");
        var pendingToolsStop = Stop("Tools", toolsRequest.OperationId);
        await Until(() => Task.FromResult(File.Exists(Path.Combine(directory, "Tools.cleanup-waiting"))));
        var readTask = Read(); Check(await Task.WhenAny(readTask, Task.Delay(2000, token)) == readTask, "Slow cleanup blocked the entire runtime GET");
        Check((await readTask).Services.Single(service => service.Name == "Tools").State == "Stopping", "Slow cleanup lost its local status");
        await File.WriteAllTextAsync(Path.Combine(directory, "Tools.cleanup-release"), "release", token);
        using (var stopped = await pendingToolsStop) Check(stopped.IsSuccessStatusCode, "Own Tools stop failed");
        Check(Callbacks("Api") == 1, "Sibling stop repeated the pending callback");
        await File.WriteAllTextAsync(Path.Combine(directory, "Api.release"), "release", token);
        using (var response = await pendingApi) Check(response.IsSuccessStatusCode, "API start failed after own release");
        var api = await Owned("Api"); var apiPids = api.ProcessIds.ToArray(); await Served("Api");
        Check(api.StartedAt == pendingTiming.StartedAt && (await Read()).Services.Single(service => service.Name == "Api").StartedAt == api.StartedAt,
            "Component start timestamp reset on dispatch or status refresh");
        checks.Add("exact opt-in API/preconditions; whole Start rejected; one pending callback observed idempotently; another component starts and stops before it completes");

        var webRequest = Input("Web"); using (var response = await Start(webRequest)) Check(response.IsSuccessStatusCode, "Dependent component could not be added to running API");
        await Owned("Web"); await Served("Web"); await Served("Api");
        using (var dependencyStop = await Stop("Api", apiRequest.OperationId)) Check(dependencyStop.StatusCode == HttpStatusCode.Conflict, "Dependency stopped beneath an active dependent");
        using (var stopped = await Stop("Web", webRequest.OperationId)) Check(stopped.IsSuccessStatusCode, "Own Web stop failed");
        await Served("Api"); Check((await Read()).Services.Single(service => service.Name == "Api").ProcessIds.SequenceEqual(apiPids), "Sibling was restarted by Web stop");
        using (var replay = await Start(webRequest)) Check(replay.IsSuccessStatusCode, "Completed command receipt could not be observed");
        Check(Callbacks("Web") == 1, "Completed command UUID replayed the callback");
        var nextWeb = Input("Web"); using (var response = await Start(nextWeb)) Check(response.IsSuccessStatusCode, "Explicit fresh Web command failed");
        await Owned("Web");
        using (var staleStop = await Stop("Web", webRequest.OperationId)) Check(staleStop.StatusCode == HttpStatusCode.Conflict, "Old Stop killed a replacement generation");
        await Served("Web");
        var concurrentStops = await Task.WhenAll(Stop("Web", nextWeb.OperationId), Stop("Web", nextWeb.OperationId));
        foreach (var response in concurrentStops) { using (response) Check(response.IsSuccessStatusCode, "Concurrent exact Stop was not idempotent"); }
        var receipt = await http.GetFromJsonAsync<WorktreeComponentReceipt>(endpoint + "/components/operations/" + nextWeb.OperationId + query, token);
        Check(receipt is { State: "Completed" } && receipt.Component == "Web", "Lost-ack operation GET did not preserve exact terminal receipt");
        using (var wrongPath = await http.GetAsync(endpoint + "/components/operations/" + nextWeb.OperationId + "?directory=" + Uri.EscapeDataString(Path.Combine(directory, "other")), token))
            Check(wrongPath.StatusCode == HttpStatusCode.NotFound, "Operation read ignored worktree scope");
        checks.Add("Web add/Stop/restart leaves API PID/HTTP unchanged; dependency stop fenced; completed UUID not replayed; old Stop cannot kill replacement; concurrent exact Stop and receipt/path guards");

        using (var disabled = await http.PostAsync("/fixture/provider/false", null, token)) Check(disabled.IsSuccessStatusCode, "Fixture disable failed");
        using (var rejected = await Start(Input("Tools"))) Check(rejected.StatusCode == HttpStatusCode.Conflict, "Disabled provider accepted a new component");
        Check(Callbacks("Tools") == 1, "Disabled provider reached callback");
        using (var cleanup = await Stop("Api", apiRequest.OperationId)) Check(cleanup.IsSuccessStatusCode, "Disabling provider revoked exact cleanup");
        using (var enabled = await http.PostAsync("/fixture/provider/true", null, token)) Check(enabled.IsSuccessStatusCode, "Fixture enable failed");
        await File.WriteAllTextAsync(Path.Combine(directory, "Tools.mode"), "throw", token);
        var uncertain = Input("Tools"); using (var response = await Start(uncertain)) Check(response.IsSuccessStatusCode, "Unknown result not represented in scoped status");
        var unknownView = (await Read()).Services.Single(service => service.Name == "Tools");
        Check(unknownView.State == "Unknown" && !unknownView.CanStart, "Unknown component lost error/fence");
        await File.WriteAllTextAsync(Path.Combine(directory, "Api.mode"), "cleanup-wait", token);
        var nextApi = Input("Api"); using (var response = await Start(nextApi)) Check(response.IsSuccessStatusCode, "Unknown sibling prevented an unrelated component start");
        await Owned("Api"); await Served("Api");
        using (var request = await http.PostAsJsonAsync(endpoint + "/decision/request", new { directory, attemptId = uncertain.OperationId, phase = "result" }, token))
            Check(request.StatusCode == HttpStatusCode.NotFound, "Retired launch request endpoint is still available");
        using (var retry = await Start(Input("Tools"))) Check(retry.StatusCode == HttpStatusCode.Conflict, "Unknown component silently replayed");
        Check(Callbacks("Tools") == 2, "Unknown callback was repeated");
        var stoppingApi = Stop("Api", nextApi.OperationId);
        await Until(() => Task.FromResult(File.Exists(Path.Combine(directory, "Api.cleanup-waiting"))));
        using (var duringStop = await Start(Input("Web"))) Check(duringStop.StatusCode == HttpStatusCode.Conflict, "A new dependent attached while its exact prerequisite was stopping");
        await File.WriteAllTextAsync(Path.Combine(directory, "Api.cleanup-release"), "release", token);
        using (var response = await stoppingApi) Check(response.IsSuccessStatusCode, "Own delayed prerequisite cleanup failed");
        checks.Add("a stopping prerequisite cannot admit a new dependent while its cleanup is delayed");
        var active = await Read(); using (var stopped = await http.PostAsJsonAsync(endpoint + "/stop", new StopWorktreeApplication(directory, active.InstanceId!.Value), token))
            Check(stopped.IsSuccessStatusCode, "Explicit Stop-all did not clean known handles");
        var final = await Read(); Check(final.Services.All(service => service.ProcessIds.Length == 0) && final.Services.Single(service => service.Name == "Tools").State == "Unknown", "Stop-all erased Unknown or leaked owned processes");
        checks.Add("disable fences new callbacks but not cleanup; Unknown is scoped to its component; decision resolves exact attempt rather than sibling; no retry; explicit Stop-all disposes known handles and retains Unknown");
        var counts = await http.GetFromJsonAsync<JsonElement>("/fixture/state", token);
        Check(counts.GetProperty("tasks").GetInt32() == 0 && counts.GetProperty("runs").GetInt32() == 0, "Independent runtime fabricated a task/process");
        await File.WriteAllTextAsync(Path.Combine(output, "component-runtime-result.json"), JsonSerializer.Serialize(new { passed = true, actualNativeHttp = true, installed = false, realServiceManagementStarted = false, checks, counts }), token);
        Console.WriteLine("PASS independent component native/API/cleanup/Unknown: " + output);
        async Task Until(Func<Task<bool>> ready)
        {
            var end = DateTime.UtcNow.AddSeconds(25);
            while (!await ready()) { if (DateTime.UtcNow > end) throw new Exception("Owned component fixture condition timed out"); await Task.Delay(50, token); }
        }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
