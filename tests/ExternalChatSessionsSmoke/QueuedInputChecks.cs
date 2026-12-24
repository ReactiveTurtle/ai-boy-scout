using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;
using TodoGraph.Plugins.Host;

internal static class QueuedInputChecks
{
    internal static async Task Run(string packages)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6)); var token = deadline.Token;
        var output = Path.GetFullPath("artifacts/external-chat/queued-input-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(output);
        var root = Path.Combine(output, "repository"); var other = Path.Combine(output, "other"); Directory.CreateDirectory(root); Directory.CreateDirectory(other);
        var context = new ContextFixture(root, other); var backend = new ExternalFixture(root); backend.Seed("ses_queued");
        var identity = backend.Sessions["ses_queued"]; identity["projectID"] = "proj_fixture"; identity["cost"] = 0;
        identity["tokens"] = JsonNode.Parse("""{"input":0,"output":0,"reasoning":0,"cache":{"read":0,"write":0}}""");
        identity["time"]!["updated"] = 3d; identity["time"]!["idle"] = 3d; identity["permissions"] = new JsonArray();
        var fixture = Environment.GetEnvironmentVariable("CONTINUATION_OPENAPI_FIXTURE") ?? throw new Exception("Pinned owned public fixture required");
        var bytes = await File.ReadAllBytesAsync(fixture, token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "458DA206A07101287C03E91483975BE77EC89A9E9F94634D89A7921EED5D1C04") throw new Exception("Public fixture changed");
        var schema = JsonNode.Parse(bytes)!.AsObject(); await Compatibility227Checks.ApplyObserved(schema, token);
        var prefix = JsonNode.Parse("""{"data":[{"id":"msg_idle","time":{"created":3},"type":"idle","outcome":"succeeded"},{"id":"msg_assistant","time":{"created":1,"completed":2},"type":"assistant","agent":"fixture","model":{"id":"chat","providerID":"fixture"},"finish":"stop","content":[{"type":"text","text":"owned"}]}],"cursor":{"previous":null,"next":null}}""")!;
        var inputs = new JsonArray(); var forms = new JsonArray(); var permissions = new JsonArray();
        var patches = 0; var forbidden = 0; var count = 0; var serial = 0; var loseAck = false; var delayPatch = false;
        var nativeBuilder = WebApplication.CreateBuilder(); nativeBuilder.WebHost.UseUrls("http://127.0.0.1:0"); nativeBuilder.Logging.ClearProviders();
        await using var native = nativeBuilder.Build();
        native.MapGet("/openapi.json", () => Results.Json(schema));
        native.MapGet("/api/session/{sid}", () => Results.Json(new JsonObject { ["data"] = identity.DeepClone() }));
        native.MapGet("/api/session/{sid}/message", () => Results.Json(prefix));
        native.MapGet("/api/session/{sid}/{suffix}", (string suffix) => Results.Json(new JsonObject { ["data"] = (suffix switch { "inbox" => inputs, "form" => forms, "permission" => permissions, _ => throw new Exception("Unexpected read") }).DeepClone() }));
        native.MapMethods("/api/session/{sid}/inbox/{id}", ["PATCH"], async (string sid, string id, HttpContext http) =>
        {
            patches++;
            var data = await http.Request.ReadFromJsonAsync<JsonObject>(token);
            if (sid != "ses_queued" || data?.Count != 1 || data["delivery"]?.GetValue<string>() != "steer" || inputs.Count != 1 || inputs[0]!["id"]!.GetValue<string>() != id) throw new Exception("Wrong ORIGINAL input wake");
            if (delayPatch) await Task.Delay(150, token);
            inputs[0]!["delivery"] = "steer";
            return loseAck ? Results.StatusCode(503) : Results.NoContent();
        });
        native.MapMethods("/{**path}", ["POST", "PUT", "PATCH", "DELETE"], () => { forbidden++; return Results.StatusCode(500); });
        await native.StartAsync(token);
        var adapter = new ExternalSessionBackend(new Transport(new(native.Urls.Single())));
        backend.QueuedPrepare = adapter.PrepareQueuedInputAsync;
        var inbox = new InboxFixture(); var dbPath = Path.Combine(output, "sessions.db");
        WebApplication Build()
        {
            var b = WebApplication.CreateBuilder(); b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders();
            b.Services.AddSessionManagement(dbPath); b.Services.AddSingleton<IExternalSessionBackend>(backend);
            b.Services.AddSingleton<IUserChatContext>(context); b.Services.AddSingleton<IPluginProjectContext>(context); b.Services.AddSingleton<IPluginProjectSettings>(context);
            b.Services.AddSingleton<IInboxChoiceRequests>(inbox); b.Services.AddSingleton<IInboxNativePermissions>(inbox); b.Services.AddSingleton<IDevelopmentDialog>(new DialogFixture());
            using var logs = LoggerFactory.Create(_ => { }); var catalog = PluginCatalog.Discover(b.Services, Path.GetFullPath(packages), logs.CreateLogger("Plugins"));
            var app = b.Build(); catalog.Map(app); return app;
        }
        var assertionSync = new object();
        void Check(bool success, string name)
        {
            lock (assertionSync)
            {
                count++; File.AppendAllText(Path.Combine(output, "assertions.jsonl"), JsonSerializer.Serialize(new { number = count, passed = success, name }) + "\n");
                if (!success) throw new Exception(name + "; evidence: " + output);
            }
        }
        string Seed(string kind = "synthetic", string delivery = "queue")
        {
            inputs.Clear(); var id = "msg_existing_" + ++serial;
            inputs.Add(new JsonObject { ["id"] = id, ["sessionID"] = "ses_queued", ["time"] = new JsonObject { ["created"] = 4 }, ["type"] = kind,
                ["payload"] = kind is "synthetic" or "user" ? new JsonObject { ["text"] = "Original tool completion, never a new prompt " + new string('x', 1100) } : new JsonObject(), ["delivery"] = delivery });
            return id;
        }
        var app = Build(); await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
        var service = app.Services.GetRequiredService<IExternalChatSessions>(); var link = await service.AttachAsync("development-chat", context.ProjectId, root, "ses_queued", token);
        var alias = await service.AttachAsync("development-chat", context.ProjectId, other, "ses_queued", token);
        var route = $"/api/plugins/development-chat/projects/{context.ProjectId}/external/links/{link.LinkId}/queued-inputs";
        var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        async Task<ExternalQueuedInputs> Read() => (await client.GetFromJsonAsync<ExternalQueuedInputs>(route, token))!;
        async Task<ExternalInputWake> Wake(string id, string revision)
        {
            using var response = await client.PostAsJsonAsync(route + "/" + id + "/wake", new ExternalInputWakeRequest(revision), token);
            var text = await response.Content.ReadAsStringAsync(token); Check(response.StatusCode == HttpStatusCode.OK, "Wake receipt HTTP200: " + text);
            return JsonSerializer.Deserialize<ExternalInputWake>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
        async Task<string> Journal()
        {
            await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()); await db.OpenAsync(token);
            await using var command = db.CreateCommand(); command.CommandText = "SELECT * FROM external_input_wakes ORDER BY InputId";
            await using var reader = await command.ExecuteReaderAsync(token); var rows = new List<string>();
            while (await reader.ReadAsync(token)) rows.Add(JsonSerializer.Serialize(Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue).ToArray()));
            return string.Join("\n", rows);
        }
        try
        {
            var id = Seed(); var view = await Read();
            Check(view.Contract == "external-chat-queued-input-v1" && view.Items.Count == 1 && view.Items[0] is { Kind: "synthetic", PreviewTruncated: true, Preview.Length: 1000 } && patches == 0, "Bounded actual synthetic inspection without writes");
            var before = inputs.ToJsonString(); delayPatch = true;
            var both = await Task.WhenAll(Wake(id, view.Revision), Wake(id, view.Revision)); delayPatch = false;
            Check(both.All(r => r.State == "Accepted") && patches == 1 && backend.Sends == 0 && forbidden == 0 && inputs[0]!["payload"]!.ToJsonString() == JsonNode.Parse(before)![0]!["payload"]!.ToJsonString(), "Concurrent original wake emits exactly one PATCH, no prompt/body change");
            var originalJournal = await Journal();
            var receipt = await client.GetFromJsonAsync<ExternalInputWake>(route + "/" + id + "/wake", token);
            Check(receipt!.State == "Accepted" && originalJournal == await Journal() && patches == 1 && inbox.Choices.Count == 0, "Original status GET is pure/no AInbox");
            using (var changed = await client.PostAsJsonAsync(route + "/" + id + "/wake", new ExternalInputWakeRequest(new string('0', 64)), token)) Check(changed.StatusCode == HttpStatusCode.Conflict && patches == 1, "Changed revision cannot replace original wake");
            using (var aliased = await client.PostAsJsonAsync(route.Replace(link.LinkId.ToString(), alias.LinkId.ToString()) + "/" + id + "/wake", new ExternalInputWakeRequest(view.Revision), token)) Check(aliased.StatusCode == HttpStatusCode.Conflict && patches == 1, "Alias cannot create another wake of original input");
            foreach (var scenario in new[] { "stale", "multiple", "question", "permission", "running", "payload", "compaction", "already-steer", "busy-worktree" })
            {
                id = Seed(scenario == "compaction" ? "compaction" : "user", scenario == "already-steer" ? "steer" : "queue"); view = await Read();
                if (scenario == "multiple") inputs.Add(inputs[0]!.DeepClone()); if (scenario == "multiple") inputs[1]!["id"] = "msg_extra";
                if (scenario == "question") forms.Add(JsonNode.Parse("""{"id":"form_pending","sessionID":"ses_queued","title":"owned","fields":[]}"""));
                if (scenario == "permission") permissions.Add(JsonNode.Parse("""{"id":"perm_pending","sessionID":"ses_queued","action":"read","resources":[]}"""));
                if (scenario == "running") identity["time"]!["busy"] = 5d;
                if (scenario == "payload") inputs[0]!["payload"]!["text"] = "Changed original";
                if (scenario == "busy-worktree") context.Idle = false;
                var previous = patches; var result = await Wake(id, scenario == "stale" ? new string('0', 64) : view.Revision);
                Check(result.State == "NotSent" && patches == previous, "Fresh fail-closed no wake: " + scenario);
                forms.Clear(); permissions.Clear(); identity["time"]!.AsObject().Remove("busy"); context.Idle = true;
                Check((await Wake(id, scenario == "stale" ? new string('0', 64) : view.Revision)).State == "NotSent" && patches == previous, "Known NotSent never silently retries: " + scenario);
            }
            id = Seed(); view = await Read(); context.Enabled = false;
            using (var denied = await client.PostAsJsonAsync(route + "/" + id + "/wake", new ExternalInputWakeRequest(view.Revision), token))
            {
                await File.WriteAllTextAsync(Path.Combine(output, "disabled-response.json"), await denied.Content.ReadAsStringAsync(token), token);
                Check(denied.StatusCode == HttpStatusCode.Forbidden && patches == 1, "Host disabled-project guard remains403 before native wake; actual=" + denied.StatusCode);
            }
            context.Enabled = true;
            foreach (var literal in new[] { "{\"expectedRevision\":\"" + view.Revision + "\",\"text\":\"new prompt forbidden\"}", "{\"expectedRevision\":\"" + view.Revision + "\",\"expectedRevision\":\"" + view.Revision + "\"}", new string('x', 3000) })
            {
                using var bad = await client.PostAsync(route + "/" + id + "/wake", new StringContent(literal, System.Text.Encoding.UTF8, "application/json"), token);
                Check(bad.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge && patches == 1, "Strict bounded body rejects unknown/duplicate/oversize input");
            }
            loseAck = true; var unknown = await Wake(id, view.Revision);
            Check(unknown.State == "Unknown" && patches == 2, "Possible accepted PATCH/lost response remains Unknown");
            client.Dispose(); await app.StopAsync(token); await app.DisposeAsync();
            app = Build(); await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
            client = new HttpClient { BaseAddress = new(app.Urls.Single()) }; service = app.Services.GetRequiredService<IExternalChatSessions>();
            var saved = await Journal();
            Check((await Wake(id, view.Revision)).State == "Unknown" && patches == 2 && saved == await Journal(), "Restart duplicate remains original Unknown, no PATCH/journal change");
            receipt = await client.GetFromJsonAsync<ExternalInputWake>(route + "/" + id + "/wake", token);
            Check(receipt!.State == "Unknown" && saved == await Journal() && patches == 2, "Restart pure GET does not infer success or retry");
            var blocked = false;
            try { await service.SendAsync("development-chat", context.ProjectId, alias.LinkId, Guid.NewGuid(), "not sent", token); } catch (InvalidOperationException) { blocked = true; }
            Check(blocked && backend.Sends == 0 && patches == 2 && forbidden == 0, "Unknown wake fences legacy sends and aliases");
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, assertions = count, nativePatches = patches, newPrompts = forbidden + backend.Sends, productionQueueTouched = false }), token);
            Console.WriteLine($"PASS queued input: {count} assertions; {output}");
        }
        finally { client.Dispose(); await app.StopAsync(CancellationToken.None); await app.DisposeAsync(); await native.StopAsync(CancellationToken.None); }
    }
    private sealed class Transport(Uri address) : ISessionTransport
    {
        public string RegistrationPath => throw new Exception("No registered service access");
        public Uri RegisteredAddress() => throw new Exception("No shared registration access");
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token) => throw new Exception("No registered chat/service start");
        public HttpMessageHandler CreateProtocolHandler() => throw new Exception("No service lifecycle");
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => Task.FromResult<INativeSessionConnection>(new Connection(address));
    }
    private sealed class Connection(Uri address) : INativeSessionConnection
    {
        public HttpClient Client { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }) { BaseAddress = address };
        public string Version => "2.2.7";
        public int ProcessId => Environment.ProcessId;
        public void Dispose() => Client.Dispose();
    }
}
