using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        var cleanIdentity = identity.DeepClone().AsObject(); var nativeSession = "ses_queued";
        var fixture = Environment.GetEnvironmentVariable("CONTINUATION_OPENAPI_FIXTURE") ?? throw new Exception("Pinned owned public fixture required");
        var bytes = await File.ReadAllBytesAsync(fixture, token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "458DA206A07101287C03E91483975BE77EC89A9E9F94634D89A7921EED5D1C04") throw new Exception("Public fixture changed");
        var schema = JsonNode.Parse(bytes)!.AsObject(); await Compatibility227Checks.ApplyObserved(schema, token);
        var prefix = JsonNode.Parse("""{"data":[{"id":"msg_idle","time":{"created":3},"type":"idle","outcome":"succeeded"},{"id":"msg_assistant","time":{"created":1,"completed":2},"type":"assistant","agent":"fixture","model":{"id":"chat","providerID":"fixture"},"finish":"stop","content":[{"type":"text","text":"owned"}]}],"cursor":{"previous":null,"next":null}}""")!;
        var inputs = new JsonArray(); var forms = new JsonArray(); var permissions = new JsonArray();
        var patches = 0; var forbidden = 0; var count = 0; var serial = 0; var loseAck = false; var delayPatch = false;
        string? loseDelivery = null; Action? afterQueue = null; var deliveries = new List<string>();
        var delayedRead = false; var diagnosticLogs = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var nativeBuilder = WebApplication.CreateBuilder(); nativeBuilder.WebHost.UseUrls("http://127.0.0.1:0"); nativeBuilder.Logging.ClearProviders();
        await using var native = nativeBuilder.Build();
        native.MapGet("/openapi.json", () => Results.Json(schema));
        native.MapGet("/api/session/{sid}", () => Results.Json(new JsonObject { ["data"] = identity.DeepClone() }));
        native.MapGet("/api/session/{sid}/message", () => Results.Json(prefix));
        native.MapGet("/api/session/{sid}/{suffix}", async (string suffix) =>
        {
            if (delayedRead && suffix == "inbox") await Task.Delay(2600, token);
            return Results.Json(new JsonObject { ["data"] = (suffix switch { "inbox" => inputs, "form" => forms, "permission" => permissions, _ => throw new Exception("Unexpected read") }).DeepClone() });
        });
        native.MapMethods("/api/session/{sid}/inbox/{id}", ["PATCH"], async (string sid, string id, HttpContext http) =>
        {
            patches++;
            var data = await http.Request.ReadFromJsonAsync<JsonObject>(token);
            var delivery = data?["delivery"]?.GetValue<string>();
            if (sid != nativeSession || data?.Count != 1 || delivery is not ("queue" or "steer") || inputs.Count != 1 || inputs[0]!["id"]!.GetValue<string>() != id) throw new Exception("Wrong ORIGINAL input wake");
            deliveries.Add(delivery);
            // Independent oracle from native projector: changing to the SAME delivery is a conflict,
            // and must NOT be modeled as a successful wake.
            if (inputs[0]!["delivery"]!.GetValue<string>() == delivery) return Results.Conflict();
            if (delayPatch) await Task.Delay(150, token);
            inputs[0]!["delivery"] = delivery;
            if (delivery == "queue") afterQueue?.Invoke();
            return loseAck || delivery == loseDelivery ? Results.StatusCode(503) : Results.NoContent();
        });
        native.MapMethods("/{**path}", ["POST", "PUT", "PATCH", "DELETE"], () => { forbidden++; return Results.StatusCode(500); });
        await native.StartAsync(token);
        var adapter = new ExternalSessionBackend(new Transport(new(native.Urls.Single())));
        backend.QueuedPrepare = adapter.PrepareQueuedInputAsync;
        var inbox = new InboxFixture(); var dbPath = Path.Combine(output, "sessions.db");
        WebApplication Build()
        {
            var b = WebApplication.CreateBuilder(); b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders();
            b.Logging.AddProvider(new DiagnosticCapture(diagnosticLogs));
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
            inputs.Add(new JsonObject { ["id"] = id, ["sessionID"] = nativeSession, ["time"] = new JsonObject { ["created"] = 4 }, ["type"] = kind,
                ["payload"] = kind is "synthetic" or "user" ? new JsonObject { ["text"] = "Original tool completion, never a new prompt " + new string('x', 1100) } : new JsonObject(), ["delivery"] = delivery });
            return id;
        }
        async Task<string> Sql(string sql)
        {
            await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()); await db.OpenAsync(token);
            await using var command = db.CreateCommand(); command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync(token); var rows = new List<string>();
            while (await reader.ReadAsync(token)) rows.Add(JsonSerializer.Serialize(Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue).ToArray()));
            return string.Join("\n", rows);
        }
        var app = Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var dbType = typeof(SessionManagementModule).Assembly.GetType("SessionManagement.Persistence.SessionDbContext")!;
            var db = (DbContext)scope.ServiceProvider.GetRequiredService(dbType);
            await db.GetService<IMigrator>().MigrateAsync("20261224160000_AddExternalInputWakes", token);
        }
        await Sql("""
            INSERT INTO external_input_wakes (SessionId,InputId,Consumer,ProjectId,LinkId,Directory,Revision,Fingerprint,Phase,Code,CreatedAt,UpdatedAt)
            VALUES ('ses_old_private','msg_old_private','fixture','11111111-1111-1111-1111-111111111111','22222222-2222-2222-2222-222222222222','private','original-revision','original-fingerprint','Unknown','NativeAcceptanceUnknown','2026-01-01 00:00:00+00:00','2026-01-01 00:00:01+00:00');
            """);
        var legacyJournal = await Sql("SELECT * FROM external_input_wakes WHERE SessionId='ses_old_private'");
        await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
        Check(legacyJournal == await Sql("SELECT * FROM external_input_wakes WHERE SessionId='ses_old_private'"), "Actual migration preserves every column of existing original Unknown receipt");
        Check((await Sql("SELECT name FROM sqlite_master WHERE type='table' AND name='external_input_wake_steps'")).Contains("external_input_wake_steps"), "Upgrade adds separate steps, never rewrites original journal");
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
            await using var command = db.CreateCommand(); command.CommandText = "SELECT * FROM external_input_wakes ORDER BY InputId; SELECT * FROM external_input_wake_steps ORDER BY InputId, Step; SELECT * FROM external_input_wake_retries ORDER BY InputId; SELECT * FROM external_input_wake_retry_steps ORDER BY InputId, Step";
            await using var reader = await command.ExecuteReaderAsync(token); var rows = new List<string>();
            do { while (await reader.ReadAsync(token)) rows.Add(JsonSerializer.Serialize(Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue).ToArray())); } while (await reader.NextResultAsync(token));
            return string.Join("\n", rows);
        }
        async Task NewTarget()
        {
            nativeSession = "ses_rearm_" + ++serial; identity.Clear();
            foreach (var pair in cleanIdentity) identity[pair.Key] = pair.Value?.DeepClone(); identity["id"] = nativeSession;
            backend.Sessions[nativeSession] = identity.DeepClone().AsObject();
            forms.Clear(); permissions.Clear(); context.Enabled = true; context.Idle = true; context.AfterIdle = null; afterQueue = null; loseDelivery = null;
            link = await service.AttachAsync("development-chat", context.ProjectId, root, nativeSession, token);
            alias = await service.AttachAsync("development-chat", context.ProjectId, other, nativeSession, token);
            route = $"/api/plugins/development-chat/projects/{context.ProjectId}/external/links/{link.LinkId}/queued-inputs";
        }
        async Task<string> Steps(string input)
        {
            await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()); await db.OpenAsync(token);
            await using var command = db.CreateCommand(); command.CommandText = "SELECT Step, Delivery, Phase FROM external_input_wake_steps WHERE InputId=$id ORDER BY Step"; command.Parameters.AddWithValue("$id", input);
            await using var reader = await command.ExecuteReaderAsync(token); var rows = new List<string>();
            while (await reader.ReadAsync(token)) rows.Add($"{reader.GetInt32(0)}:{reader.GetString(1)}:{reader.GetString(2)}");
            return string.Join(",", rows);
        }
        async Task<ExternalInputWakeRetryCheck> RetryCheck(string input) =>
            (await client.GetFromJsonAsync<ExternalInputWakeRetryCheck>(route + "/" + input + "/wake/retry-check", token))!;
        async Task<ExternalInputWakeRetry> Retry(string input, ExternalInputWakeRetryCheck preparation, string approval = "Explicit private fixture approval for one child")
        {
            using var response = await client.PostAsJsonAsync(route + "/" + input + "/wake/retry", new ExternalInputWakeRetryRequest(preparation.ExpectedOriginal, preparation.ExpectedRevision, approval), token);
            var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, "Actual addressed retry HTTP200: " + text);
            return JsonSerializer.Deserialize<ExternalInputWakeRetry>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
        var savedRetryRoutes = new List<(string Route, ExternalInputWakeRetryCheck Preparation, string ExpectedState)>();
        try
        {
            var id = Seed(); var view = await Read();
            Check(view.Contract == "external-chat-queued-input-v1" && view.Items.Count == 1 && view.Items[0] is { Kind: "synthetic", PreviewTruncated: true, Preview.Length: 1000 } && patches == 0, "Bounded actual synthetic inspection without writes");
            var beforeDiagnostic = await Journal(); delayedRead = true;
            var delayed = await Read(); delayedRead = false;
            Check(delayed.Revision == view.Revision && patches == 0 && beforeDiagnostic == await Journal(), "Slow preflight diagnosis reads unchanged original snapshot without journal/mutation");
            Check(diagnosticLogs.Any(log => log.Contains("ObservationExpired", StringComparison.Ordinal)) && diagnosticLogs.All(log => !log.Contains("Original tool completion", StringComparison.Ordinal)), "Read-only elapsed-window diagnosis logs stable reason, never input payload");
            context.Idle = false; var busyRead = await Read(); context.Idle = true;
            Check(busyRead.Revision == view.Revision && diagnosticLogs.Any(log => log.Contains("WorkflowNotIdle", StringComparison.Ordinal)) && patches == 0 && beforeDiagnostic == await Journal(), "Busy-workflow diagnosis keeps inspection available and original journal unchanged");
            var before = inputs.ToJsonString(); delayPatch = true;
            var both = await Task.WhenAll(Wake(id, view.Revision), Wake(id, view.Revision)); delayPatch = false;
            Check(both.All(r => r.State == "Accepted") && patches == 1 && backend.Sends == 0 && forbidden == 0 && inputs[0]!["payload"]!.ToJsonString() == JsonNode.Parse(before)![0]!["payload"]!.ToJsonString(), "Concurrent original wake emits exactly one PATCH, no prompt/body change");
            var originalJournal = await Journal();
            var receipt = await client.GetFromJsonAsync<ExternalInputWake>(route + "/" + id + "/wake", token);
            Check(receipt!.State == "Accepted" && originalJournal == await Journal() && patches == 1 && inbox.Choices.Count == 0, "Original status GET is pure/no AInbox");
            using (var changed = await client.PostAsJsonAsync(route + "/" + id + "/wake", new ExternalInputWakeRequest(new string('0', 64)), token)) Check(changed.StatusCode == HttpStatusCode.Conflict && patches == 1, "Changed revision cannot replace original wake");
            using (var aliased = await client.PostAsJsonAsync(route.Replace(link.LinkId.ToString(), alias.LinkId.ToString()) + "/" + id + "/wake", new ExternalInputWakeRequest(view.Revision), token)) Check(aliased.StatusCode == HttpStatusCode.Conflict && patches == 1, "Alias cannot create another wake of original input");
            foreach (var scenario in new[] { "stale", "multiple", "question", "permission", "running", "payload", "compaction", "busy-worktree" })
            {
                id = Seed(scenario == "compaction" ? "compaction" : "user"); view = await Read();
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
            // Existing steer requires TWO actual opposite-mode changes. The same-delivery route above
            // would reject a superficial guard relaxation. Preserve the full original input, not just preview.
            id = Seed(delivery: "steer"); view = await Read(); before = inputs.ToJsonString(); var priorPatches = patches; var priorDeliveries = deliveries.Count;
            delayPatch = true; both = await Task.WhenAll(Wake(id, view.Revision), Wake(id, view.Revision)); delayPatch = false;
            Check(both.All(r => r is { State: "Accepted", Code: "NativeRearmed204Accepted" }) && patches == priorPatches + 2 &&
                deliveries.Skip(priorDeliveries).SequenceEqual(new[] { "queue", "steer" }) && before == inputs.ToJsonString(), "Concurrent already-steer wake: two opposite PATCHes, same full original input");
            Check(await Steps(id) == "0:queue:Accepted,1:steer:Accepted", "Each accepted rearm step has a durable original-address receipt");
            foreach (var modification in new[] { "Phase='Unknown'", "Delivery='steer'", "Revision='replacement'", "Fingerprint='replacement'" })
            {
                var rejected = false;
                try { await Sql($"UPDATE external_input_wake_steps SET {modification} WHERE InputId='{id}' AND Step=0"); } catch (SqliteException) { rejected = true; }
                Check(rejected && await Steps(id) == "0:queue:Accepted,1:steer:Accepted", "SQLite enforces immutable original accepted step: " + modification);
            }
            var successfulRearmRoute = route + "/" + id + "/wake";
            // ONE explicitly authorized child of a known NotSent, not replacement of the old row.
            await NewTarget(); id = Seed(delivery: "steer"); view = await Read(); context.Idle = false;
            Check((await Wake(id, view.Revision)) is { State: "NotSent", Code: "WorkflowNotIdle" }, "Original NotSent retains safe specific workflow refusal code");
            context.Idle = true;
            var originalBytes = await Sql($"SELECT * FROM external_input_wakes WHERE InputId='{id}'");
            var originalReceipt = await client.GetStringAsync(route + "/" + id + "/wake", token);
            var beforeRetryCheck = await Journal(); priorPatches = patches;
            var preparation = await RetryCheck(id);
            Check(preparation is { Ready: true, Code: "PreparedReadOnly", ExpectedOriginal.Length: 64 } && beforeRetryCheck == await Journal() && patches == priorPatches,
                "Retry preparation verifies exact original known NotSent with zero steps, without persistence or mutation");
            var exactInput = inputs[0]!.DeepClone(); inputs[0]!["payload"]!["text"] = "Changed after original refusal";
            Check((await RetryCheck(id)) is { Ready: false, Code: "OriginalInputChangedOrNotClear" } && beforeRetryCheck == await Journal(), "Changed original input cannot be retried under old approval/revision");
            inputs[0] = exactInput.DeepClone(); delayedRead = true;
            Check((await RetryCheck(id)) is { Ready: false, Code: "ObservationExpired" } && beforeRetryCheck == await Journal(), "Expired preparation creates no child intent and preserves five-second window");
            delayedRead = false;
            foreach (var bad in new[]
            {
                new ExternalInputWakeRetryRequest(new string('0',64), preparation.ExpectedRevision, "fixture"),
                new ExternalInputWakeRetryRequest(preparation.ExpectedOriginal, new string('0',64), "fixture"),
                new ExternalInputWakeRetryRequest(preparation.ExpectedOriginal, preparation.ExpectedRevision, "")
            })
            {
                using var rejected = await client.PostAsJsonAsync(route + "/" + id + "/wake/retry", bad, token);
                Check(rejected.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict && patches == priorPatches && beforeRetryCheck == await Journal(), "Bad parent CAS/revision/approval cannot create child");
            }
            foreach (var body in new[]
            {
                "{\"expectedOriginal\":\"" + preparation.ExpectedOriginal + "\",\"expectedRevision\":\"" + preparation.ExpectedRevision + "\",\"approvalReference\":\"fixture\",\"ready\":true}",
                "{\"approvalReference\":\"a\",\"approvalReference\":\"b\"}", new string('x', 3000)
            })
            {
                using var rejected = await client.PostAsync(route + "/" + id + "/wake/retry", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), token);
                Check(rejected.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge && beforeRetryCheck == await Journal(), "Retry strict body rejects Ready/duplicate/oversize input");
            }
            delayPatch = true;
            var children = await Task.WhenAll(Retry(id, preparation), Retry(id, preparation)); delayPatch = false;
            Check(children.All(r => r.Original.State == "NotSent" && r.Attempt is { State: "Accepted", Code: "NativeRearmed204Accepted" }) && patches == priorPatches + 2 &&
                originalBytes == await Sql($"SELECT * FROM external_input_wakes WHERE InputId='{id}'") && originalReceipt == await client.GetStringAsync(route + "/" + id + "/wake", token),
                "Concurrent child retry emits exactly two opposite PATCHes and never alters original NotSent columns/GET");
            Check((await RetryCheck(id)) is { Ready: false, Code: "ChildAlreadyExists" }, "Only one child attempt, even after success");
            var childJournal = await Journal(); priorPatches = patches;
            Check((await Retry(id, preparation)).Attempt.State == "Accepted" && childJournal == await Journal() && patches == priorPatches, "Duplicate child POST is pure receipt replay, not execution");
            using (var changedApproval = await client.PostAsJsonAsync(route + "/" + id + "/wake/retry", new ExternalInputWakeRetryRequest(preparation.ExpectedOriginal, preparation.ExpectedRevision, "Other decision"), token))
                Check(changedApproval.StatusCode == HttpStatusCode.Conflict && childJournal == await Journal(), "Cannot replace immutable child approval to create another attempt");
            savedRetryRoutes.Add((route + "/" + id + "/wake/retry", preparation, "Accepted"));
            foreach (var column in new[] { "ApprovalReference='replacement'", "OriginalFingerprint='replacement'", "Phase='Unknown'" })
            {
                var rejected = false;
                try { await Sql($"UPDATE external_input_wake_retries SET {column} WHERE InputId='{id}'"); } catch (SqliteException) { rejected = true; }
                Check(rejected && childJournal == await Journal(), "SQLite protects child original binding/approval/outcome: " + column);
            }
            // A durable, terminal NotSent STEP is not a submission. Preserve it and the parent,
            // and allow the SAME one explicitly approved child; never reinterpret an uncertain step.
            await NewTarget(); id = Seed(delivery: "steer"); view = await Read(); priorPatches = patches;
            context.AfterIdle = () => context.AfterIdle = () => context.Idle = false;
            Check((await Wake(id, view.Revision)).State == "NotSent" && patches == priorPatches, "Fixture has original NotSent after durable step, before native request");
            context.Idle = true;
            var originalStepBytes = await Sql($"SELECT * FROM external_input_wake_steps WHERE InputId='{id}'");
            originalBytes = await Sql($"SELECT * FROM external_input_wakes WHERE InputId='{id}'");
            preparation = await RetryCheck(id);
            Check(preparation is { Ready: true, Code: "PreparedReadOnly" }, "Integrity-checked original NotSent steps qualify without deletion or outcome rewriting");
            var withUnsubmittedStep = await Retry(id, preparation);
            Check(withUnsubmittedStep.Original.State == "NotSent" && withUnsubmittedStep.Attempt.State == "Accepted" && patches == priorPatches + 2 &&
                originalBytes == await Sql($"SELECT * FROM external_input_wakes WHERE InputId='{id}'") && originalStepBytes == await Sql($"SELECT * FROM external_input_wake_steps WHERE InputId='{id}'"),
                "Child accepts original unsubmitted step scope while preserving every original row/step column");
            savedRetryRoutes.Add((route + "/" + id + "/wake/retry", preparation, "Accepted"));
            foreach (var originalPhase in new[] { "Unknown", "Submitting", "Accepted", "Queued", "CorruptNotSent" })
            {
                await NewTarget(); id = Seed(delivery: "steer"); view = await Read(); context.Idle = false;
                await Wake(id, view.Revision); context.Idle = true; priorPatches = patches;
                var fingerprintJson = await Sql($"SELECT Fingerprint FROM external_input_wakes WHERE InputId='{id}'");
                var parentFingerprint = JsonNode.Parse(fingerprintJson)![0]!.GetValue<string>();
                var stepFingerprint = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[] { parentFingerprint, nativeSession, id, "0", "queue", view.Revision }))));
                var now = DateTimeOffset.UtcNow.ToString("O");
                var phase = originalPhase == "CorruptNotSent" ? "NotSent" : originalPhase;
                if (originalPhase == "CorruptNotSent") stepFingerprint = new string('0',64);
                // Deliberately inconsistent records in this OWN private corruption fixture only.
                await Sql($"INSERT INTO external_input_wake_steps (SessionId,InputId,Step,Delivery,Revision,Fingerprint,Phase,CreatedAt,UpdatedAt) VALUES ('{nativeSession}','{id}',0,'queue','{view.Revision}','{stepFingerprint}','{phase}','{now}','{now}')");
                var unchanged = await Journal();
                Check((await RetryCheck(id)) is { Ready: false, Code: "OriginalHasSubmittedOrUnknownSteps" } && patches == priorPatches && unchanged == await Journal(),
                    "Parent NotSent alone never admits submitted/unknown/corrupt original step: " + originalPhase);
                var invalidOriginal = await client.GetFromJsonAsync<ExternalInputWake>(route + "/" + id + "/wake", token);
                Check(invalidOriginal is { State: "Unknown", Code: "JournalIntegrityUnknown" }, "Contradictory original step is exposed as Unknown, never clean NotSent: " + originalPhase);
            }
            foreach (var failure in new[] { "queue", "steer", "pre-submit" })
            {
                await NewTarget(); id = Seed(delivery: "steer"); view = await Read();
                if (failure == "queue") context.AfterIdle = () => context.AfterIdle = () => context.Idle = false;
                else context.Idle = false;
                await Wake(id, view.Revision); context.Idle = true; preparation = await RetryCheck(id); priorPatches = patches;
                originalBytes = await Sql($"SELECT * FROM external_input_wakes WHERE InputId='{id}'");
                if (failure == "pre-submit") context.AfterIdle = () => context.AfterIdle = () => context.Idle = false;
                else loseDelivery = failure;
                var child = await Retry(id, preparation); loseDelivery = null; context.Idle = true; context.AfterIdle = null;
                var state = failure == "pre-submit" ? "NotSent" : "Unknown";
                Check(child.Original.State == "NotSent" && child.Attempt.State == state && patches == priorPatches + (failure == "queue" ? 1 : failure == "steer" ? 2 : 0) &&
                    originalBytes == await Sql($"SELECT * FROM external_input_wakes WHERE InputId='{id}'"), "Child failure preserves original outcome and exact effect boundary: " + failure);
                childJournal = await Journal(); priorPatches = patches;
                Check((await Retry(id, preparation)).Attempt.State == state && childJournal == await Journal() && patches == priorPatches &&
                    (await RetryCheck(id)).Code == "ChildAlreadyExists", "Failed/Unknown child cannot acquire a second attempt: " + failure);
                if (state == "Unknown")
                {
                    var retryBlocked = false;
                    try { await service.SendAsync("development-chat", context.ProjectId, alias.LinkId, Guid.NewGuid(), "not sent", token); } catch (InvalidOperationException) { retryBlocked = true; }
                    Check(retryBlocked && backend.Sends == 0, "Unknown child fences aliases and new legacy prompts: " + failure);
                }
                savedRetryRoutes.Add((route + "/" + id + "/wake/retry", preparation, state));
            }
            var incompleteRoutes = new List<(string Route, string Input, string Revision)>();
            foreach (var scenario in new[] { "queue-lost", "steer-lost", "payload", "form", "permission", "running", "identity", "boundary", "missing", "multiple", "disabled", "workflow" })
            {
                await NewTarget(); id = Seed(delivery: "steer"); view = await Read(); priorPatches = patches;
                if (scenario == "queue-lost") loseDelivery = "queue";
                if (scenario == "steer-lost") loseDelivery = "steer";
                afterQueue = () =>
                {
                    switch (scenario)
                    {
                        case "payload": inputs[0]!["payload"]!["text"] = "Changed after accepted queue"; break;
                        case "form": forms.Add(JsonNode.Parse("""{"id":"form_pending","sessionID":"__session__","title":"owned","fields":[]}""".Replace("__session__", nativeSession))); break;
                        case "permission": permissions.Add(JsonNode.Parse("""{"id":"perm_pending","sessionID":"__session__","action":"read","resources":[]}""".Replace("__session__", nativeSession))); break;
                        case "running": identity["time"]!["busy"] = 5d; break;
                        case "identity": identity["projectID"] = "proj_changed"; break;
                        case "boundary": prefix["data"]![0]!["id"] = "msg_new_idle"; break;
                        case "missing": inputs.Clear(); break;
                        case "multiple": inputs.Add(inputs[0]!.DeepClone()); inputs[1]!["id"] = "msg_other"; break;
                        case "disabled": context.Enabled = false; break;
                        case "workflow": context.Idle = false; break;
                    }
                };
                var result = await Wake(id, view.Revision);
                Check(result.State == "Unknown" && result.Code == (scenario == "queue-lost" ? "QueueAcceptanceUnknown" : "QueuedWakeUnconfirmed") &&
                    patches == priorPatches + (scenario == "steer-lost" ? 2 : 1), "No automatic second mutation after uncertain/changed requeue: " + scenario);
                context.Enabled = true; context.Idle = true; afterQueue = null; loseDelivery = null; prefix["data"]![0]!["id"] = "msg_idle";
                var savedJournal = await Journal(); priorPatches = patches;
                Check((await Wake(id, view.Revision)).State == "Unknown" && patches == priorPatches && savedJournal == await Journal(), "Original incomplete rearm POST never retries either step: " + scenario);
                Check(await Steps(id) == (scenario == "queue-lost" ? "0:queue:Unknown" : scenario == "steer-lost" ? "0:queue:Accepted,1:steer:Unknown" : "0:queue:Accepted"), "Queue acknowledgement is retained separately from final wake: " + scenario);
                incompleteRoutes.Add((route + "/" + id + "/wake", id, view.Revision));
                Check((await RetryCheck(id)) is { Ready: false, Code: "OriginalNotKnownNotSent" }, "Original Unknown/partial mutation can never obtain child retry: " + scenario);
                var blockedRearm = false;
                try { await service.SendAsync("development-chat", context.ProjectId, alias.LinkId, Guid.NewGuid(), "not sent", token); } catch (InvalidOperationException) { blockedRearm = true; }
                Check(blockedRearm && backend.Sends == 0, "Incomplete rearm fences aliases/new prompts: " + scenario);
            }
            await NewTarget(); id = Seed(); view = await Read(); priorPatches = patches;
            loseAck = true; var unknown = await Wake(id, view.Revision); var expectedPatches = priorPatches + 1;
            Check(unknown.State == "Unknown" && patches == expectedPatches, "Possible accepted PATCH/lost response remains Unknown");
            client.Dispose(); await app.StopAsync(token); await app.DisposeAsync();
            app = Build(); await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
            client = new HttpClient { BaseAddress = new(app.Urls.Single()) }; service = app.Services.GetRequiredService<IExternalChatSessions>();
            var saved = await Journal();
            Check((await Wake(id, view.Revision)).State == "Unknown" && patches == expectedPatches && saved == await Journal(), "Restart duplicate remains original Unknown, no PATCH/journal change");
            receipt = await client.GetFromJsonAsync<ExternalInputWake>(route + "/" + id + "/wake", token);
            Check(receipt!.State == "Unknown" && saved == await Journal() && patches == expectedPatches, "Restart pure GET does not infer success or retry");
            foreach (var prior in incompleteRoutes)
            {
                var original = await client.GetFromJsonAsync<ExternalInputWake>(prior.Route, token);
                using var repeated = await client.PostAsJsonAsync(prior.Route, new ExternalInputWakeRequest(prior.Revision), token);
                Check(original!.State == "Unknown" && repeated.IsSuccessStatusCode && patches == expectedPatches && saved == await Journal(), "Restart retains both rearm receipts without replay: " + prior.Input);
            }
            Check((await client.GetFromJsonAsync<ExternalInputWake>(successfulRearmRoute, token)) is { State: "Accepted", Code: "NativeRearmed204Accepted" }, "Restart validates both original accepted rearm steps");
            foreach (var savedRetry in savedRetryRoutes)
            {
                var stored = await client.GetFromJsonAsync<ExternalInputWakeRetry>(savedRetry.Route, token);
                using var repeated = await client.PostAsJsonAsync(savedRetry.Route, new ExternalInputWakeRetryRequest(savedRetry.Preparation.ExpectedOriginal, savedRetry.Preparation.ExpectedRevision, "Explicit private fixture approval for one child"), token);
                Check(stored!.Original.State == "NotSent" && stored.Attempt.State == savedRetry.ExpectedState && repeated.IsSuccessStatusCode && patches == expectedPatches && saved == await Journal(),
                    "Restart child GET/duplicate preserve parent and every original step without native replay: " + savedRetry.ExpectedState);
            }
            var blocked = false;
            try { await service.SendAsync("development-chat", context.ProjectId, alias.LinkId, Guid.NewGuid(), "not sent", token); } catch (InvalidOperationException) { blocked = true; }
            Check(blocked && backend.Sends == 0 && patches == expectedPatches && forbidden == 0, "Unknown wake fences legacy sends and aliases");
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
    private sealed class DiagnosticCapture(System.Collections.Concurrent.ConcurrentQueue<string> output) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new DiagnosticLogger(categoryName == "SessionManagement.InputWake" ? output : null);
        public void Dispose() { }
        private sealed class DiagnosticLogger(System.Collections.Concurrent.ConcurrentQueue<string>? output) : ILogger
        {
            public bool IsEnabled(LogLevel logLevel) => output is not null;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => output?.Enqueue(formatter(state, exception));
        }
    }
    private sealed class Connection(Uri address) : INativeSessionConnection
    {
        public HttpClient Client { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }) { BaseAddress = address };
        public string Version => "2.2.7";
        public int ProcessId => Environment.ProcessId;
        public void Dispose() => Client.Dispose();
    }
}
