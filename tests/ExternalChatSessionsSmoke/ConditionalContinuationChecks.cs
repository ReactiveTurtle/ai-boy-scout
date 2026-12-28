using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;
using TodoGraph.Plugins.Host;

internal static class ConditionalContinuationChecks
{
    internal static async Task Run(string packages, bool observed227 = false, bool observed267 = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
        var output = Path.GetFullPath("artifacts/external-chat/continuation-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(output);
        using var saves = new SaveChangesCounter();
        await File.WriteAllTextAsync(Path.Combine(output, "independent-case-plan.json"), """["lost-client-response-after-Sent","duplicate-ack-wrong-first","duplicate-ack-wrong-last","unknown-length-oversize","unknown-length-valid-control"]""", token);
        var root = Path.Combine(output, "repository"); var other = Path.Combine(output, "other-worktree"); Directory.CreateDirectory(root); Directory.CreateDirectory(other);
        var context = new ContextFixture(root, other); var backend = new ExternalFixture(root); backend.Seed("ses_continuation");
        var identity = backend.Sessions["ses_continuation"]; identity["projectID"] = "proj_fixture"; identity["cost"] = 0;
        identity["tokens"] = JsonNode.Parse("""{"input":0,"output":0,"reasoning":0,"cache":{"read":0,"write":0}}""");
        identity["time"]!["updated"] = 3d; identity["time"]!["idle"] = 3d; identity["permissions"] = new JsonArray();
        var official = Environment.GetEnvironmentVariable("CONTINUATION_OPENAPI_FIXTURE") ?? throw new Exception("Use the pinned owned OpenAPI fixture, never a live schema URL.");
        if (!Compatibility267Checks.KnownPublic(await File.ReadAllBytesAsync(official, token))) throw new Exception("Normative source fixture hash changed");
        var schema = JsonNode.Parse(await File.ReadAllTextAsync(official, token))!.AsObject();
        if (observed227) await Compatibility227Checks.ApplyObserved(schema, token);
        if (observed267) await Compatibility267Checks.ApplyObserved(schema, token);
        var frozen = schema.DeepClone();
        var prefix = GoodPrefix(); var accepted = new Dictionary<string, string>(); var sequence = new List<string>();
        var posts = 0; var forbiddenMutations = 0; var assertions = 0; var serial = 0; var identityReads = 0;
        var ackMode = "good"; var receiptVisible = true; var pendingForm = false; string? rawPrefix = null, rawAck = null; Action? afterSchema = null; Action? afterIdentity = null;
        var transport = new OwnedTransport { Version = observed267 ? "2.6.7" : observed227 ? "2.2.7" : "2.fixture" };
        var nb = WebApplication.CreateBuilder(); nb.WebHost.UseUrls("http://127.0.0.1:0"); nb.Logging.ClearProviders();
        await using var native = nb.Build();
        native.Use(async (http, next) => { sequence.Add(http.Request.Method + " " + http.Request.Path + http.Request.QueryString); await next(http); });
        native.MapGet("/openapi.json", () => { var callback = afterSchema; afterSchema = null; callback?.Invoke(); return Results.Json(schema); });
        native.MapGet("/api/session/{sid}", (string sid) => { identityReads++; var body = identity.DeepClone(); var callback = afterIdentity; afterIdentity = null; callback?.Invoke(); return Results.Json(new JsonObject { ["data"] = body }); });
        native.MapGet("/api/session/{sid}/message", () => rawPrefix is not null ? Results.Bytes(Encoding.UTF8.GetBytes(rawPrefix), "application/json") : Results.Json(prefix));
        native.MapGet("/api/session/{sid}/message/{id}", (string id) => receiptVisible && accepted.TryGetValue(id, out var text) ? Results.Json(new JsonObject { ["data"] = JsonNode.Parse("""{"id":"placeholder","time":{"created":4},"type":"user","text":"placeholder"}""")!.AsObject().WithText(id, text) }) : Results.NotFound());
        native.MapGet("/api/session/{sid}/{suffix}", (string suffix) => Results.Json(new JsonObject { ["data"] = suffix == "form" && pendingForm ? JsonNode.Parse("""[{"id":"form_pending","sessionID":"ses_continuation","title":"owned","fields":[]}]""") : new JsonArray() }));
        native.MapPost("/api/session/{sid}/prompt", async (HttpContext http, string sid) =>
        {
            posts++;
            var body = (await http.Request.ReadFromJsonAsync<JsonObject>(token))!;
            var id = body["id"]!.GetValue<string>(); var text = body["text"]!.GetValue<string>();
            if (sid != "ses_continuation" || !id.StartsWith("msg_tg_cont_", StringComparison.Ordinal) || id.Length != 44 || body.Count != 4 || body["delivery"]!.GetValue<string>() != "queue" || body["resume"]!.GetValue<bool>() != true) throw new Exception("Wrong FIRST native payload");
            accepted[id] = text;
            if (ackMode == "status") return Results.StatusCode(503);
            if (ackMode == "conflict") return Results.Conflict();
            if (rawAck is not null) return Results.Bytes(Encoding.UTF8.GetBytes(rawAck), "application/json");
            var item = new JsonObject { ["id"] = ackMode == "wrong-id" ? "msg_other" : id, ["sessionID"] = ackMode == "wrong-session" ? "ses_other" : sid,
                ["time"] = new JsonObject { ["created"] = 4 }, ["type"] = "user", ["payload"] = new JsonObject { ["text"] = text }, ["delivery"] = "queue" };
            if (ackMode == "attachment") item["payload"]!["files"] = new JsonArray(new JsonObject());
            if (ackMode == "null-files") item["payload"]!["files"] = null;
            if (ackMode is "boundary-marker-control" or "boundary-duplicate-wrong-first" or "boundary-duplicate-wrong-last")
                item["payload"]!["metadata"] = new JsonObject { ["fixture_marker_not_for_projection_G1"] = 0 };
            if (ackMode is "boundary-duplicate-wrong-first" or "boundary-duplicate-wrong-last")
            {
                var wrong = item.DeepClone(); wrong["id"] = "msg_wrong_original";
                var good = item.ToJsonString(); var bad = wrong.ToJsonString();
                var literal = "{\"data\":" + (ackMode.EndsWith("first", StringComparison.Ordinal) ? bad : good) + ",\"data\":" +
                    (ackMode.EndsWith("first", StringComparison.Ordinal) ? good : bad) + "}";
                var bytes = Encoding.UTF8.GetBytes(literal);
                await File.WriteAllBytesAsync(Path.Combine(output, ackMode + "-served.json"), bytes, token);
                File.AppendAllText(Path.Combine(output, "independent-ack-served.jsonl"), JsonSerializer.Serialize(new { scenario = ackMode, nativeMessageId = id,
                    status = 200, contentType = "application/json", bytes = bytes.Length, sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) }) + "\n");
                return Results.Bytes(bytes, "application/json"); // Literal duplicate data properties remain on the wire.
            }
            return Results.Json(new JsonObject { ["data"] = item });
        });
        native.MapMethods("/{**path}", ["POST", "PUT", "PATCH", "DELETE"], () => { forbiddenMutations++; return Results.StatusCode(500); });
        await native.StartAsync(token); transport.Address = new(native.Urls.Single());
        var adapter = new ExternalSessionBackend(transport); Func<IExternalContinuationPlan, IExternalContinuationPlan>? wrap = null;
        backend.ContinuationPrepare = async (id, ct) => { var plan = await adapter.PrepareContinuationAsync(id, ct); return wrap?.Invoke(plan) ?? plan; };
        var inbox = new InboxFixture(); var dbPath = Path.Combine(output, "sessions.db");
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddSessionManagement(dbPath); builder.Services.AddSingleton<IExternalSessionBackend>(backend);
        builder.Services.AddSingleton<ISessionTransport>(transport); builder.Services.AddSingleton<ISessionBackend>(new SafeBackend());
        builder.Services.AddSingleton<IUserChatContext>(context); builder.Services.AddSingleton<IPluginProjectContext>(context); builder.Services.AddSingleton<IPluginProjectSettings>(context);
        builder.Services.AddSingleton<IInboxChoiceRequests>(inbox); builder.Services.AddSingleton<IInboxNativePermissions>(inbox); builder.Services.AddSingleton<IDevelopmentDialog>(new DialogFixture());
        using var logs = LoggerFactory.Create(_ => { }); var catalog = PluginCatalog.Discover(builder.Services, Path.GetFullPath(packages), logs.CreateLogger("Plugins"));
        await using var app = builder.Build();
        var streamStats = new Dictionary<string, (long Read, long? Length, int Status)>();
        app.Use(async (http, next) =>
        {
            var scenario = http.Request.Headers["X-Owned-Stream-Case"].ToString();
            if (scenario.Length == 0) { await next(http); return; }
            var original = http.Request.Body; using var counted = new CountedReadStream(original, leaveOpen: true); http.Request.Body = counted;
            try { await next(http); }
            finally
            {
                streamStats[scenario] = (counted.BytesRead, http.Request.ContentLength, http.Response.StatusCode);
                File.AppendAllText(Path.Combine(output, "independent-stream-reads.jsonl"), JsonSerializer.Serialize(new { scenario, bytesRead = counted.BytesRead,
                    contentLength = http.Request.ContentLength, transferEncoding = http.Request.Headers.TransferEncoding.ToString(), status = http.Response.StatusCode }) + "\n");
                http.Request.Body = original;
            }
        });
        catalog.Map(app);
        void Check(bool success, string name)
        {
            assertions++; File.AppendAllText(Path.Combine(output, "assertions.jsonl"), new JsonObject { ["number"] = assertions, ["passed"] = success, ["case"] = name }.ToJsonString() + "\n");
            if (!success) throw new Exception(name + "; evidence: " + output);
        }
        // Upgrade the ACTUAL previous migrations on a new private SQLite, not an installed copy or EnsureCreated.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var type = typeof(SessionManagementModule).Assembly.GetType("SessionManagement.Persistence.SessionDbContext")!;
            var db = (DbContext)scope.ServiceProvider.GetRequiredService(type);
            await db.GetService<IMigrator>().MigrateAsync("20261203160000_AddCoordinatorChatBindings", token);
        }
        async Task<string> Sql(string sql)
        {
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()); await connection.OpenAsync(token);
            await using var command = connection.CreateCommand(); command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync(token); var rows = new List<string>();
            while (await reader.ReadAsync(token)) rows.Add(JsonSerializer.Serialize(Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i)).ToArray()));
            return string.Join("\n", rows);
        }
        await Sql("INSERT INTO external_chat_links (Id,Consumer,ProjectId,Directory,DirectoryKey,SessionId) VALUES ('11111111-1111-1111-1111-111111111111','legacy','22222222-2222-2222-2222-222222222222','private','PRIVATE','ses_legacy'); INSERT INTO external_chat_sends (RequestId,LinkId,Text,State,Error,DecisionGeneration,DecisionId,DecisionUndelivered) VALUES ('33333333-3333-3333-3333-333333333333','11111111-1111-1111-1111-111111111111','legacy-private-text','Waiting','legacy-error',2,17,1);");
        await Sql("INSERT INTO coordinator_chat_bindings (OwnerId,ProjectId,Consumer,RequestId,ChatId,LinkId,SessionId,Directory,Title,OriginalPermissions,State,HistoryThroughId,InstructionKey,Instructions,Error,DecisionId,DecisionGeneration,DecisionUndelivered) VALUES ('44444444-4444-4444-4444-444444444444','22222222-2222-2222-2222-222222222222','legacy','55555555-5555-5555-5555-555555555555','66666666-6666-6666-6666-666666666666','11111111-1111-1111-1111-111111111111','ses_legacy_coordinator','private','owned old title','[]','Waiting','msg_old_history','old-key','old instruction','old error',19,3,1);");
        var previousRows = await Sql("SELECT * FROM external_chat_sends ORDER BY RequestId");
        var oldLinks = await Sql("SELECT * FROM external_chat_links ORDER BY Id"); var oldBindings = await Sql("SELECT * FROM coordinator_chat_bindings ORDER BY OwnerId");
        await app.Services.InitializeSessionManagementAsync(token);
        Check(previousRows.Contains("legacy-private-text") && previousRows == await Sql("SELECT * FROM external_chat_sends ORDER BY RequestId"), "Actual previous-schema upgrade preserves FULL populated legacy send row");
        Check(oldLinks == await Sql("SELECT * FROM external_chat_links ORDER BY Id") && oldBindings.Contains("old instruction") && oldBindings == await Sql("SELECT * FROM coordinator_chat_bindings ORDER BY OwnerId"), "Upgrade preserves all columns of populated legacy links/coordinator binding");
        Check((await Sql("SELECT name FROM sqlite_master WHERE type='table' AND name='external_continuations'")).Contains("external_continuations"), "Upgrade creates separate continuation table");
        var journalColumns = await Sql("PRAGMA table_info(external_continuations)");
        Check(new[] { "RequestId", "Fingerprint", "Phase", "AckSource", "AckAt", "AckFingerprint" }.All(journalColumns.Contains), "Independent upgrade exposes continuation binding/phase/witness columns");
        await File.WriteAllTextAsync(Path.Combine(output, "migration-upgrade.json"), JsonSerializer.Serialize(new { previousRows, oldLinks, oldBindings,
            afterSends = await Sql("SELECT * FROM external_chat_sends ORDER BY RequestId"), afterLinks = await Sql("SELECT * FROM external_chat_links ORDER BY Id"),
            afterBindings = await Sql("SELECT * FROM coordinator_chat_bindings ORDER BY OwnerId"), journalColumns,
            migrations = await Sql("SELECT MigrationId FROM session_module_migrations ORDER BY MigrationId") }), token);
        await using (var fresh = new ServiceCollection().AddSessionManagement(Path.Combine(output, "fresh.db")).BuildServiceProvider())
        {
            await fresh.InitializeSessionManagementAsync(token);
            await using var scope = fresh.CreateAsyncScope();
            var db = (DbContext)scope.ServiceProvider.GetRequiredService(typeof(SessionManagementModule).Assembly.GetType("SessionManagement.Persistence.SessionDbContext")!);
            Check((await db.Database.GetAppliedMigrationsAsync(token)).Contains("20261221170000_AddExternalContinuations"), "Fresh Database.Migrate applies new journal and model snapshot");
        }
        await app.StartAsync(token); var service = app.Services.GetRequiredService<IExternalChatSessions>();
        var link = await service.AttachAsync("development-chat", context.ProjectId, root, "ses_continuation", token);
        var alias = await service.AttachAsync("development-chat", context.ProjectId, other, "ses_continuation", token);
        var path = $"/api/plugins/development-chat/projects/{context.ProjectId}/external/links/{link.LinkId}/continuations";
        using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        ExternalContinuationRequest Request() => new(Guid.NewGuid(), "G1_PRIVATE_TEXT", prefix["data"]![0]!["id"]!.GetValue<string>(), prefix["data"]![1]!["id"]!.GetValue<string>());
        void Boundary() { serial++; prefix["data"]![0]!["id"] = "msg_idle_" + serial; prefix["data"]![1]!["id"] = "msg_assistant_" + serial; }
        async Task<ExternalContinuationReceipt> Submit(ExternalContinuationRequest request)
        {
            using var response = await client.PostAsJsonAsync(path, request, token); var text = await response.Content.ReadAsStringAsync(token);
            await File.WriteAllTextAsync(Path.Combine(output, "last-submit.json"), text, token);
            await File.WriteAllTextAsync(Path.Combine(output, $"submit-{request.RequestId:N}-{assertions}.json"), text, token);
            Check(response.StatusCode == HttpStatusCode.OK && !text.Contains("G1_PRIVATE_TEXT") && !text.Contains("fixture_marker_not_for_projection_G1") && !text.Contains("payload\""), "Actual isolated POST/static private receipt HTTP200");
            return JsonSerializer.Deserialize<ExternalContinuationReceipt>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
        async Task<ExternalContinuationReceipt> Observe(Guid id)
        {
            var before = await Sql("SELECT * FROM external_continuations ORDER BY RequestId"); var postCount = posts; var choiceCount = inbox.Choices.Count;
            var receipt = await client.GetFromJsonAsync<ExternalContinuationReceipt>(path + "/" + id, token);
            Check(before == await Sql("SELECT * FROM external_continuations ORDER BY RequestId") && posts == postCount && inbox.Choices.Count == choiceCount, "Pure GET zero journal/native/AInbox mutation");
            return receipt!;
        }
        async Task ReleaseUnknown()
        {
            receiptVisible = true;
            await service.SendAsync("development-chat", context.ProjectId, alias.LinkId, Guid.NewGuid(), "owned legacy operation after exact proof", token);
        }
        var oldProvider = new OldProvider();
        try { await ((IExternalSessionBackend)oldProvider).PrepareContinuationAsync("ses_continuation", token); Check(false, "Expected explicit unsupported provider"); }
        catch (NotSupportedException) { Check(oldProvider.Calls == 0, "Old provider DIM explicit unsupported, no legacy fallback"); }
        var oldHost = new OldHost();
        try { await ((IExternalChatSessions)oldHost).SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, Request(), token); Check(false, "Expected unsupported old host"); }
        catch (NotSupportedException) { Check(oldHost.Calls == 0, "Old host submit DIM explicit unsupported, no legacy Send"); }
        try { await ((IExternalChatSessions)oldHost).ObserveContinuationAsync("development-chat", context.ProjectId, link.LinkId, Guid.NewGuid(), token); Check(false, "Expected unsupported old host read"); }
        catch (NotSupportedException) { Check(oldHost.Calls == 0, "Old host receipt DIM explicit unsupported, no legacy Check"); }
        // Native shape/selection and machine conditions: all reject BEFORE POST, with durable known NotSent.
        foreach (var scenario in new[] { "running", "wrong-boundary", "newest-user", "changed-after-preliminary", "new-input", "pending-form", "child", "empty-project", "project-changed", "duplicate", "unsupported" })
        {
            Boundary(); var request = Request(); var count = posts;
            if (scenario == "running") identity["time"]!["busy"] = 5;
            if (scenario == "wrong-boundary") request = request with { ExpectedIdleId = "msg_wrong" };
            if (scenario == "newest-user") prefix["data"]![0]!["type"] = "user";
            if (scenario == "changed-after-preliminary") context.AfterIdle = () => identity["time"]!["busy"] = 5;
            if (scenario == "new-input") context.AfterIdle = () => prefix["data"]![0]!["id"] = "msg_newer_idle";
            if (scenario == "pending-form") pendingForm = true;
            if (scenario == "child") identity["parentID"] = "ses_private_parent";
            if (scenario == "empty-project") identity["projectID"] = "";
            if (scenario == "project-changed") context.AfterIdle = () => identity["projectID"] = "proj_other";
            if (scenario == "duplicate") rawPrefix = "{\"data\":[],\"data\":[],\"fixture_marker_not_for_projection_G1\":0}";
            if (scenario == "unsupported") schema["paths"]!["/api/session/{sessionID}/prompt"]!["post"]!["requestBody"] = new JsonObject();
            var receipt = await Submit(request);
            Check(receipt is { State: "NotSent", MayExecute: false } && posts == count, "Pre-submit " + scenario + " known NotSent/0POST");
            Check((await Submit(request)) == receipt && receipt is { State: "NotSent", MayExecute: false } && posts == count, "Original NotSent immutable/no restart including proof timestamp " + scenario);
            identity["time"]!.AsObject().Remove("busy"); identity.Remove("parentID"); identity["projectID"] = "proj_fixture"; pendingForm = false; prefix["data"]![0]!["type"] = "idle"; rawPrefix = null; schema = frozen.DeepClone().AsObject();
        }
        // A known NotSent does not poison the boundary, but only a new explicit request can try fresh guards.
        Boundary(); var rejectedRequest = Request(); identity["time"]!["busy"] = 5;
        Check((await Submit(rejectedRequest)).State == "NotSent", "Known pre-submit rejection recorded"); identity["time"]!.AsObject().Remove("busy");
        Check((await Submit(Request())).State == "Sent" && (await Submit(rejectedRequest)).State == "NotSent", "New explicit GUID after known NotSent allowed, original immutable");
        Boundary(); sequence.Clear(); identityReads = 0; var goodRequest = Request(); var beforePost = posts; var connects = transport.Connects;
        var good = await Submit(goodRequest);
        Check(good is { State: "Sent", MayExecute: true, Code: "ExactOriginalAccepted", ProofSource: "PromptAck" } && good.NativeMessageId == "msg_tg_cont_" + goodRequest.RequestId.ToString("N") && posts == beforePost + 1, "One stable native FIRST POST with validated exact ACK");
        Check(transport.Connects == connects + 1 && sequence.Count(s => s == "GET /openapi.json") == 1 && sequence.Last() == "POST /api/session/ses_continuation/prompt", "One prepared client/schema, no native reads between final check and POST");
        var afterGoodConnects = transport.Connects; Check((await Observe(good.RequestId)).State == "Sent" && transport.Connects == afterGoodConnects, "Valid historical ACK fastpath has no native I/O");
        Check((await Submit(goodRequest)).NativeMessageId == good.NativeMessageId && posts == beforePost + 1, "Duplicate original request never reposts");
        using (var conflict = await client.PostAsJsonAsync(path, goodRequest with { Text = "different text" }, token)) Check(conflict.StatusCode == HttpStatusCode.Conflict && posts == beforePost + 1, "Same GUID changed payload conflict before native");
        Check((await Submit(Request())) is { State: "NotSent", Code: "BoundaryAlreadyReserved" } && posts == beforePost + 1, "Another GUID cannot reuse accepted boundary");
        // A: knowledge loss at the owned CLIENT after core completed and durably saved Sent. Not a server crash.
        Boundary(); var lostRequest = Request(); var lostPosts = posts; var savesBeforeLost = saves.Count;
        using (var lossClient = new HttpClient(new LostResponseHandler(async response =>
        {
            var row = await Sql($"SELECT Phase,AckSource FROM external_continuations WHERE RequestId='{lostRequest.RequestId.ToString().ToUpperInvariant()}'");
            await File.WriteAllTextAsync(Path.Combine(output, "lost-response-durable-row.json"), row, token);
            Check(response.StatusCode == HttpStatusCode.OK && row.Contains("Sent") && row.Contains("PromptAck") && saves.Count > savesBeforeLost && posts == lostPosts + 1,
                "A server saved validated Sent before owned client response loss; SaveChanges instrumentation positive");
        })) { BaseAddress = client.BaseAddress })
        {
            try { using var unexpected = await lossClient.PostAsJsonAsync(path, lostRequest, token); Check(false, "A client must not obtain normal POST receipt"); }
            catch (HttpRequestException error) when (error.Message == "Owned response lost after completed core handler") { Check(true, "A owned DelegatingHandler loses response after completed server call"); }
        }
        var lostRows = await Sql("SELECT * FROM external_continuations ORDER BY RequestId"); var lostSaves = saves.Count; var lostConnects = transport.Connects;
        var lostObserved = await Observe(lostRequest.RequestId);
        Check(lostObserved is { State: "Sent", MayExecute: true, ProofSource: "PromptAck" } && lostObserved.NativeMessageId == "msg_tg_cont_" + lostRequest.RequestId.ToString("N") &&
            lostRows == await Sql("SELECT * FROM external_continuations ORDER BY RequestId") && saves.Count == lostSaves && posts == lostPosts + 1 && transport.Connects == lostConnects,
            "A pure original receipt after client loss has zero SaveChanges/native I/O/POST and validated historical ACK");
        Check((await Submit(lostRequest)).State == "Sent" && posts == lostPosts + 1, "A same GUID cannot resubmit after client response loss");
        Check((await Submit(Request())) is { State: "NotSent", Code: "BoundaryAlreadyReserved" } && posts == lostPosts + 1, "A changed GUID same accepted boundary fenced");
        File.AppendAllText(Path.Combine(output, "independent-boundaries.jsonl"), JsonSerializer.Serialize(new { scenario = "lost-client-response-after-Sent", passed = true, nativePosts = posts - lostPosts, observeSaveChanges = 0 }) + "\n");
        // B: valid JSON, exact right ACK on one side of duplicated data and wrong ACK on the other.
        Boundary(); ackMode = "boundary-marker-control"; var markerControlPosts = posts;
        Check((await Submit(Request())) is { State: "Sent", ProofSource: "PromptAck" } && posts == markerControlPosts + 1,
            "B valid ACK with allowed payload metadata marker is accepted without marker reflection");
        ackMode = "good";
        foreach (var order in new[] { "wrong-first", "wrong-last" })
        {
            Boundary(); var duplicateRequest = Request(); var duplicatePosts = posts; ackMode = "boundary-duplicate-" + order;
            var ambiguousAck = await Submit(duplicateRequest);
            Check(ambiguousAck is { State: "Unknown", MayExecute: true, Code: "NativeAcceptanceUnknown" } && posts == duplicatePosts + 1,
                "B duplicated ACK " + order + " stays Unknown/MayExecute after exactly one first POST");
            Check((await Submit(duplicateRequest)).State == "Unknown" && posts == duplicatePosts + 1, "B original GUID never retries duplicate ACK " + order);
            var duplicateRows = await Sql("SELECT * FROM external_continuations ORDER BY RequestId"); var duplicateSaves = saves.Count;
            receiptVisible = false; Check((await Observe(duplicateRequest.RequestId)) is { State: "Unknown", MayExecute: true }, "B missing independent original proof remains Unknown " + order);
            receiptVisible = true; Check((await Observe(duplicateRequest.RequestId)) is { State: "Sent", ProofSource: "MessageGet" }, "B only independent exact original GET projects Sent " + order);
            receiptVisible = false; Check((await Observe(duplicateRequest.RequestId)) is { State: "Unknown", MayExecute: true }, "B removing independent proof restores Unknown, not last-wins ACK " + order);
            Check(duplicateRows == await Sql("SELECT * FROM external_continuations ORDER BY RequestId") && saves.Count == duplicateSaves && posts == duplicatePosts + 1,
                "B three pure observations never SaveChanges/rewrite journal/repost " + order);
            receiptVisible = true; ackMode = "good";
            await ReleaseUnknown(); // Explicit existing PRIVATE mutating fixture caller records witness only, not a pure GET.
            Check((await Submit(Request())) is { State: "NotSent", Code: "BoundaryAlreadyReserved" } && posts == duplicatePosts + 1, "B changed GUID cannot reuse duplicate-ACK boundary " + order);
            File.AppendAllText(Path.Combine(output, "independent-boundaries.jsonl"), JsonSerializer.Serialize(new { scenario = "duplicate-ack-" + order, passed = true, nativePosts = posts - duplicatePosts, observeSaveChanges = 0 }) + "\n");
        }
        // C: real HTTP chunked/unknown-length bodies, valid request JSON plus whitespace (no field-limit shortcut).
        Boundary(); var streamedRequest = Request(); var streamedJson = JsonSerializer.Serialize(streamedRequest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var oversizedBytes = Encoding.UTF8.GetBytes(streamedJson + new string(' ', 128 * 1024));
        await File.WriteAllBytesAsync(Path.Combine(output, "unknown-length-oversize-input.json"), oversizedBytes, token);
        var streamRows = await Sql("SELECT * FROM external_continuations ORDER BY RequestId"); var streamPosts = posts; var streamSaves = saves.Count;
        using (var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StreamContent(new CountedReadStream(new MemoryStream(oversizedBytes))) })
        {
            message.Headers.Add("X-Owned-Stream-Case", "unknown-length-oversize"); message.Content.Headers.ContentType = new("application/json");
            Check(message.Content.Headers.ContentLength is null, "C oversized nonseekable StreamContent has no computable Content-Length");
            using var response = await client.SendAsync(message, token);
            await File.WriteAllTextAsync(Path.Combine(output, "unknown-length-oversize-response.json"), await response.Content.ReadAsStringAsync(token), token);
            Check(response.StatusCode == HttpStatusCode.RequestEntityTooLarge, "C actual isolated unknown-length valid padded JSON rejected HTTP413");
        }
        await Until(() => streamStats.ContainsKey("unknown-length-oversize"), token);
        var streamedStats = streamStats["unknown-length-oversize"];
        Check(streamedStats.Length is null && streamedStats.Read > 65536 && streamedStats.Read <= 65536 + 4096 && streamedStats.Read < oversizedBytes.Length &&
            streamRows == await Sql("SELECT * FROM external_continuations ORDER BY RequestId") && posts == streamPosts && saves.Count == streamSaves,
            "C unknown-length route finite consumed-byte budget before journal/SaveChanges/native POST");
        File.AppendAllText(Path.Combine(output, "independent-boundaries.jsonl"), JsonSerializer.Serialize(new { scenario = "unknown-length-oversize", passed = true, nativePosts = posts - streamPosts, suppliedBytes = oversizedBytes.Length, consumedBytes = streamedStats.Read }) + "\n");
        Boundary(); var streamedControl = Request(); var controlBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(streamedControl, new JsonSerializerOptions(JsonSerializerDefaults.Web)) + " \n");
        await File.WriteAllBytesAsync(Path.Combine(output, "unknown-length-valid-input.json"), controlBytes, token);
        using (var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StreamContent(new CountedReadStream(new MemoryStream(controlBytes))) })
        {
            message.Headers.Add("X-Owned-Stream-Case", "unknown-length-valid-control"); message.Content.Headers.ContentType = new("application/json");
            using var response = await client.SendAsync(message, token); var text = await response.Content.ReadAsStringAsync(token);
            await File.WriteAllTextAsync(Path.Combine(output, "unknown-length-valid-response.json"), text, token);
            var receipt = JsonSerializer.Deserialize<ExternalContinuationReceipt>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Check(response.StatusCode == HttpStatusCode.OK && receipt is { State: "Sent", MayExecute: true } && posts == streamPosts + 1, "C valid unknown-length inert control reaches one first POST");
        }
        await Until(() => streamStats.ContainsKey("unknown-length-valid-control"), token);
        Check(streamStats["unknown-length-valid-control"].Length is null && streamStats["unknown-length-valid-control"].Read == controlBytes.Length,
            "C valid streamed control measured without Content-Length");
        File.AppendAllText(Path.Combine(output, "independent-boundaries.jsonl"), JsonSerializer.Serialize(new { scenario = "unknown-length-valid-control", passed = true, nativePosts = posts - streamPosts }) + "\n");
        // Actual connection factory changes after preparation. Final facts+POST must remain on A, not rediscover B.
        var pb = WebApplication.CreateBuilder(); pb.WebHost.UseUrls("http://127.0.0.1:0"); pb.Logging.ClearProviders(); await using var poison = pb.Build(); var poisonCalls = 0;
        poison.MapMethods("/{**path}", ["GET", "POST", "PUT", "PATCH", "DELETE"], () => { poisonCalls++; return Results.StatusCode(500); }); await poison.StartAsync(token);
        Boundary(); afterSchema = () => transport.Address = new(poison.Urls.Single()); var flipRequest = Request(); var flipConnects = transport.Connects;
        Check((await Submit(flipRequest)).State == "Sent" && poisonCalls == 0 && transport.Connects == flipConnects + 1, "Factory endpoint flip cannot move final facts or POST away from prepared A");
        transport.Address = new(native.Urls.Single());
        foreach (var scenario in new[] { "wrong-id", "wrong-session", "attachment", "null-files", "status", "duplicate-ack", "oversize-ack", "conflict" })
        {
            Boundary(); var request = Request(); var count = posts; ackMode = scenario;
            rawAck = scenario == "duplicate-ack" ? "{\"data\":{},\"data\":{},\"fixture_marker_not_for_projection_G1\":0}" : scenario == "oversize-ack" ? "{\"data\":\"" + new string('x', 2 * 1024 * 1024) + "\"}" : null;
            var receipt = await Submit(request);
            Check(posts == count + 1 && receipt.MayExecute && receipt.State == (scenario == "conflict" ? "Sent" : "Unknown"), "Post-call " + scenario + " never known NotSent/never resend");
            Check((await Submit(request)).NativeMessageId == receipt.NativeMessageId && posts == count + 1, "Post-call duplicate original no retry " + scenario);
            if (scenario != "conflict")
            {
                receiptVisible = false; Check((await Observe(request.RequestId)) is { State: "Unknown", MayExecute: true }, "Absent original is Unknown, not NotSent");
                try { await service.SendAsync("development-chat", context.ProjectId, alias.LinkId, Guid.NewGuid(), "blocked", token); Check(false, "Expected common alias fence"); }
                catch (InvalidOperationException) { Check(posts == count + 1, "Unresolved conditional blocks old direct Send across alias"); }
                var coordinator = app.Services.GetRequiredService<ICoordinatorChatSessions>();
                try { await coordinator.AttachAsync("development-chat", context.ProjectId, Guid.NewGuid(), root, Guid.NewGuid(), "ses_continuation", new("fixture", "owned role"), token); Check(false, "Expected adoption fence"); }
                catch (InvalidOperationException) { Check(true, "Unresolved conditional blocks coordinator adoption before policy mutation"); }
                receiptVisible = true; Check((await Observe(request.RequestId)) is { State: "Sent", ProofSource: "MessageGet" }, "Exact original GET projects effectiveSent without write");
                await ReleaseUnknown();
                var history = await Sql($"SELECT Phase,AckSource FROM external_continuations WHERE RequestId='{request.RequestId.ToString().ToUpperInvariant()}'");
                Check(history.Contains("Unknown") && history.Contains("MessageGet"), "Mutating caller records separate witness, original Unknown remains");
                Check((await Submit(Request())) is { State: "NotSent", Code: "BoundaryAlreadyReserved" }, "EffectiveSent still reserves original boundary");
            }
            ackMode = "good"; rawAck = null;
        }
        Check((await Observe(Guid.NewGuid())) is { State: "Unknown", MayExecute: true, NativeMessageId: null }, "NoRow never proves NotSent");
        Boundary(); var ackSaveRequest = Request(); var beforeAckSavePosts = posts;
        await Sql("CREATE TRIGGER owned_reject_ack BEFORE UPDATE ON external_continuations WHEN NEW.Phase = 'Sent' BEGIN SELECT RAISE(FAIL,'owned ACK persistence fault'); END;");
        var failedAckSave = await Submit(ackSaveRequest);
        Check(failedAckSave is { State: "Unknown", MayExecute: true } && posts == beforeAckSavePosts + 1, "After ACK/before save fault retains Unknown, never NotSent/repost");
        Check((await Observe(ackSaveRequest.RequestId)).State == "Sent" && (await Submit(ackSaveRequest)).State == "Unknown" && posts == beforeAckSavePosts + 1, "Pure effectiveSent does not rewrite original Unknown or submit again");
        await Sql("DROP TRIGGER owned_reject_ack;"); await ReleaseUnknown();
        using (var bad = await client.PostAsync(path, new StringContent("{\"requestId\":null,\"requestId\":null}", Encoding.UTF8, "application/json"), token)) Check(bad.StatusCode == HttpStatusCode.BadRequest, "Duplicate client JSON rejected before journal/native");
        using (var aliasCase = await client.PostAsync(path, new StringContent("{\"text\":\"one\",\"Text\":\"two\"}", Encoding.UTF8, "application/json"), token)) Check(aliasCase.StatusCode == HttpStatusCode.BadRequest, "Case-alias duplicate is not silently bound by legacy case-insensitive JSON options");
        using (var attestation = await client.PostAsync(path, new StringContent("{\"ready\":true}", Encoding.UTF8, "application/json"), token)) Check(attestation.StatusCode == HttpStatusCode.BadRequest, "Unknown caller attestation fields rejected");
        using (var large = await client.PostAsync(path, new StringContent(new string('x', 65537), Encoding.UTF8, "application/json"), token)) Check(large.StatusCode == HttpStatusCode.RequestEntityTooLarge, "Per-route64KiB body bound before binding");
        using (var wrongLink = await client.GetAsync(path.Replace(link.LinkId.ToString(), alias.LinkId.ToString()) + "/" + good.RequestId, token))
        { var value = await wrongLink.Content.ReadFromJsonAsync<ExternalContinuationReceipt>(token); Check(value is { State: "Unknown", NativeMessageId: null }, "Foreign alias cannot leak original receipt tuple"); }
        var clientRowCount = await Sql("SELECT count(*) FROM external_continuations"); var clientPostCount = posts;
        using (var invalid = await client.PostAsJsonAsync(path, Request() with { Text = new string('x', 8001) }, token)) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Client typed field validation remains4xx");
        using (var collision = await client.PostAsJsonAsync(path, Request() with { RequestId = Guid.Parse("33333333-3333-3333-3333-333333333333") }, token)) Check(collision.StatusCode == HttpStatusCode.Conflict, "Legacy GUID cannot be rebound as conditional request");
        Check(clientRowCount == await Sql("SELECT count(*) FROM external_continuations") && posts == clientPostCount, "Bad client arguments/collision create no journal row or native call");
        context.Enabled = false;
        using (var denied = await client.PostAsJsonAsync(path, Request(), token))
        {
            await File.WriteAllTextAsync(Path.Combine(output, "client-disabled-body.json"), await denied.Content.ReadAsStringAsync(token), token);
            Check(denied.StatusCode == HttpStatusCode.Forbidden && posts == clientPostCount && clientRowCount == await Sql("SELECT count(*) FROM external_continuations"), "Actual host disabled-project guard remains403 before journal/native");
        }
        try { await service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, Request(), token); Check(false, "Expected direct context rejection"); }
        catch (InvalidOperationException) { Check(clientRowCount == await Sql("SELECT count(*) FROM external_continuations") && posts == clientPostCount, "Direct SDK context error is not native Unknown and has no journal/native side effect"); }
        context.Enabled = true;
        Boundary(); var pair = new[] { Request(), Request() }; var postStart = posts;
        var simultaneous = await Task.WhenAll(pair.Select(r => service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, r, token)));
        Check(posts == postStart + 1 && simultaneous.Count(r => r.State == "Sent") == 1 && simultaneous.Count(r => r.State == "NotSent") == 1, "Concurrent separate GUIDs same boundary at most1POST");
        // Ordinary owner-created ACK history, not injected witnesses: resolved rows do not consume unresolved budget.
        var historyPosts = posts; var historyConnects = transport.Connects;
        for (var n = 0; n < 12; n++)
        {
            Boundary(); var healthy = await Submit(Request()); var historySaves = saves.Count;
            var observed = await Observe(healthy.RequestId);
            Check(healthy is { State: "Sent", ProofSource: "PromptAck" } && observed == healthy && saves.Count == historySaves,
                "Healthy durable witness receipt consistency and pure GET across paged valid history " + n);
        }
        Check(posts == historyPosts + 12 && transport.Connects == historyConnects + 12,
            "More than one page/eight legitimate ACKs allow new first submissions without historical proof I/O");
        await File.WriteAllTextAsync(Path.Combine(output, "correction-valid-history.json"), JsonSerializer.Serialize(new {
            legitimatelyCreated = 12, nativePosts = posts - historyPosts, preparedConnections = transport.Connects - historyConnects,
            retainedSessionHistory = await Sql("SELECT count(*) FROM external_continuations WHERE SessionId='ses_continuation' AND Phase <> 'NotSent'"),
            pureReceiptConsistency = true, forgedWitnesses = false }), token);
        // Recorded is not a restartable instruction. Independent owner instance sees durable original only.
        Boundary(); var prepareEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var prepareRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.ContinuationPrepare = async (id, ct) => { prepareEntered.TrySetResult(); await prepareRelease.Task; return await adapter.PrepareContinuationAsync(id, ct); };
        var recordedRequest = Request(); var recordedCall = service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, recordedRequest, token);
        await prepareEntered.Task.WaitAsync(token); Check((await Observe(recordedRequest.RequestId)) is { State: "Recorded", MayExecute: true }, "Recorded may future execute, never aged/promoted by GET");
        await using (var restarted = new ServiceCollection().AddSessionManagement(dbPath).AddSingleton(app.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>())
            .AddSingleton<IExternalSessionBackend>(backend).AddSingleton<IUserChatContext>(context).AddSingleton<IPluginProjectContext>(context).BuildServiceProvider())
        {
            var duplicate = await restarted.GetRequiredService<IExternalChatSessions>().SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, recordedRequest, token);
            Check(duplicate is { State: "Recorded", MayExecute: true } && !recordedCall.IsCompleted, "Restarted owner never auto-drives recorded original");
        }
        var queued = new List<Task<ExternalContinuationReceipt>>(); using var queueCancel = new CancellationTokenSource();
        for (var n = 0; n < 16; n++) queued.Add(service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, Request(), n == 15 ? queueCancel.Token : token));
        Check((await service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, Request(), token)).Code == "CommandQueueFull", "Command admission finite1active/16queued explicit overflow");
        queueCancel.Cancel(); try { await queued[15]; Check(false, "Expected queued cancellation"); } catch (OperationCanceledException) { Check(true, "Queued command cancellation executes no pipeline"); }
        prepareRelease.SetResult(); await recordedCall; await Task.WhenAll(queued.Take(15));
        backend.ContinuationPrepare = async (id, ct) => { var plan = await adapter.PrepareContinuationAsync(id, ct); return wrap?.Invoke(plan) ?? plan; };
        Boundary(); var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var readRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var activeReads = 0;
        var readLimiter = (System.Threading.RateLimiting.ConcurrencyLimiter)service.GetType().GetField("reads", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(service)!;
        var preparationEntries = 0; long? preparationFreePermits = null;
        backend.ContinuationPrepare = async (id, ct) => { preparationFreePermits = readLimiter.GetStatistics()!.CurrentAvailablePermits; Interlocked.Increment(ref preparationEntries); return await adapter.PrepareContinuationAsync(id, ct); };
        backend.WorkTurnRead = async ct => { if (Interlocked.Increment(ref activeReads) == 2) readEntered.TrySetResult(); await readRelease.Task; Interlocked.Decrement(ref activeReads); var empty = new ExternalPendingSource("Observed", false, DateTimeOffset.UtcNow, "Observed"); return new(new(empty, empty, empty), ExternalTerminalBoundary.Unknown("OwnedHeldRead")); };
        var firstReads = new[] { service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token), service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token) };
        await readEntered.Task.WaitAsync(token);
        var schedulingConnects = transport.Connects;
        var waitingCommand = service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, Request(), token);
        await Until(() => readLimiter.GetStatistics()!.CurrentQueuedCount == 1, token);
        Check(preparationEntries == 0 && transport.Connects == schedulingConnects && activeReads == 2,
            "Preparation/schema I/O waits behind two held shared read permits");
        var queuedReads = Enumerable.Range(0, 15).Select(_ => service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token)).ToArray();
        Check((await service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token)).Pending.Code == "ReadQueueFull", "G1 command read shares existing global2active/16queued WorkTurn budget");
        readRelease.SetResult(); await Task.WhenAll(firstReads.Concat(queuedReads)); Check((await waitingCommand).State == "Sent" && activeReads == 0, "Command→read ordering drains mixed work without recursive lease/deadlock"); backend.WorkTurnRead = null;
        Check(preparationEntries == 1 && preparationFreePermits is >= 0 and < 2 && transport.Connects == schedulingConnects + 1 && readLimiter.GetStatistics()!.CurrentAvailablePermits == 2,
            "Preparation uses held shared permit, one connection, and releases original2/16 budget after drain");
        await File.WriteAllTextAsync(Path.Combine(output, "correction-preparation-budget.json"), JsonSerializer.Serialize(new {
            activeLimit = 2, queueLimit = 16, preparationEntries, preparationFreePermits, preparedConnections = transport.Connects - schedulingConnects,
            freePermitsAfterDrain = readLimiter.GetStatistics()!.CurrentAvailablePermits }), token);
        backend.ContinuationPrepare = async (id, ct) => { var plan = await adapter.PrepareContinuationAsync(id, ct); return wrap?.Invoke(plan) ?? plan; };
        Boundary(); wrap = p => new StalledPlan(p); var expiredPosts = posts; var watch = System.Diagnostics.Stopwatch.StartNew();
        var expired = await service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, Request(), token); wrap = null;
        Check(expired is { State: "NotSent", MayExecute: false } && posts == expiredPosts && watch.Elapsed >= TimeSpan.FromSeconds(23) && watch.Elapsed < TimeSpan.FromSeconds(40), "Original25s deadline cancels pre-submit I/O with definitive0POST/drained NotSent");
        // Fault after actual provider acceptance, before owner's ACK save: pure observe sees Submitting, no repost; actual task/leases drain.
        Boundary(); var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        var manifestPath = Path.Combine(Path.GetFullPath(packages), "development-chat", "plugin.json"); var initial = await File.ReadAllTextAsync(manifestPath, token);
        var version = JsonNode.Parse(initial)!["version"]!.GetValue<string>(); var initialNumber = Version.Parse(version);
        wrap = p => new HeldPlan(p, held, release); var heldRequest = Request();
        using (var aborted = new CancellationTokenSource())
        {
            var heldCall = client.PostAsJsonAsync(path, heldRequest, aborted.Token);
            await held.Task.WaitAsync(token); Check((await Observe(heldRequest.RequestId)).State == "Sent", "Pure receipt sees exact original while tracked handler still draining");
            aborted.Cancel(); try { using var ignored = await heldCall; Check(false, "Expected HTTP disconnect"); } catch (OperationCanceledException) { Check(true, "Owned HTTP disconnect after native acceptance"); }
            var published = false;
            try { await runtime.ReloadAsync("development-chat", version, _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(200), token); Check(false, "Expected held generation drain timeout"); }
            catch (OperationCanceledException) { Check(!published, "Cancelled conditional HTTP retains private generation until actual I/O cleanup"); }
            finally { release.TrySetResult(); }
            while (!(await Sql($"SELECT Phase FROM external_continuations WHERE RequestId='{heldRequest.RequestId.ToString().ToUpperInvariant()}'")).Contains("Sent")) await Task.Delay(10, token);
        }
        wrap = null;
        // Actual private-generation reload/collection exercises new method JSON/forwarding, not a simulated counter.
        for (var cycle = 1; cycle <= 6; cycle++)
        {
            var nextVersion = $"{initialNumber.Major}.{initialNumber.Minor}.{initialNumber.Build + cycle}";
            var result = await runtime.ReloadAsync("development-chat", version, async ct => { var next = JsonNode.Parse(initial)!; next["version"] = nextVersion; await File.WriteAllTextAsync(manifestPath, next.ToJsonString(), ct); }, TimeSpan.FromSeconds(15), token);
            Check(result.State == "Running" && result.RetiredGenerations == cycle && (await Observe(goodRequest.RequestId)).State == "Sent", "Actual continuation DTO/bridge private collection " + cycle); version = nextVersion;
        }
        // A link may disappear AFTER Recorded; definitive no-POST cleanup still closes the original row NotSent.
        Boundary(); var missingLinkRequest = Request(); var missingLinkPosts = posts;
        context.AfterIdle = () => Sql($"DELETE FROM external_chat_links WHERE Id='{link.LinkId.ToString().ToUpperInvariant()}'").GetAwaiter().GetResult();
        Check((await Submit(missingLinkRequest)) is { State: "NotSent", MayExecute: false } && posts == missingLinkPosts, "Late link loss after Recorded is drained NotSent/0POST, not a forever Recorded fence");
        Check((await Sql($"SELECT Phase FROM external_continuations WHERE RequestId='{missingLinkRequest.RequestId.ToString().ToUpperInvariant()}'")).Contains("NotSent"), "Late address loss terminal result durably retained");
        link = await service.AttachAsync("development-chat", context.ProjectId, root, "ses_continuation", token);
        path = $"/api/plugins/development-chat/projects/{context.ProjectId}/external/links/{link.LinkId}/continuations";
        // Dedicated private session budget fixture, never a real/global Unknown receipt and never cleaned/replayed.
        var budgetLink = Guid.NewGuid(); var stamp = DateTimeOffset.UtcNow.ToString("o");
        await Sql($"INSERT INTO external_chat_links (Id,Consumer,ProjectId,Directory,DirectoryKey,SessionId) VALUES ('{budgetLink.ToString().ToUpperInvariant()}','development-chat','{context.ProjectId.ToString().ToUpperInvariant()}','{root}','{root.ToUpperInvariant()}','ses_budget_fixture');");
        for (var n = 0; n < 9; n++)
        {
            var id = Guid.NewGuid();
            await Sql($"INSERT INTO external_continuations (RequestId,Consumer,ProjectId,LinkId,SessionId,Directory,ExpectedIdleId,ExpectedAssistantId,Text,NativeMessageId,Version,Fingerprint,Phase,Code,CreatedAt,UpdatedAt) VALUES ('{id.ToString().ToUpperInvariant()}','development-chat','{context.ProjectId.ToString().ToUpperInvariant()}','{budgetLink.ToString().ToUpperInvariant()}','ses_budget_fixture','{root}','msg_idle_budget{n}','msg_assistant_budget{n}','owned-budget','msg_tg_cont_{id:N}','external-chat-conditional-continuation-v1','{new string('0',64)}','Recorded','Recorded','{stamp}','{stamp}');");
        }
        var budgetReads = backend.Reads; var budgetPosts = posts;
        try { await service.SendAsync("development-chat", context.ProjectId, budgetLink, Guid.NewGuid(), "must block entire tail", token); Check(false, "Expected explicit budget fence"); }
        catch (InvalidOperationException error) { Check(error.Message.Contains("Слишком много") && backend.Reads == budgetReads && posts == budgetPosts, "Take9/limit8 overflow explicitly fails closed before any proof, no skipped tail"); }
        var targetRowsBefore = await Sql("SELECT * FROM external_continuations ORDER BY RequestId"); var targetConnects = transport.Connects;
        try { await app.Services.GetRequiredService<ICoordinatorChatSessions>().AttachAsync("development-chat", context.ProjectId, Guid.NewGuid(), root, Guid.NewGuid(), "ses_budget_fixture", new("fixture", "owned role"), token); Check(false, "Expected unowned target rejection before witness lookup"); }
        catch (KeyNotFoundException) { Check(transport.Connects == targetConnects && targetRowsBefore == await Sql("SELECT * FROM external_continuations ORDER BY RequestId"), "Adoption validates target before conditional cross-link witness lookup/persistence"); }
        Boundary(); var drainEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var drainRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wrap = p => new HeldPlan(p, drainEntered, drainRelease); var draining = service.SubmitContinuationAsync("development-chat", context.ProjectId, link.LinkId, Request(), token); await drainEntered.Task.WaitAsync(token);
        var drain = ((IAsyncDisposable)service).DisposeAsync().AsTask(); Check(!drain.IsCompleted && !draining.IsCompleted, "Owner shutdown holds command/read/plan until actual delayed cleanup");
        drainRelease.SetResult(); var drained = await draining; await drain; Check(drained.MayExecute, "Shutdown after POST never reports NotSent");
        Check(forbiddenMutations == 0 && inbox.Choices.Count == 0 && transport.UnsafeCalls == 0, "No policy/service/session/AInbox mutation or unsafe native fallback");
        await app.StopAsync(token); await native.StopAsync(token);
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, assertions, nativeFirstPosts = posts, forbiddenMutations, upgradedPreviousSchema = true, actualIsolatedHttp = true, sourceProfile = observed227 ? "observed2.2.7" : "public", installed = false }), token);
        await File.WriteAllTextAsync(Path.Combine(output, "lifecycle-result.json"), JsonSerializer.Serialize(new { passed = true, retiredGenerations = 6, actualCatalog = true, cancelledCallHeldLease = true, actualOwnerDrain = true, installed = false, nativeJobsVerified = false }), token);
        Console.WriteLine($"PASS conditional continuation: {assertions} assertions; {output}");
    }
    private static JsonObject WithText(this JsonObject value, string id, string text) { value["id"] = id; value["text"] = text; return value; }
    private static JsonObject GoodPrefix() => JsonNode.Parse("""{"data":[{"id":"msg_idle","time":{"created":3},"type":"idle","outcome":"succeeded"},{"id":"msg_assistant","time":{"created":1,"completed":2},"type":"assistant","agent":"fixture","model":{"id":"chat","providerID":"fixture"},"finish":"stop","content":[{"type":"text","text":"private"}]}],"cursor":{"previous":null,"next":null}}""")!.AsObject();
    private static async Task Until(Func<bool> ready, CancellationToken token) { while (!ready()) await Task.Delay(10, token); }
    private sealed class OwnedTransport : ISessionTransport
    {
        internal string Version = "2.fixture";
        internal Uri Address = new("http://127.0.0.1:1"); internal int Connects, UnsafeCalls;
        public string RegistrationPath { get { UnsafeCalls++; throw new Exception("No registered service access"); } }
        public Uri RegisteredAddress() => throw new Exception("No shared registration access");
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) { Connects++; return Task.FromResult<INativeSessionConnection>(new Connection(Address, Version)); }
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token) { UnsafeCalls++; throw new Exception("No registered chat/service start"); }
        public HttpMessageHandler CreateProtocolHandler() { UnsafeCalls++; throw new Exception("No protocol/service lifecycle"); }
    }
    private sealed class LostResponseHandler(Func<HttpResponseMessage, Task> completed) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var response = await base.SendAsync(request, token);
            await completed(response);
            throw new HttpRequestException("Owned response lost after completed core handler");
        }
    }
    private sealed class CountedReadStream(Stream inner, bool leaveOpen = false) : Stream
    {
        internal long BytesRead;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); BytesRead += n; return n; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) { var n = await inner.ReadAsync(buffer, token); BytesRead += n; return n; }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) { var n = await inner.ReadAsync(buffer.AsMemory(offset, count), token); BytesRead += n; return n; }
        protected override void Dispose(bool disposing) { if (disposing && !leaveOpen) inner.Dispose(); base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    private sealed class SaveChangesCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> subscriptions = [];
        private readonly IDisposable all;
        private int count;
        internal int Count => Volatile.Read(ref count);
        internal SaveChangesCounter() { all = DiagnosticListener.AllListeners.Subscribe(this); }
        public void OnNext(DiagnosticListener listener) { if (listener.Name == "Microsoft.EntityFrameworkCore") subscriptions.Add(listener.Subscribe(this)); }
        public void OnNext(KeyValuePair<string, object?> message) { if (message.Key == "Microsoft.EntityFrameworkCore.Update.SaveChangesStarting") Interlocked.Increment(ref count); }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() { all.Dispose(); foreach (var item in subscriptions) item.Dispose(); }
    }
    private sealed class Connection(Uri address, string version) : INativeSessionConnection
    { public HttpClient Client { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }) { BaseAddress = address }; public string Version => version; public int ProcessId => Environment.ProcessId; public void Dispose() => Client.Dispose(); }
    private sealed class SafeBackend : ISessionBackend
    {
        public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token) => throw new Exception("No native session create/service start");
        public Task<JsonObject?> ReadAsync(string id, CancellationToken token) => throw new Exception("Unexpected adoption native read; no real service fallback");
        public Task<JsonObject?> ReadMessagesAsync(string id, int limit, string? cursor, CancellationToken token) => throw new Exception("No real native history");
    }
    private sealed class HeldPlan(IExternalContinuationPlan inner, TaskCompletionSource entered, TaskCompletionSource release) : IExternalContinuationPlan
    {
        public Task<JsonObject?> IdentityAsync(CancellationToken t) => inner.IdentityAsync(t);
        public Task<ExternalSessionWorkTurnSources> WorkTurnAsync(CancellationToken t) => inner.WorkTurnAsync(t);
        public Task<ExternalContinuationWitness?> ObserveAsync(string id, string text, CancellationToken t) => inner.ObserveAsync(id, text, t);
        public async Task<ExternalContinuationWitness?> SubmitAsync(string id, string text, CancellationToken t) { var result = await inner.SubmitAsync(id, text, t); entered.TrySetResult(); await release.Task; return result; }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
    private sealed class StalledPlan(IExternalContinuationPlan inner) : IExternalContinuationPlan
    {
        public Task<JsonObject?> IdentityAsync(CancellationToken t) => inner.IdentityAsync(t);
        public async Task<ExternalSessionWorkTurnSources> WorkTurnAsync(CancellationToken t) { await Task.Delay(Timeout.Infinite, t); throw new Exception("Unreachable"); }
        public Task<ExternalContinuationWitness?> ObserveAsync(string id, string text, CancellationToken t) => inner.ObserveAsync(id, text, t);
        public Task<ExternalContinuationWitness?> SubmitAsync(string id, string text, CancellationToken t) => throw new Exception("Stalled read must never POST");
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
    private sealed class OldProvider : IExternalSessionBackend
    {
        public int Calls;
        private Exception Denied() { Calls++; return new Exception("No legacy fallback"); }
        public Task<JsonObject?> ReadAsync(string id, CancellationToken t) => throw Denied();
        public Task<JsonObject> MessagesAsync(string id, string? cursor, CancellationToken t) => throw Denied();
        public Task<bool> AdmittedAsync(string id, string message, string text, CancellationToken t) => throw Denied();
        public Task SendAsync(string id, string message, string text, CancellationToken t) => throw Denied();
    }
    private sealed class OldHost : IExternalChatSessions
    {
        public int Calls;
        private Exception Denied() { Calls++; return new Exception("No old-host fallback"); }
        public Task<ExternalChatPreview> PreviewAsync(string c, Guid p, string d, string s, CancellationToken t) => throw Denied();
        public Task<ExternalChatLink> AttachAsync(string c, Guid p, string d, string s, CancellationToken t) => throw Denied();
        public Task<ExternalChatLink> ReadAsync(string c, Guid p, Guid l, CancellationToken t) => throw Denied();
        public Task<ExternalChatMessages> MessagesAsync(string c, Guid p, Guid l, string? cursor, CancellationToken t) => throw Denied();
        public Task<ExternalChatSend> SendAsync(string c, Guid p, Guid l, Guid r, string text, CancellationToken t) => throw Denied();
        public Task<ExternalChatSend?> CheckAsync(string c, Guid p, Guid l, Guid r, CancellationToken t) => throw Denied();
        public Task<ExternalChatSend> DecideAsync(string c, Guid p, Guid l, Guid r, long id, string option, CancellationToken t) => throw Denied();
        public Task<IReadOnlyList<InboxNativePermission>> PermissionsAsync(string c, Guid p, Guid l, CancellationToken t) => throw Denied();
        public Task<InboxNativePermission> ReplyPermissionAsync(string c, Guid p, Guid l, long id, string decision, CancellationToken t) => throw Denied();
    }
}
