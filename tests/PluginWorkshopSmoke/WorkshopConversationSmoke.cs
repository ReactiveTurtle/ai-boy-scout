using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Workshop;

internal static class WorkshopConversationSmoke
{
    public static async Task RunAsync(WebApplication app, HttpClient http, string output, WorkshopExecutor executor, Backend backend,
        Func<WebApplication> rebuild, Func<WebApplication, long, Task> run, string? playwrightModule, CancellationToken token)
    {
        var inputs = new List<(Guid Id, string Text)>(); var reports = new List<JsonObject>();
        var maxContext = 0; var fullBytes = 0; var pages = 0; var continuations = 0;
        string? pinnedHistoryContext = null;
        Process? browser = null; Task<string>? browserOutput = null, browserError = null;
        var created = await Post(http, "/api/workshop/chats", new { requestId = Guid.NewGuid() });
        var path = $"/api/workshop/projects/{created["projectId"]}/chats/{created["id"]}";
        var firstInput = Guid.NewGuid();
        executor.ConversationProbe = async (context, ct) =>
        {
            var root = JsonNode.Parse(context)!; var approved = root["approvedContext"]!.AsObject();
            var pin = approved["historyAccess"]!; var count = pin["priorTurnCount"]!.GetValue<int>();
            Check(WorkshopConversation.Version(context) == 1 && pin["instructions"]!.GetValue<string>() == WorkshopConversation.Guide,
                "Actual pre-work/continuation/recovery prompt teaches bounded original history before acting");
            var policy = backend.Sessions[executor.NativeSessionId]["permissions"]!.AsArray();
            Check(policy.Any(rule => rule!["effect"]!.GetValue<string>() == "allow" && rule["action"]!.GetValue<string>().EndsWith("_conversation_history", StringComparison.Ordinal)),
                "Actual admitted caller policy includes only its pinned history tool before the prompt");
            maxContext = Math.Max(maxContext, Encoding.UTF8.GetByteCount(approved.ToJsonString()));
            Check(maxContext <= WorkshopConversation.ContextBudget, "Initial approvedContext stays within original 64KiB budget");
            foreach (var entry in approved["history"]!.AsArray())
            {
                var index = entry!["turn"]!.GetValue<int>();
                Check(entry["userText"]!.GetValue<string>() == inputs[index].Text && JsonNode.DeepEquals(entry["executorReport"], reports[index]), "Included turns are whole and exact, not summaries or clipped text");
            }
            if (count == 23)
            {
                var serialized = approved.ToJsonString();
                Check(!pin["complete"]!.GetValue<bool>() && approved["history"]!.AsArray().Count < count, "Large history is explicitly paged, never silently treated as complete");
                if (root["workshopContinuation"] is null)
                {
                    pinnedHistoryContext = serialized;
                    return JsonSerializer.Serialize(new { outcome = "Continue", summary = "Продолжаем исходное поручение, дочитаем прежние материалы.", evidence = "Same original input, not new approval." });
                }
                continuations++;
                Check(pinnedHistoryContext == serialized, "Continuation retains the exact pinned history context");
                await using var bridge = new WorkshopClientMcp("history-owned", "owner", executor.Tools!, ct, WorkshopPluginDiscovery.CurrentVersion, 1);
                await using var legacy = new WorkshopClientMcp("history-legacy", "owner", executor.Tools!, ct, WorkshopPluginDiscovery.CurrentVersion);
                var args = new JsonObject { ["turn"] = 0, ["offset"] = 0, ["length"] = 257 };
                Check((await Call(legacy, args))["isError"]!.GetValue<bool>(), "Saved v2 policy without history pin never acquires the new read permission");
                Check((await Call(bridge, args, "foreign"))["isError"]!.GetValue<bool>(), "Foreign native caller cannot read any conversation data");
                foreach (var field in new[] { "projectId", "chatId", "requestId", "path", "url" })
                {
                    var injected = (JsonObject)args.DeepClone(); injected[field] = Guid.NewGuid().ToString();
                    Check((await Call(bridge, injected))["isError"]!.GetValue<bool>(), "No caller-controlled history address: " + field);
                }
                Check((await Call(bridge, new() { ["turn"] = count, ["offset"] = 0, ["length"] = 8192 }))["isError"]!.GetValue<bool>(), "Current/future turn is outside the pinned prior history");
                Check((await Call(bridge, new() { ["turn"] = 0, ["offset"] = -1, ["length"] = 8192 }))["isError"]!.GetValue<bool>(), "Invalid offset is explicit error");
                Check((await Call(bridge, new() { ["turn"] = 0, ["offset"] = 0, ["length"] = 8193 }))["isError"]!.GetValue<bool>(), "Oversized page is refused");
                for (var turn = 0; turn < count; turn++)
                {
                    var text = new StringBuilder(); var offset = 0; string? revision = null;
                    do
                    {
                        var response = await Call(bridge, new() { ["turn"] = turn, ["offset"] = offset, ["length"] = 257 });
                        Check(!response["isError"]!.GetValue<bool>(), response.ToJsonString());
                        var page = JsonNode.Parse(response["content"]![0]!["text"]!.GetValue<string>())!;
                        revision ??= page["revision"]!.GetValue<string>(); Check(revision == page["revision"]!.GetValue<string>(), "Stable page revision");
                        text.Append(page["text"]!.GetValue<string>()); pages++;
                        if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>();
                    } while (true);
                    var original = JsonNode.Parse(text.ToString())!;
                    Check(original["userText"]!.GetValue<string>() == inputs[turn].Text && original["requestId"]!.GetValue<Guid>() == inputs[turn].Id &&
                        JsonNode.DeepEquals(original["executorReport"], reports[turn]), "Full original Russian text/emoji/report recovered through actual MCP pages after restart/continuation");
                }
                Check(approved.ToJsonString() == serialized, "Reading history never rewrites the pinned prompt");
                // Disposal revokes this exact lease. A new continuation gets a new checked lease, not a retained background reader.
                await executor.Tools!.DisposeAsync();
                Check((await Call(bridge, args))["isError"]!.GetValue<bool>(), "Revoked lease cannot read history");
            }
            var report = new JsonObject { ["outcome"] = "Completed", ["summary"] = "Исходный отчёт 🔎 " + new string('Ж', 1500), ["evidence"] = "Полные данные, не пересказ. " + new string('Я', 1500) };
            if (reports.Count == count) reports.Add(report);
            return report.ToJsonString();
        };
        try
        {
            for (var i = 0; i < 23; i++)
            {
                var id = i == 0 ? firstInput : Guid.NewGuid(); var text = $"Сообщение {i}: не устанавливать и не выполнять Verify/rebase. 🔐 " + new string('Ю', 700);
                inputs.Add((id, text)); var view = await Post(http, path + "/messages", new { requestId = id, text, model = "fixture/model", variant = (string?)null });
                await run(app, view["turns"]![i]!["execution"]!["id"]!.GetValue<long>());
                Check((await Get(http))["turns"]![i]!["execution"]!["status"]!.GetValue<string>() == "Completed", "Same conversation continues past old history/20-message limits");
            }
            var before = await Get(http); fullBytes = Encoding.UTF8.GetByteCount(before["turns"]!.ToJsonString());
            Check(fullBytes > 64 * 1024 && inputs.Count > 20, "Real stored history exceeds both former conversation limits");
            var lastId = Guid.NewGuid(); const string followup = "Продолжай прежнюю работу с учётом моих ограничений, без нового чата.";
            inputs.Add((lastId, followup)); var queued = await Post(http, path + "/messages", new { requestId = lastId, text = followup, model = "fixture/model", variant = (string?)null });
            var assignment = queued["turns"]![23]!["execution"]!["id"]!.GetValue<long>();
            using (var rejected = await http.PostAsJsonAsync(path + "/messages", new { requestId = Guid.NewGuid(), text = "Не обходи ожидающее поручение.", model = "fixture/model", variant = (string?)null }, token))
                Check(rejected.StatusCode == HttpStatusCode.Conflict, "Pending original work still fences a new prompt");
            var sends = executor.Sends; var sessions = backend.Sessions.Count;
            await app.StopAsync(token); await using var restarted = rebuild(); await restarted.StartAsync(token);
            using var fresh = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
            await run(restarted, assignment); var after = await Get(fresh);
            Check(after["turns"]!.AsArray().Count == 24 && after["turns"]![23]!["execution"]!["status"]!.GetValue<string>() == "Completed" &&
                executor.Sends == sends + 2 && backend.Sessions.Count == sessions + 1 && continuations == 1, "Queued follow-up survives host restart, reads original history and continues in ONE assignment/native chat");
            foreach (var old in before["turns"]!.AsArray())
            {
                var saved = after["turns"]!.AsArray().Single(turn => turn!["input"]!["requestId"]!.GetValue<Guid>() == old!["input"]!["requestId"]!.GetValue<Guid>());
                Check(JsonNode.DeepEquals(saved!["input"], old!["input"]) && JsonNode.DeepEquals(saved["execution"], old["execution"]), "Old user messages and reports unchanged");
            }
            var replay = await Post(fresh, path + "/messages", new { requestId = lastId, text = followup, model = "fixture/model", variant = (string?)null });
            await run(restarted, assignment);
            Check(replay["turns"]!.AsArray().Count == 24 && executor.Sends == sends + 2, "Exact HTTP replay never duplicates the input or native prompt");
            if (playwrightModule is not null)
            {
                // A second owned chat reuses the now-proven long transcript as fixture
                // setup; the final request itself is submitted ONLY through the UI.
                var browserChat = await Post(fresh, "/api/workshop/chats", new { requestId = Guid.NewGuid() });
                var browserPath = $"/api/workshop/projects/{browserChat["projectId"]}/chats/{browserChat["id"]}";
                // Keep actual admission/source receipt links: seed through real HTTP and driver, never copy another chat's receipts.
                var oldInputs = inputs.ToArray(); var oldReports = reports.Select(item => (JsonObject)item.DeepClone()).ToArray();
                inputs.Clear(); reports.Clear();
                for (var index = 0; index < 23; index++)
                {
                    var id = Guid.NewGuid(); var text = (index == 0 ? "Проверка Chrome: " : "") + oldInputs[index].Text;
                    inputs.Add((id, text)); var view = await Post(fresh, browserPath + "/messages", new { requestId = id, text, model = "fixture/model", variant = (string?)null });
                    await run(restarted, view["turns"]![index]!["execution"]!["id"]!.GetValue<long>());
                }
                var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { Path.GetFullPath("tests/PluginWorkshopSmoke/conversation-history-browser.mjs"), fresh.BaseAddress!.GetLeftPart(UriPartial.Authority), browserPath, output, playwrightModule, followup }) start.ArgumentList.Add(argument);
                browser = Process.Start(start)!; browserOutput = browser.StandardOutput.ReadToEndAsync(token); browserError = browser.StandardError.ReadToEndAsync(token);
                JsonObject browserView; var until = DateTimeOffset.UtcNow.AddSeconds(90);
                do
                {
                    browserView = await fresh.GetFromJsonAsync<JsonObject>(browserPath, token) ?? throw new Exception("No browser chat");
                    if (browserView["turns"]!.AsArray().Count == 24 && browserView["turns"]![23]!["execution"]?["id"] is not null) break;
                    if (browser.HasExited) throw new Exception("History Chrome failed before UI send: " + await browserOutput + await browserError);
                    if (DateTimeOffset.UtcNow > until) throw new TimeoutException("Chrome did not submit the final owned message");
                    await Task.Delay(100, token);
                } while (true);
                var input = browserView["turns"]![23]!["input"]!; inputs.Add((input["requestId"]!.GetValue<Guid>(), input["text"]!.GetValue<string>()));
                pinnedHistoryContext = null;
                await run(restarted, browserView["turns"]![23]!["execution"]!["id"]!.GetValue<long>());
                await browser.WaitForExitAsync(token); var diagnostics = await browserOutput + await browserError;
                await File.WriteAllTextAsync(Path.Combine(output, "conversation-history-browser-output.txt"), diagnostics, token);
                Check(browser.ExitCode == 0, "History Chrome failed: " + diagnostics);
                inputs.Clear(); inputs.AddRange(oldInputs); reports.Clear(); reports.AddRange(oldReports);
            }
            // Resource protection must leave a readable old record instead of publishing a >2MiB file it cannot read.
            await using (var scope = restarted.Services.CreateAsyncScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<WorkshopStore>();
                var record = (WorkshopRecord)(await (Task<WorkshopRecord>)typeof(WorkshopStore).GetMethod("ReadForDisplayAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(store, [created["projectId"]!.GetValue<Guid>(), created["id"]!.GetValue<Guid>(), token])!);
                var changed = record with { Turns = record.Turns.Select((turn, i) => i == 0 ? turn with { Input = turn.Input with { Text = new string('Ж', 400000) } } : turn).ToArray() };
                try { await (Task)typeof(WorkshopStore).GetMethod("SaveAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(store, [changed, token])!; throw new Exception("Oversized record was published"); }
                catch (WorkshopNotAdmittedException) { }
                Check(JsonNode.DeepEquals((await Get(fresh))["turns"], after["turns"]), "Failed storage write keeps the entire original readable history");
            }
            await File.WriteAllTextAsync(Path.Combine(output, "conversation-history-result.json"), JsonSerializer.Serialize(new { passed = true, fullBytes, maxContext, pages, turns = 24, continuations,
                realDriver = true, realHttpSqlite = true, controlledModel = true, installed = false, limits = "Owned repositories only; no live model/production messages, Verify/rebase, native permissions or installation." }), token);
            Console.WriteLine("PASS bounded conversation: >64KiB original history, >20 turns, actual bounded prompt, MCP pages/authority/legacy/revocation, restart/continuation/exact replay and atomic storage protection. " + output);
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(Path.Combine(output, "conversation-history-failure.txt"), error.ToString(), CancellationToken.None);
            throw;
        }
        finally
        {
            executor.ConversationProbe = null;
            if (browser is not null)
            {
                if (!browser.HasExited) { browser.Kill(entireProcessTree: true); await browser.WaitForExitAsync(); }
                await File.WriteAllTextAsync(Path.Combine(output, "conversation-history-browser-output.txt"), await browserOutput! + await browserError!, CancellationToken.None);
                browser.Dispose();
            }
        }

        async Task<JsonObject> Get(HttpClient client) => await client.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("No conversation view");
        async Task<JsonObject> Post(HttpClient client, string url, object input)
        { using var response = await client.PostAsJsonAsync(url, input, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, url + ": " + text); return JsonNode.Parse(text)!.AsObject(); }
        async Task<JsonObject> Call(WorkshopClientMcp bridge, JsonObject args, string caller = "owner") => await bridge.CallAsync(new JsonObject { ["name"] = "conversation_history", ["arguments"] = args.DeepClone(), ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = caller } }, token);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
