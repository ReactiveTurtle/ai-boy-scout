using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Plugins.Host;
using GitWorkspaces;

internal static class ReviewFlowChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var data = Path.Combine(output, "review-data"); var database = Path.Combine(output, "sessions.db");
        var wire = new ReviewWire(); var settings = new ProjectSettings(projectId); var live = args.Contains("--native-real");
        var researchInbox = new ResearchChoiceFixture();
        var concurrency = new ResearchConcurrencyProbe();
        if (args.Contains("--research"))
        {
            await ResearchFlowChecks.PrepareAsync(directory, gitlab, token);
            wire.BeforeAnswer = async (chat, ct) => { wire.BeforeAnswer = null; await ResearchFlowChecks.ExerciseAsync(wire, chat, ct); };
        }
        using var loggers = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var (app, catalog) = Host(true); Guid subscriptionId;
        await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
        try
        {
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var api = $"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions";
            var subscribed = await Send(client, HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl, token)); subscriptionId = subscribed.GetProperty("id").GetGuid();
            LegacyFingerprintChecks.Check(subscribed);
            var worktreeRevision = await WorktreeFixture.Revision(client, projectId, directory, token);
            var address = api + "/" + subscriptionId;
            var model = "fixture/reviewer"; string? variant = "exact";
            if (live)
            {
                using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectAsync(token);
                var selected = (await native.Client.GetFromJsonAsync<JsonObject>("api/model/default", token))?["data"] ?? throw new Exception("No configured native model");
                model = args.Contains("--model") ? args[Array.IndexOf(args, "--model") + 1] : selected["providerID"]!.GetValue<string>() + "/" + selected["id"]!.GetValue<string>();
                variant = selected["variant"]?.GetValue<string>();
            }
            object Request(JsonElement value, string discussion, Guid requestId) => new
            {
                requestId, discussionId = discussion, expectedVersion = value.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(item => item.GetProperty("id").GetString() == discussion).GetProperty("version").GetString(),
                expectedBinding = value.GetProperty("reviewBinding").GetString(), model, variant, directory, expectedWorktreeRevision = worktreeRevision
            };
            async Task<JsonElement> Current() => (await Send(client, HttpMethod.Get, api))[0];
            var requestId = Guid.NewGuid(); var request = Request(subscribed, "d-1", requestId);
            var version = subscribed.GetProperty("snapshot").GetProperty("discussions")[0].GetProperty("version").GetString();
            await Send(client, HttpMethod.Put, address + "/mark", new { discussionId = "d-1", expectedVersion = version, state = "Selected" });
            if (!live) Check(wire.Creates == 0 && wire.Prompts == 0, "Local Selected automatically launched AI");
            await Send(client, HttpMethod.Post, address + "/reviews", request);
            var result = await Wait(client, api, requestId, live ? new[] { "Answered", "NeedsClarification", "Blocked", "Failed", "Unknown" } : ["Answered"]);
            Check(result.GetProperty("status").GetString() is "Answered" or "NeedsClarification" or "Blocked", "Native review did not return a valid analysis: " + result.GetRawText());
            var current = await Current();
            Check(current.GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString() is "NeedsFix" or "NeedsResponse" &&
                 current.GetProperty("marks").GetProperty("d-1").GetProperty("source").GetString() == "AI" &&
                 !current.GetProperty("snapshot").GetProperty("discussions")[0].GetProperty("resolved").GetBoolean(), "AI recommendation did not update the local status, or changed GitLab resolution");
            var creates = wire.Creates; var prompts = wire.Prompts;
            var replay = await Send(client, HttpMethod.Post, address + "/reviews", request);
            Check(replay.GetProperty("id").GetGuid() == requestId && (live || wire.Creates == creates && wire.Prompts == prompts), "Exact replay created another chat/input");
            if (args.Contains("--research"))
            {
                Check(wire.ForContext(requestId).Instructions!.Contains("INVESTIGATE FIRST") && wire.ForContext(requestId).Instructions!.Contains("recommendationSchema 7"), "Research instructions were not delivered before work");
                Check(concurrency.MaxActive >= 2 && concurrency.Conflicts == 0 && wire.ForContext(requestId).ResearchFailure is null, "Polling/MCP callbacks did not use isolated EF units of work under overlap");
                Check(wire.Chats.Values.All(chat => chat.Info["permissions"] is JsonArray { Count: 1 } rules && rules[0]?["effect"]?.GetValue<string>() == "deny"), "Tool permissions were not revoked after completion");
                Check(gitlab.Requests.All(item => item.Method == "GET" && item.Authenticated), "Research mutated GitLab or lost authentication");
                foreach (var decision in new[] { "retry", "defer", "cancel", "undelivered" })
                {
                    var recoveryId = Guid.NewGuid(); var beforeCreates = wire.Creates; var beforePrompts = wire.Prompts;
                    wire.ToolsUnavailable = true; researchInbox.Unavailable = decision == "undelivered";
                    await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-2", recoveryId));
                    JsonElement paused = default;
                    for (var attempt = 0; attempt < 150; attempt++)
                    {
                        paused = await Wait(client, api, recoveryId, ["Unknown"]);
                        if (paused.GetProperty("researchWait").GetProperty("state").GetString() == (decision == "undelivered" ? "PendingDelivery" : "Waiting") &&
                            (decision != "undelivered" || paused.GetProperty("researchWait").GetProperty("deliveryError").ValueKind == JsonValueKind.String)) break;
                        await Task.Delay(100, token);
                    }
                    Check(wire.Creates == beforeCreates + 1 && wire.Prompts == beforePrompts, "Unavailable tools admitted input/duplicate chat");
                    if (decision == "undelivered")
                    {
                        Check(paused.GetProperty("researchWait").GetProperty("deliveryError").ValueKind == JsonValueKind.String, "Undelivered request was shown as waiting for an answer");
                        wire.ToolsUnavailable = false;
                        await Send(client, HttpMethod.Post, address + $"/reviews/{recoveryId}/check");
                        await Wait(client, api, recoveryId, ["Answered"], allowResearchWait: true);
                    }
                    else
                    {
                        var choiceId = paused.GetProperty("researchWait").GetProperty("requestId").GetInt64();
                        wire.ToolsUnavailable = false;
                        await researchInbox.ReplyAsync(choiceId, decision, token);
                        if (decision == "retry") await Wait(client, api, recoveryId, ["Answered"], allowResearchWait: true);
                        else
                        {
                            var expected = decision == "defer" ? "Deferred" : "Cancelled";
                            for (var attempt = 0; attempt < 100; attempt++)
                            {
                                paused = await Wait(client, api, recoveryId, ["Unknown"]);
                                if (paused.GetProperty("researchWait").GetProperty("state").GetString() == expected) break;
                                await Task.Delay(100, token);
                            }
                            Check(paused.GetProperty("researchWait").GetProperty("state").GetString() == expected && wire.Prompts == beforePrompts, "Refusal/deferral resumed research");
                            // Explicit new human action may revisit the original operation;
                            // the AInbox refusal itself never retries automatically.
                            await Send(client, HttpMethod.Post, address + $"/reviews/{recoveryId}/check"); await Wait(client, api, recoveryId, ["Answered"], allowResearchWait: true);
                        }
                    }
                    Check(wire.Creates == beforeCreates + 1 && wire.Prompts == beforePrompts + 1, "Recovery duplicated session/input");
                    researchInbox.Unavailable = false;
                }
                if (args.Contains("--browser"))
                {
                    var start = new ProcessStartInfo("node") { UseShellExecute = false };
                    foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/research-browser.mjs", app.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
                    using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Research recovery browser failed");
                }
                await File.WriteAllTextAsync(Path.Combine(output, "research-result.json"), JsonSerializer.Serialize(new { passed = true, realGit = true, actualSessionManagement = true, actualClientMcpWebSocket = true,
                    scriptedModel = true, nativeFinalPhase = wire.ForContext(requestId).Phased, wire.Creates, wire.Prompts, noWrites = true, concurrentScopedEf = new { concurrency.MaxActive, concurrency.Conflicts }, checks = "deleted path/replacement symbol; published GET fallback; HEAD/index/working; history/diff; unknown fields/path traversal/ref injection/tool/caller guards; exact replay; concurrent native polling/MCP callbacks with scoped EF/SQLite; native commentary excluded from structured final_answer" }), token);
                await PrivateLifecycleChecks.RunAsync(app, client, packages, projectId, output, token);
                Console.WriteLine("PASS bounded read-only repository research over actual SessionManagement/client-MCP with real Git and scripted model; six actual package collections. " + output); return;
            }
            if (live)
            {
                var chatId = result.GetProperty("chatId").GetGuid();
                using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(chatId, token);
                var info = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + native.NativeSessionId, token))!["data"]!;
                Check(info["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Real native provenance missing");
                var messages = await app.Services.GetRequiredService<IChatSessions>().ReadMessagesAsync(chatId, 100, null, token);
                Check(messages!.Messages.Count(message => message?["type"]?.GetValue<string>() == "user") == 1, "Real native review input was duplicated");
                await File.WriteAllTextAsync(Path.Combine(output, "native-real-result.json"), JsonSerializer.Serialize(new { passed = true, model, variant, requestId, chatId, result, syntheticGitLab = true, gitLabWrites = 0 }), token);
                Console.WriteLine("PASS REAL registered native reviewer: deny-all, pre-input/read-back contract/model, addressed analysis, same input on replay; " + model + " " + output);
                return;
            }
            if (!args.Contains("--reviews-tail"))
            {
            var firstWire = wire.ForContext(requestId); var context = JsonNode.Parse(firstWire.Context!)!;
            Check(wire.Creates == 1 && wire.Prompts == 1 && context["diff"]?["versionId"]?.GetValue<long>() == 11 && context["diff"]?["headSha"]?.GetValue<string>() == new string('a', 40) &&
                context["discussion"]?["notes"]?[0]?["position"]?["head_sha"]?.GetValue<string>() == new string('2', 40), "Pinned Diff context/original line identity missing from actual input");
            var followId = Guid.NewGuid(); var follow = JsonSerializer.SerializeToNode(Request(current, "d-1", followId))!.AsObject();
            follow["parentReviewId"] = requestId.ToString(); follow["text"] = "Уточнение человека: не меняй механизм передачи данных, проверь только необходимость флага.";
            await Send(client, HttpMethod.Post, address + "/reviews", follow);
            var followed = await Wait(client, api, followId, ["Answered"]);
            var followContext = JsonNode.Parse(wire.ForContext(followId).Context!)!;
            Check(followed.GetProperty("parentReviewId").GetGuid() == requestId && followed.GetProperty("text").GetString() == follow["text"]!.GetValue<string>() &&
                followContext["humanDialogue"]![0]!["quotedAiReply"]!.GetValue<string>() == result.GetProperty("reply").GetString() &&
                followContext["humanDialogue"]![1]!["humanText"]!.GetValue<string>() == follow["text"]!.GetValue<string>() &&
                wire.ForContext(followId).Instructions!.Contains("implementation requires the separate explicit accept action"), "Follow-up lost its exact parent, human provenance or pre-work readonly boundary");
            var followCreates = wire.Creates; var followPrompts = wire.Prompts;
            await Send(client, HttpMethod.Post, address + "/reviews", follow);
            Check(wire.Creates == followCreates && wire.Prompts == followPrompts && firstWire.Prompts == 1, "Follow-up replay resent native input or appended to original reviewer session");
            var changedFollow = follow.DeepClone().AsObject(); changedFollow["text"] = "Другое уточнение";
            await Reject(client, address + "/reviews", changedFollow, HttpStatusCode.Conflict);
            var wrongParent = JsonSerializer.SerializeToNode(Request(current, "d-2", Guid.NewGuid()))!.AsObject();
            wrongParent["parentReviewId"] = requestId.ToString(); wrongParent["text"] = "Не переносить чужой анализ";
            await Reject(client, address + "/reviews", wrongParent, HttpStatusCode.Conflict);
            Console.WriteLine("PASS readonly follow-up: exact parent/human text/profile, native contract before input, replay/no resend, no foreign discussion or changed input.");
            foreach (var mode in new[] { "Respond", "Resolve", "Clarify", "Verify", "Partial" })
            {
                wire.NextMode = mode; var actionId = Guid.NewGuid();
                await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-17", actionId));
                var recommended = await Wait(client, api, actionId, [mode == "Clarify" ? "NeedsClarification" : "Answered"]);
                Check(recommended.GetProperty("recommendation").GetProperty("action").GetString() == (mode == "Partial" ? "Fix" : mode), "Lost typed next action " + mode);
                Check(recommended.GetProperty("recommendation").GetProperty("relevance").GetString() == (mode switch { "Resolve" => "NotRelevant", "Partial" => "PartiallyRelevant", "Clarify" or "Verify" => "Uncertain", _ => "Relevant" }), "Lost separate relevance verdict " + mode);
                var mark = (await Current()).GetProperty("marks").GetProperty("d-17");
                Check(mark.GetProperty("state").GetString() == (mode == "Partial" ? "NeedsFix" : "New") && mark.GetProperty("source").GetString() == "AI", "Recommendation must not invent a separate workflow status or close locally without a human " + mode);
            }
            wire.NextMode = "InvalidRecommendation"; var invalidRecommendation = Guid.NewGuid(); var beforeInvalid = (await Current()).GetProperty("marks").GetProperty("d-17").GetRawText();
            await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-17", invalidRecommendation)); await Wait(client, api, invalidRecommendation, ["Unknown", "Failed"]);
            Check((await Current()).GetProperty("marks").GetProperty("d-17").GetRawText() == beforeInvalid, "Invalid AI status changed a mark");
            foreach (var invalidMode in new[] { "InvalidRelevance", "MissingRelevance" })
            {
                wire.NextMode = invalidMode; var invalidId = Guid.NewGuid();
                await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-17", invalidId)); await Wait(client, api, invalidId, ["Unknown", "Failed"]);
                Check((await Current()).GetProperty("marks").GetProperty("d-17").GetRawText() == beforeInvalid, "Invalid/missing relevance changed a mark");
            }
            wire.NextMode = "Hold"; var lateHuman = Guid.NewGuid();
            await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-18", lateHuman)); await WaitUntil(() => wire.Chats.Values.Any(chat => chat.Context is not null && chat.Context.Contains(lateHuman.ToString())), token);
            var lateVersion = (await Current()).GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-18").GetProperty("version").GetString();
            await Send(client, HttpMethod.Put, address + "/mark", new { discussionId = "d-18", expectedVersion = lateVersion, state = "Done" });
            wire.CompleteAll(); wire.NextMode = "Normal"; var protectedResult = await Wait(client, api, lateHuman, ["Answered"]);
            Check(protectedResult.GetProperty("markApplication").GetString() == "HumanOrNewerMarkPreserved" && (await Current()).GetProperty("marks").GetProperty("d-18").GetProperty("state").GetString() == "Done", "Late human edit was overwritten by AI");
            Check(wire.ForContext(lateHuman).Instructions!.Contains("recommendationSchema 7") && wire.ForContext(lateHuman).Instructions!.Contains("exactly FOUR fields") && wire.ForContext(lateHuman).Instructions!.Contains("independent verdict about the COMMENT"), "Recommendation/relevance contract was not present before input");
            var noExecutor = await Send(client, HttpMethod.Get, address + "/implementations?directory=" + Uri.EscapeDataString(directory) + "&revision=" + await WorktreeFixture.Revision(client, projectId, directory, token));
            Check(!noExecutor.GetProperty("available").GetBoolean() && noExecutor.GetProperty("items").GetArrayLength() == 0 && !string.IsNullOrWhiteSpace(noExecutor.GetProperty("reason").GetString()),
                "Host without assignment bridge must preserve readonly dialogue and explain missing capability");
            await Reject(client, address + "/reviews", new { requestId, discussionId = "d-2", expectedVersion = version, expectedBinding = subscribed.GetProperty("reviewBinding").GetString(), model, variant }, HttpStatusCode.Conflict);
            var previousBinding = Request(await Current(), "d-2", Guid.NewGuid()); var beforeChangedTarget = wire.Creates;
            gitlab.TargetBranch = "changed-parent";
            await Reject(client, address + "/reviews", previousBinding, HttpStatusCode.Conflict);
            Check(wire.Creates == beforeChangedTarget, "A changed MR target admitted an old request even though the discussion text/head stayed the same");
            gitlab.TargetBranch = "main"; await Send(client, HttpMethod.Post, address + "/sync");

            foreach (var diffMode in new[] { "Unavailable", "Limited", "WrongHead" })
            {
                gitlab.DiffMode = diffMode; var id = Guid.NewGuid();
                await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-3", id));
                var blocked = await Wait(client, api, id, ["Blocked"]);
                Check(blocked.GetProperty("contextState").GetString() != "Ready" && blocked.GetProperty("contextWarning").ValueKind == JsonValueKind.String, "Missing/limited Diff became full code evidence");
            }
            gitlab.DiffMode = "Ready";
            foreach (var mode in new[] { "InitialRights", "InitialContract", "InitialModel" })
            {
                wire.NextMode = mode; var id = Guid.NewGuid(); var beforePrompts = wire.Prompts;
                await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-14", id));
                await Wait(client, api, id, ["Failed"]);
                Check(wire.Prompts == beforePrompts, mode + " admitted a prompt before the pre-work guard passed");
            }
            foreach (var (mode, discussion, status) in new[] { ("CreateUnknown", "d-4", "Unknown"), ("BeforeAdmission", "d-5", "Unknown"),
                ("AfterAdmission", "d-6", "Unknown"), ("WrongAddress", "d-7", "Failed"), ("WrongOutcome", "d-8", "Failed"), ("ModelFailure", "d-9", "Failed"), ("Queued", "d-10", "Answered") })
            {
                wire.NextMode = mode; var id = Guid.NewGuid(); var body = Request(await Current(), discussion, id);
                await Send(client, HttpMethod.Post, address + "/reviews", body); var observed = await Wait(client, api, id, [status]);
                var count = wire.Creates; var sent = wire.Prompts;
                await Send(client, HttpMethod.Post, address + "/reviews", body);
                Check(wire.Creates == count && wire.Prompts == sent, mode + " replay duplicated create/prompt");
                if (mode == "CreateUnknown")
                {
                    await Send(client, HttpMethod.Post, address + $"/reviews/{id}/check");
                    await Reject(client, address + "/reviews", Request(await Current(), discussion, Guid.NewGuid()), HttpStatusCode.Conflict);
                    Check(wire.Creates == count && observed.GetProperty("chatId").ValueKind == JsonValueKind.Null, "Unknown create was repeated or assigned a guessed ChatId");
                }
                if (mode == "BeforeAdmission")
                {
                    await Send(client, HttpMethod.Post, address + $"/reviews/{id}/check"); await Wait(client, api, id, ["Unknown"]);
                    Check(wire.Creates == count && wire.Prompts == sent, "Unknown admission was sent a second time");
                }
                if (mode == "AfterAdmission")
                {
                    wire.ForContext(id).Complete = true;
                    await Send(client, HttpMethod.Post, address + $"/reviews/{id}/check"); await Wait(client, api, id, ["Answered"]);
                    Check(wire.Creates == count && wire.Prompts == sent, "Committed native input was resent instead of recovered");
                }
            }
            // A completed-but-unpublished native result must still verify canonical instructions,
            // model, permissions and message attribution when the original session is checked.
            foreach (var hazard in new[] { "contract", "permissions", "model", "foreign", "tool" })
            {
                wire.NextMode = "AfterAdmission"; var id = Guid.NewGuid();
                await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-11", id)); await Wait(client, api, id, ["Unknown"]);
                var chat = wire.ForContext(id); chat.Complete = true;
                chat.ChangedContract = hazard == "contract"; chat.Allow = hazard == "permissions"; chat.ChangedModel = hazard == "model"; chat.Foreign = hazard == "foreign"; chat.Tool = hazard == "tool";
                var count = wire.Creates; var sent = wire.Prompts;
                await Send(client, HttpMethod.Post, address + $"/reviews/{id}/check"); var denied = await Wait(client, api, id, ["Unknown"]);
                Check(denied.GetProperty("reply").ValueKind == JsonValueKind.Null && wire.Creates == count && wire.Prompts == sent, hazard + " was accepted on recovery");
                chat.ChangedContract = chat.Allow = chat.ChangedModel = chat.Foreign = chat.Tool = false;
                await Send(client, HttpMethod.Post, address + $"/reviews/{id}/check"); await Wait(client, api, id, ["Answered"]);
                Check(wire.Creates == count && wire.Prompts == sent, hazard + " reconciliation created another session/input");
            }
            }
            // Stop during a committed input, then resume the actual worker against the same
            // SQLite registry and plugin state. A changed discussion makes its answer historical.
            wire.NextMode = "Hold"; var resumedId = Guid.NewGuid();
            await Send(client, HttpMethod.Post, address + "/reviews", Request(await Current(), "d-12", resumedId));
            await WaitUntil(() => wire.Chats.Values.Any(chat => chat.Context is not null && JsonNode.Parse(chat.Context)?["requestId"]?.GetValue<string>() == resumedId.ToString()), token);
            gitlab.Revision++; await Send(client, HttpMethod.Post, address + "/sync");
            await app.StopAsync(token); var beforeRestartCreates = wire.Creates; var beforeRestartPrompts = wire.Prompts;
            wire.ForContext(resumedId).Complete = true;
            var (restored, restoredCatalog) = Host(true);
            await using (restored)
            using (restoredCatalog)
            {
                await restored.Services.InitializeSessionManagementAsync(token); await restored.StartAsync(token);
                using var restoredHttp = new HttpClient { BaseAddress = new(restored.Urls.Single()) };
                var historical = await Wait(restoredHttp, api, resumedId, ["Answered"]);
                Check(!historical.GetProperty("isCurrent").GetBoolean() && wire.Creates == beforeRestartCreates && wire.Prompts == beforeRestartPrompts, "Restart duplicated admission or assigned an old answer to current code");
                var disabledRequest = Request((await Send(restoredHttp, HttpMethod.Get, api))[0], "d-13", Guid.NewGuid());
                settings.Disabled = true; wire.NextMode = "Normal";
                await Reject(restoredHttp, address + "/reviews", disabledRequest, HttpStatusCode.Forbidden);
                settings.Disabled = false;
                if (args.Contains("--browser"))
                {
                    var start = new ProcessStartInfo("node") { UseShellExecute = false };
                    foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/review-browser.mjs", restored.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
                    using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Review browser failed");
                    var recommendation = new ProcessStartInfo("node") { UseShellExecute = false };
                    foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/recommendation-browser.mjs", restored.Urls.Single(), projectId.ToString(), output }) recommendation.ArgumentList.Add(argument);
                    using var recommendationBrowser = Process.Start(recommendation)!; await recommendationBrowser.WaitForExitAsync(token); Check(recommendationBrowser.ExitCode == 0, "Recommendation browser failed");
                }
                gitlab.DiscussionLimit = 3; await Send(restoredHttp, HttpMethod.Post, address + "/sync");
                var batchView = await Send(restoredHttp, HttpMethod.Get, $"/api/plugins/gitlab-comments/projects/{projectId}/worktree?directory=" + Uri.EscapeDataString(directory));
                var batchRequest = new { requestId = Guid.NewGuid(), directory, expectedWorktreeRevision = worktreeRevision, expectedBinding = batchView.GetProperty("subscription").GetProperty("reviewBinding").GetString(), model, variant, mode = "All" };
                var beforePreview = wire.Creates; var plan = await Send(restoredHttp, HttpMethod.Post, address + "/batches/preview", batchRequest);
                Check(plan.GetProperty("items").GetArrayLength() == 3 && wire.Creates == beforePreview, "Preview launched AI or omitted eligible discussion");
                await Send(restoredHttp, HttpMethod.Post, address + "/batches/preview", batchRequest); Check(wire.Creates == beforePreview, "Preview replay launched AI");
                wire.NextMode = "Hold";
                await Send(restoredHttp, HttpMethod.Post, address + $"/batches/{batchRequest.requestId}/control", new { action = "start" });
                await WaitUntil(() => wire.Creates > beforePreview && wire.Chats.Values.Any(c => c.Mode == "Hold" && c.Context is not null && JsonNode.Parse(c.Context)?["discussionId"]?.GetValue<string>() == "d-1"), token);
                await Send(restoredHttp, HttpMethod.Post, address + $"/batches/{batchRequest.requestId}/control", new { action = "stop" });
                wire.CompleteAll(); wire.NextMode = "Normal";
                var heldReviewId = plan.GetProperty("items")[0].GetProperty("request").GetProperty("requestId").GetGuid(); await Wait(restoredHttp, api, heldReviewId, ["Answered"]);
                var stoppedBatch = (await Send(restoredHttp, HttpMethod.Get, api))[0].GetProperty("batches").EnumerateArray().Single(b => b.GetProperty("id").GetGuid() == batchRequest.requestId);
                Check(stoppedBatch.GetProperty("state").GetString() == "Stopped" && stoppedBatch.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("state").GetString() == "Skipped") == 2 && wire.Creates == beforePreview + 1, "Stop dispatched the remaining queue");
                var remainingRequest = new { requestId = Guid.NewGuid(), directory, expectedWorktreeRevision = worktreeRevision, expectedBinding = batchRequest.expectedBinding, model, variant, mode = "WithoutCurrent" };
                var remaining = await Send(restoredHttp, HttpMethod.Post, address + "/batches/preview", remainingRequest);
                Check(remaining.GetProperty("items").GetArrayLength() == 2, "WithoutCurrent reselected a current analysis");
                await Send(restoredHttp, HttpMethod.Post, address + $"/batches/{remainingRequest.requestId}/control", new { action = "start" });
                foreach (var item in remaining.GetProperty("items").EnumerateArray()) await Wait(restoredHttp, api, item.GetProperty("request").GetProperty("requestId").GetGuid(), ["Answered"]);
                Check(wire.Creates == beforePreview + 3, "Batch duplicated sessions or omitted an item");
                Console.WriteLine("PASS durable batch preview/mode/model, no preview charges, exact replay, stopped remaining queue and current-analysis filtering.");
                await PrivateLifecycleChecks.RunAsync(restored, restoredHttp, packages, projectId, output, token);
                await restored.StopAsync(token);
            }
            Check(gitlab.Requests.All(request => request.Method == "GET" && request.Authenticated), "Review context mutated GitLab or lost authentication");
            Check(!string.Concat(Directory.GetFiles(data, "*.json").Select(File.ReadAllText)).Contains(GitLabFixture.Secret), "Token leaked into durable review jobs");
            await File.WriteAllTextAsync(Path.Combine(output, "review-result.json"), JsonSerializer.Serialize(new { passed = true, actualSessionManagementRegistry = true,
                scriptedAuthenticatedNativeTransport = true, creates = wire.Creates, prompts = wire.Prompts, gitLabWrites = 0,
                checks = args.Contains("--reviews-tail") ? "focused restart/stale result, project disabled, durable batch preview/stop/filtering/replay" : "explicit only, exact model/variant, pinned Diff, no secrets, pre-work/read-back contract, unknown create/admission, queue recovery, attribution/tools/rights/model guards, restart/stale result, human marks preserved" }), token);
            Console.WriteLine((args.Contains("--reviews-tail")
                ? "PASS focused GitLab review tail: initial review, actual SessionManagement restart/stale result, project disable and durable batch preview/stop/filtering/replay. "
                : "PASS GitLab review jobs: actual SessionManagement SQLite/provenance + scripted authenticated wire, explicit sessions, pinned Diff, unknown/recovery/stale/guard checks. ") + output);
        }
        finally { await app.StopAsync(CancellationToken.None); await app.DisposeAsync(); catalog.Dispose(); }

        (WebApplication App, PluginCatalog Catalog) Host(bool workers)
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            if (args.Contains("--research")) builder.Services.AddScoped<IPluginProjectSettings>(_ => new ScopedResearchSettings(settings, concurrency));
            builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture());
            if (args.Contains("--research")) builder.Services.AddSingleton<ModuleContracts.Inbox.IInboxChoiceRequests>(researchInbox);
            builder.Services.AddSessionManagement(database);
            builder.Services.AddGitWorkspaces();
            if (!live) { builder.Services.AddSingleton<ISessionBackend>(wire); builder.Services.AddSingleton<ISessionTransport>(new ReviewFixtureTransport(database, wire)); }
            if (!workers) builder.Services.RemoveAll<IHostedService>();
            var discovered = PluginCatalog.Discover(builder.Services, packages, loggers.CreateLogger("Plugins"));
            var host = builder.Build(); discovered.Map(host); host.MapChatSessionEndpoints();
            host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Review fixture project", fullPath = directory } });
            host.MapGet("/api/projects/{id:guid}/tasks", () => new[] { new { id = Guid.NewGuid(), taskNumber = "FIXTURE-REVIEW", title = "Review fixture", gitLabMergeRequestUrl = mrUrl } });
            host.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/reviewer", name = "Scripted review", providerId = "fixture", variants = new[] { "exact" } } });
            host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
            host.MapGet("/fixture/review-stats", () => new { wire.Creates, wire.Prompts });
            host.MapGet("/fixture/review-debug", () => wire.Chats.Select(pair => new { nativeId = pair.Key, pair.Value.Mode, pair.Value.Complete,
                hasInput = pair.Value.Input is not null, hasQueued = pair.Value.Queued is not null, pair.Value.Prompts, pair.Value.PermissionReads,
                requestId = pair.Value.Context is null ? null : JsonNode.Parse(pair.Value.Context)?["requestId"]?.GetValue<string>() }));
            host.MapPost("/fixture/hold-review", () => { wire.NextMode = "Hold"; return Results.Ok(); });
            host.MapPost("/fixture/complete-review", () => { wire.CompleteAll(); wire.NextMode = "Normal"; return Results.Ok(); });
            host.MapPost("/fixture/recommendation/{mode}", (string mode) => { wire.NextMode = mode; return Results.Ok(); });
            host.MapPost("/fixture/research-tools/{available:bool}", (bool available) => { wire.ToolsUnavailable = !available; return Results.Ok(); });
            host.MapPost("/fixture/research-inbox/{available:bool}", (bool available) => { researchInbox.Unavailable = !available; return Results.Ok(); });
            host.MapPost("/fixture/research-decision/{decision}", async (string decision) =>
            {
                var latest = (await researchInbox.ListAsync(null, token)).Last(); await researchInbox.ReplyAsync(latest.Id, decision, token); return Results.Ok();
            });
            host.MapPost("/fixture/change", () => { gitlab.Revision++; return Results.Ok(); });
            return (host, discovered);
        }
        async Task<JsonElement> Send(HttpClient http, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text);
            using var document = JsonDocument.Parse(text); return document.RootElement.Clone();
        }
        async Task Reject(HttpClient http, string path, object body, HttpStatusCode status)
        {
            using var response = await http.PostAsJsonAsync(path, body, token);
            if (response.IsSuccessStatusCode && path.EndsWith("/reviews", StringComparison.Ordinal) && status == HttpStatusCode.Conflict)
            {
                // Preparation validation now runs after the fast durable receipt.
                using var queued = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                var requestId = queued.RootElement.GetProperty("id").GetGuid(); var beforePrompts = wire.Prompts;
                var failed = await Wait(http, $"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions", requestId, ["Failed", "Stale"]);
                Check(failed.GetProperty("chatId").ValueKind == JsonValueKind.Null && wire.Prompts == beforePrompts, "Deferred preflight failure admitted native input");
                return;
            }
            Check(response.StatusCode == status, "Expected " + status + ": " + await response.Content.ReadAsStringAsync(token));
        }
        async Task<JsonElement> Wait(HttpClient http, string path, Guid requestId, string[] statuses, bool allowResearchWait = false)
        {
            JsonElement last = default;
            for (var attempt = 0; attempt < (live ? 1500 : args.Contains("--research") ? 1000 : 200); attempt++)
            {
                var list = await Send(http, HttpMethod.Get, path);
                var jobs = list.EnumerateArray().SelectMany(item => item.GetProperty("reviews").EnumerateArray()).Where(job => job.GetProperty("id").GetGuid() == requestId).ToArray();
                if (jobs.Length == 1) { last = jobs[0].Clone(); if (statuses.Contains(last.GetProperty("status").GetString()!)) return last; }
                if (args.Contains("--research") && last.ValueKind == JsonValueKind.Object &&
                    (last.GetProperty("status").GetString() == "Failed" || last.GetProperty("status").GetString() == "Unknown" &&
                     !(allowResearchWait && last.TryGetProperty("researchWait", out var wait) && wait.ValueKind == JsonValueKind.Object)) &&
                    !statuses.Contains(last.GetProperty("status").GetString()!))
                    throw new Exception("Research failed before expected state: " + last.GetRawText());
                await Task.Delay(200, token);
            }
            throw new Exception("Review did not reach " + string.Join('/', statuses) + ": " + (last.ValueKind == JsonValueKind.Undefined ? "missing" : last.GetRawText()));
        }
    }
    private static async Task WaitUntil(Func<bool> condition, CancellationToken token)
    { for (var attempt = 0; attempt < 200; attempt++) { if (condition()) return; await Task.Delay(100, token); } throw new Exception("Native review input not observed"); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
