using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;

internal static class RefreshContextLive
{
    public static async Task RunAsync(string savedPath)
    {
        var source = await File.ReadAllTextAsync(savedPath);
        var plan = OpenCodeRefreshContext.Create(source);
        Check(JsonNode.DeepEquals(JsonNode.Parse(source), RefreshContextSmoke.Reconstruct(plan)), "Saved input was not projected losslessly.");
        Console.WriteLine($"PASS: saved input {source.Length:N0} chars -> {plan.Packets.Count} lossless bounded source packets; all values preserved");
        using var input = JsonDocument.Parse(source);
        var value = input.RootElement;
        var target = Target(value.GetProperty("updatedDefinition"));
        var root = Path.Combine(Path.GetTempPath(), "opencode", "refresh-context-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(18));
        var token = deadline.Token;
        using var native = await OpenCodeSharedServiceConnection.ConnectAsync(OpenCodeSharedServiceConnection.RegistrationPath, token);
        using var http = new HttpClient(new ProgressHandler { InnerHandler = new OpenCodeV2ProtocolHandler(OpenCodeSharedServiceConnection.RegistrationPath) });
        var options = Options.Create(new OpenCodeServerOptions { ChatServerAddress = OpenCodeSharedServiceConnection.RegisteredAddress });
        var client = new OpenCodeProcessRefreshClient(http, options, new RefreshContextSmoke.EnvironmentStub(root));
        var request = new ProcessRefreshAssessment(Random.Shared.Next(1000000, 2000000), Guid.NewGuid(), Guid.NewGuid(), source, target, null, null, 0);
        string? session = null;
        string? messageId = null;
        using var business = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207/") };
        const string businessPath = "api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/5f22f6bd-7763-4c52-a64d-2c600888a721/process-run";
        var before = (await business.GetFromJsonAsync<JsonObject>(businessPath, token))!;
        try
        {
            Task Chat(OpenCodeChatReference chat) { session = chat.SessionId; return Task.CompletedTask; }
            Task Message(string id) { messageId = id; return Task.CompletedTask; }
            var result = await client.EvaluateAsync(request, Chat, Message, _ => Task.CompletedTask, token);
            result.Validate(target);
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(savedPath)!, "bounded-refresh-result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), token);
            var sessions = (await http.GetFromJsonAsync<JsonArray>("session/" + session + "/children", token))!.Select(s => s!["id"]!.GetValue<string>()).Append(session!).ToArray();
            foreach (var id in sessions)
            {
                using var response = await native.Client.GetAsync("api/session/" + id + "/message?limit=100&order=asc", token);
                response.EnsureSuccessStatusCode();
                var timeline = (await response.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!.AsArray();
                Check(!timeline.Any(m => m!["type"]!.GetValue<string>() == "compaction"), "Native compaction occurred in a bounded fixture chat.");
            }
            using var restoredHttp = new HttpClient(new OpenCodeV2ProtocolHandler(OpenCodeSharedServiceConnection.RegistrationPath));
            var restored = new OpenCodeProcessRefreshClient(restoredHttp, options, new RefreshContextSmoke.EnvironmentStub(root));
            var recovered = await restored.EvaluateAsync(request with { SessionId = session, MessageId = messageId }, Chat, Message, _ => Task.CompletedTask, token);
            Check(recovered == result, "Reconstructed observer did not reuse the saved final assessment.");
            var after = (await business.GetFromJsonAsync<JsonObject>(businessPath, token))!;
            Check(before["id"]!.ToJsonString() == after["id"]!.ToJsonString() && before["status"]!.ToJsonString() == after["status"]!.ToJsonString() &&
                before["refresh"]!.ToJsonString() == after["refresh"]!.ToJsonString(), "Business task was changed during isolated verification.");
            Console.WriteLine($"PASS: native saved-input assessment selected valid Stage {result.StageId}; {sessions.Length} fixture chats, no compaction; final result recovered without resubmission; real operation/run unchanged");
        }
        finally
        {
            if (session is not null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                using var cleanupHttp = new HttpClient(new OpenCodeV2ProtocolHandler(OpenCodeSharedServiceConnection.RegistrationPath));
                var sessions = new OpenCodeSessionClient(cleanupHttp, options);
                await sessions.AbortSessionAsync(session, root, cleanup.Token);
                await sessions.DeleteSessionTreeAsync(session, root, cleanup.Token);
                using var evicted = await native.Client.DeleteAsync("api/debug/location?location[directory]=" + Uri.EscapeDataString(root), cleanup.Token);
                evicted.EnsureSuccessStatusCode();
            }
            Directory.Delete(root, true);
        }
    }

    private static ProcessSnapshot Target(JsonElement value)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        string? Text(JsonElement node, string key) => node.TryGetProperty(key, out var text) && text.ValueKind != JsonValueKind.Null ? text.GetString() : null;
        var snapshots = value.GetProperty("stageSnapshots").EnumerateArray().Select(s => ProcessStageSnapshot.Rehydrate(
            s.GetProperty("hash").GetString()!, Text(s, "model"), Text(s, "basePrompt"), s.GetProperty("instructions").GetString()!,
            s.GetProperty("backwardLink").Deserialize<ProcessStageBackwardLink>(json), s.GetProperty("role").Deserialize<ProcessStageRole>(json),
            Text(s, "variant"), Text(s, "title"), Text(s, "completionCriteria"), s.GetProperty("workflow").Deserialize<ProcessStageWorkflow>(json))).ToArray();
        var blocks = value.GetProperty("blocks").EnumerateArray().Select(b => ProcessBlockSnapshot.Rehydrate(b.GetProperty("blockId").GetGuid(), b.GetProperty("position").GetInt32(),
            b.GetProperty("stages").EnumerateArray().Select(s => new ProcessStageSnapshotReference(s.GetProperty("stageId").GetGuid(), s.GetProperty("stageHash").GetString()!, s.GetProperty("position").GetInt32())).ToArray())).ToArray();
        return ProcessSnapshot.Rehydrate(value.GetProperty("processId").GetGuid(), value.GetProperty("name").GetString()!, blocks, snapshots);
    }

    private sealed class ProgressHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/prompt_async", StringComparison.Ordinal))
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                var envelope = JsonNode.Parse(body["parts"]![0]!["text"]!.GetValue<string>())!;
                Console.WriteLine($"DISPATCH: {envelope["phase"]?.GetValue<string>() ?? "final"} {envelope["part"]}/{envelope["parts"]}, {OpenCodeRefreshContext.Bytes(body["parts"]![0]!["text"]!.GetValue<string>())} UTF-8 bytes");
            }
            return await base.SendAsync(request, token);
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
