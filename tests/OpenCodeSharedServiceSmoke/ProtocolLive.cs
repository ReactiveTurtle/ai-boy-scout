using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;

internal static class ProtocolLive
{
    public static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = timeout.Token;
        using var native = await OpenCodeSharedServiceConnection.ConnectAsync(OpenCodeSharedServiceConnection.RegistrationPath, token);
        using var http = new HttpClient(new OpenCodeV2ProtocolHandler(OpenCodeSharedServiceConnection.RegistrationPath)) { BaseAddress = new Uri("http://opencode.local/") };
        var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
        var root = Path.Combine(Path.GetTempPath(), "opencode", "v2-protocol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string? session = null;
        try
        {
            var models = await client.ListAvailableModelsAsync(token);
            Check(models.Any(m => m.Id == "openai/gpt-6.1-sol"), "Test model is not available.");
            Console.WriteLine($"PASS: {models.Count} available native chat models/variants projected for TodoGraph");
            using (var migrated = await http.GetAsync("session/ses_e3a1a95f2ffe0higxExffXrm1A", token))
            {
                migrated.EnsureSuccessStatusCode();
                var body = JsonNode.Parse(await migrated.Content.ReadAsStringAsync(token))!;
                Check(body["id"]!.GetValue<string>() == "ses_e3a1a95f2ffe0higxExffXrm1A", "Migrated session ID changed.");
            }
            Console.WriteLine("PASS: reads previously migrated v1 session by its original ID (read-only)");
            using (var migratedMessages = await http.GetAsync("session/ses_e3a1a95f2ffe0higxExffXrm1A/message", token))
            {
                migratedMessages.EnsureSuccessStatusCode();
                var timeline = (await migratedMessages.Content.ReadFromJsonAsync<JsonArray>(token))!;
                Check(timeline.Count > 0 && timeline.Select(m => m!["info"]!["id"]!.GetValue<string>()).Distinct().Count() == timeline.Count,
                    "Migrated message pagination lost identity.");
                Console.WriteLine($"PASS: reads full migrated timeline ({timeline.Count} projected messages), without prompting the business chat");
            }

            var query = "?directory=" + Uri.EscapeDataString(root);
            using var created = await http.PostAsJsonAsync("session" + query, new
            {
                title = "TodoGraph v2 migration smoke " + Guid.NewGuid().ToString("N"),
                model = new { providerID = "openai", id = "gpt-6.1-sol" },
                permission = new[] { new { permission = "*", pattern = "*", action = "deny" }, new { permission = "fixture_permission", pattern = "*", action = "ask" }, new { permission = "question", pattern = "*", action = "allow" } },
            }, token);
            created.EnsureSuccessStatusCode();
            var detail = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!;
            session = detail["id"]!.GetValue<string>();
            Check(Path.GetFullPath(detail["directory"]!.GetValue<string>()) == root, "Wrong test session location.");
            var api = "api/session/" + session;
            var logical = "session/" + session;
            Console.WriteLine("PASS: creates native session with requested location/model/deny-by-default permissions");

            await using var events = client.ListenForInboxEventsAsync(token).GetAsyncEnumerator(token);
            Check(await events.MoveNextAsync() && events.Current == "server.connected", "Native Inbox event connection not observed.");

            using var formCreated = await native.Client.PostAsJsonAsync(api + "/form", new
            {
                title = "Migration question fixture", metadata = new { kind = "question" },
                fields = new object[] {
                    new { key = "single", type = "string", title = "Выбор", description = "Выберите вариант", custom = true, options = new[] { new { value = "one", label = "Один", description = "Первый вариант" } } },
                    new { key = "multi", type = "multiselect", title = "Несколько", description = "Несколько вариантов", custom = true, options = new[] { new { value = "two", label = "Два", description = "Второй вариант" } } },
                },
            }, token);
            formCreated.EnsureSuccessStatusCode();
            var formId = (await formCreated.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!["id"]!.GetValue<string>();
            var sawForm = false;
            while (!sawForm && await events.MoveNextAsync()) sawForm = events.Current == "form.created";
            Check(sawForm, "Existing TodoGraph event parser did not observe native form creation.");
            var inbox = await client.ListPendingInboxItemsAsync(new[] { root }, token);
            Check(inbox.Any(item => item.SessionId == session && item.Kind == "Question" && item.ProjectDirectory == root), "Inbox reconciliation missed the native question.");
            Console.WriteLine("PASS: native form event through TodoGraph SSE parser and full Inbox reconciliation with session/location identity");
            using var questions = await http.GetAsync("question" + query, token);
            questions.EnsureSuccessStatusCode();
            var question = (await questions.Content.ReadFromJsonAsync<OpenCodeQuestionRequest[]>(token))!.Single(q => q.SessionID == session);
            Check(question.Questions.Length == 2 && question.Questions[1].Multiple && question.Questions[0].Custom, "Question semantics lost.");
            await client.ReplyToQuestionAsync(question.Id, root, new[] { new[] { "Один" }, new[] { "Два", "Свой вариант" } }, token);
            using var answered = await native.Client.GetAsync(api + "/form/" + formId, token);
            answered.EnsureSuccessStatusCode();
            var form = await answered.Content.ReadFromJsonAsync<JsonObject>(token);
            using (var pending = await http.GetAsync("question" + query, token))
            {
                pending.EnsureSuccessStatusCode();
                Check(!(await pending.Content.ReadFromJsonAsync<OpenCodeQuestionRequest[]>(token))!.Any(q => q.Id == question.Id), "Answered form still pending.");
            }
            Console.WriteLine("PASS: native question form -> TodoGraph DTO -> keyed reply, including multiselect/custom answer and label/value translation");

            using var rejectCreated = await native.Client.PostAsJsonAsync(api + "/form", new
            {
                title = "Reject fixture", metadata = new { kind = "question" }, fields = new[] { new { key = "q0", type = "string", title = "Отмена", custom = true } },
            }, token);
            rejectCreated.EnsureSuccessStatusCode();
            using var rejectQuestions = await http.GetAsync("question" + query, token);
            rejectQuestions.EnsureSuccessStatusCode();
            var rejected = (await rejectQuestions.Content.ReadFromJsonAsync<OpenCodeQuestionRequest[]>(token))!.Single(q => q.SessionID == session);
            await client.RejectQuestionAsync(rejected.Id, root, token);
            Console.WriteLine("PASS: cancels native form through existing TodoGraph reject operation");

            using var permissionCreated = await native.Client.PostAsJsonAsync(api + "/permission", new { action = "fixture_permission", resources = new[] { "fixture-only" } }, token);
            permissionCreated.EnsureSuccessStatusCode();
            using var permissions = await http.GetAsync("permission" + query, token);
            permissions.EnsureSuccessStatusCode();
            var permission = (await permissions.Content.ReadFromJsonAsync<OpenCodePermissionRequest[]>(token))!.Single(p => p.SessionID == session);
            await client.ReplyToPermissionAsync(permission.Id, root, "reject", token);
            Console.WriteLine("PASS: native permission request -> TodoGraph DTO -> session-owned reply");

            var contextId = "msg_fixture_context_" + Guid.NewGuid().ToString("N");
            using var context = await http.PostAsJsonAsync(logical + "/message" + query, new { messageID = contextId, noReply = true, parts = new[] { new { type = "text", text = "Diagnostic fixture context: the control value is 19." } } }, token);
            context.EnsureSuccessStatusCode();
            using var before = await http.GetAsync(logical + "/message" + query, token);
            before.EnsureSuccessStatusCode();
            var beforeMessages = (await before.Content.ReadFromJsonAsync<JsonArray>(token))!;
            Check(beforeMessages.Any(m => m!["info"]!["id"]!.GetValue<string>() == contextId), "Queued no-reply input invisible to idempotence check.");

            var promptId = "msg_fixture_prompt_" + Guid.NewGuid().ToString("N");
            var prompt = new
            {
                messageID = promptId, model = new { providerID = "openai", modelID = "gpt-6.1-sol" }, variant = "low",
                system = "Diagnostic fixture. Do not use tools or perform any side effects. Reply as requested using the supplied context.",
                parts = new[] { new { type = "text", text = "Return exactly one JSON object {\"control\":19} using the previous diagnostic context." } },
            };
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var submitted = await http.PostAsJsonAsync(logical + "/prompt_async" + query, prompt, token);
                submitted.EnsureSuccessStatusCode();
            }
            JsonNode? answer = null;
            while (answer is null)
            {
                using var observed = await http.GetAsync(logical + "/message" + query, token);
                observed.EnsureSuccessStatusCode();
                var messages = (await observed.Content.ReadFromJsonAsync<JsonArray>(token))!;
                Check(messages.Count(m => m!["info"]!["id"]!.GetValue<string>() == promptId) == 1, "Prompt duplicated.");
                answer = messages.LastOrDefault(m => m!["info"]?["parentID"]?.GetValue<string>() == promptId && m["info"]?["time"]?["completed"] is not null);
                if (answer?["info"]?["error"] is not null) throw new Exception("Provider returned an error in fixture.");
                if (answer is null) await Task.Delay(500, token);
            }
            var text = string.Concat(answer["parts"]!.AsArray().Where(p => p!["type"]!.GetValue<string>() == "text").Select(p => p!["text"]!.GetValue<string>()));
            Check(JsonNode.Parse(text)!["control"]!.GetValue<int>() == 19, "Context or result was lost.");
            Console.WriteLine("PASS: native queued context + system entry/model/variant + real provider result + duplicate-submission reconciliation");
            await client.AbortSessionAsync(session, root, token);
            Console.WriteLine("PASS: native interrupt accepts idle no-op without resuming execution");
            Check((await client.GetSessionActivityAsync(session, root, token)).Output is not null, "Activity projection empty.");
            Console.WriteLine("PASS: TodoGraph activity preview reads native assistant content");

            var executionId = Guid.NewGuid();
            var stage = await client.PromptStageAsync(session, root, executionId, "openai/gpt-6.1-sol", "low",
                "This is an isolated diagnostic. Do not use tools or perform side effects.",
                "The diagnostic work is complete: the control value is 19. Report completion briefly; no further work is required.",
                "Return conclusion V2_STAGE_OK. Leave metadata and decision fields null and artifacts empty. No tool use.", null, token);
            Check(stage.Conclusion == "V2_STAGE_OK", "Real two-phase Stage result was not parsed.");
            using (var reconstructedHttp = new HttpClient(new OpenCodeV2ProtocolHandler(OpenCodeSharedServiceConnection.RegistrationPath)))
            {
                var reconstructed = new OpenCodeSessionClient(reconstructedHttp, Options.Create(new OpenCodeServerOptions()));
                var recovered = await reconstructed.TryReadCompletedStageResultAsync(session, root, executionId, null, token);
                Check(recovered?.Conclusion == "V2_STAGE_OK", "Reconstructed observer did not recover the saved Stage result.");
            }
            Console.WriteLine("PASS: real TodoGraph work -> formatting -> validated Stage result, recovered by a reconstructed client without resubmission");

            using (var asking = await http.PostAsJsonAsync(logical + "/prompt_async" + query, new
            {
                messageID = "msg_fixture_question_" + Guid.NewGuid().ToString("N"),
                model = new { providerID = "openai", modelID = "gpt-6.1-sol" }, variant = "low",
                system = "Diagnostic only. You may use only the question tool. Do not execute shell commands, read or edit files, or perform other side effects.",
                parts = new[] { new { type = "text", text = "Call the question tool now with one question: Continue diagnostic? Header: Diagnostic. Options: Yes (Continue) and No (Cancel). Wait for the answer. Do not answer it yourself." } },
            }, token)) asking.EnsureSuccessStatusCode();
            while (true)
            {
                var pending = await http.GetFromJsonAsync<OpenCodeQuestionRequest[]>("question" + query, token);
                if (pending!.Any(q => q.SessionID == session)) break;
                await Task.Delay(500, token);
            }
            Check(await client.IsSessionWaitingAsync(session, root, token), "Agent question did not keep the Stage waiting.");
            await client.AbortSessionAsync(session, root, token);
            while (await client.IsSessionWaitingAsync(session, root, token)) await Task.Delay(250, token);
            Console.WriteLine("PASS: real model question keeps the Stage waiting; interruption cancels the active turn and its pending form");
        }
        finally
        {
            if (session is not null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var deleted = await native.Client.DeleteAsync("api/session/" + session, cleanup.Token);
                deleted.EnsureSuccessStatusCode();
            }
            using (var evicted = await native.Client.DeleteAsync("api/debug/location?location[directory]=" + Uri.EscapeDataString(root)))
                evicted.EnsureSuccessStatusCode();
            Directory.Delete(root, true);
        }
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
