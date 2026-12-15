using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;

internal static class ProtocolFixtures
{
    public static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "protocol-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var registration = Path.Combine(root, "service.json");
        var password = "fixture-a";
        var wrongAuth = false;
        var probes = 0;
        var prompts = new List<JsonObject>();
        var modelChanges = new List<JsonObject>();
        var instructions = new List<JsonObject>();
        var queries = new List<string>();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.Run(async context =>
        {
            var auth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password));
            if (context.Request.Headers.Authorization != auth)
            {
                wrongAuth = true;
                context.Response.StatusCode = 401;
                return;
            }
            var path = context.Request.Path.Value!;
            JsonNode result;
            if (path == "/api/info")
            {
                probes++;
                result = JsonSerializer.SerializeToNode(new { version = "2.2.7", pid = 4242 })!;
            }
            else if (path == "/api/session/ses_fixture/message")
            {
                queries.Add(context.Request.QueryString.Value!);
                var cursor = context.Request.Query["cursor"].ToString();
                Check(cursor.Length == 0 || !context.Request.Query.ContainsKey("order"), "First-page order leaked into cursor request.");
                result = cursor.Length == 0
                    ? JsonNode.Parse("""
                      {"data":[
                        {"id":"msg_migrated","type":"user","text":"Original prompt","time":{"created":1}},
                        {"id":"msg_tool","type":"assistant","time":{"created":2,"completed":3},"finish":"tool-calls",
                         "content":[{"type":"tool","name":"shell","state":{"status":"completed","content":[{"type":"text","text":"fixture output"}]}}]}
                      ],"cursor":{"next":"cursor +/="}}
                      """)!
                    : JsonNode.Parse("""
                       {"data":[
                         {"id":"msg_loaded_instructions","type":"synthetic","text":"Instructions from nested AGENTS.md","metadata":{"instruction":{"paths":["nested/AGENTS.md"]}},"time":{"created":3}},
                         {"id":"msg_old_result","type":"assistant","content":[{"type":"text","text":"old result"}],"time":{"created":4,"completed":5},"finish":"stop"},
                        {"id":"msg_system","type":"system","text":"system note","time":{"created":6}},
                         {"id":"msg_next","type":"user","text":"Next prompt","time":{"created":7}},
                         {"id":"msg_explicit_synthetic","type":"synthetic","text":"Explicit synthetic input","time":{"created":7}},
                        {"id":"msg_error","type":"assistant","content":[],"time":{"created":8},
                          "error":{"type":"APIError","message":"model is not supported","status":404,"response":{"body":"diagnostic body"}}},
                         {"id":"msg_compaction_old","type":"compaction","status":"failed","time":{"created":8},"error":{"type":"compaction.failed","message":"Compaction summary did not match the required template"}},
                         {"id":"msg_idle_error_old","type":"idle","time":{"created":8},"error":{"type":"compaction.failed","message":"Compaction summary did not match the required template"}},
                         {"id":"msg_after_failure","type":"user","text":"Retry","time":{"created":9}},
                         {"id":"msg_retry_ok","type":"assistant","content":[{"type":"text","text":"Recovered"}],"time":{"created":9,"completed":9},"finish":"stop"},
                         {"id":"msg_idle_ok","type":"idle","time":{"created":9}}
                      ],"cursor":{}}
                      """)!;
                if (cursor.Length > 0)
                {
                    Check(cursor == "cursor +/=", "Cursor encoding changed.");
                    foreach (var prompt in prompts)
                    {
                         result["data"]!.AsArray().Add(new JsonObject { ["id"] = prompt["id"]!.DeepClone(), ["type"] = "user", ["text"] = prompt["text"]!.DeepClone(), ["time"] = new JsonObject { ["created"] = 10 } });
                         result["data"]!.AsArray().Add(JsonNode.Parse("""
                             {"id":"msg_sync_instructions","type":"synthetic","text":"Loaded AGENTS.md","metadata":{"instruction":{"paths":["AGENTS.md"]}},"time":{"created":10}}
                             """));
                        if (prompt["id"]!.GetValue<string>() == "msg_compaction_failure")
                        {
                            result["data"]!.AsArray().Add(JsonNode.Parse("""
                                {"id":"msg_compaction_failed","type":"compaction","status":"failed","time":{"created":11},"error":{"type":"compaction.failed","message":"Compaction summary did not match the required template"}}
                                """));
                            result["data"]!.AsArray().Add(JsonNode.Parse("""
                                {"id":"msg_idle_failed","type":"idle","time":{"created":12},"error":{"type":"compaction.failed","message":"Compaction summary did not match the required template"}}
                                """));
                        }
                        else result["data"]!.AsArray().Add(new JsonObject { ["id"] = "answer_" + prompt["id"]!.GetValue<string>(), ["type"] = "assistant", ["time"] = new JsonObject { ["created"] = 11, ["completed"] = 12 }, ["finish"] = "stop", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "{\"ok\":true}" }) });
                    }
                }
            }
            else if (path == "/api/session/ses_fixture/inbox")
                result = JsonNode.Parse("""{"data":[{"id":"msg_queued","type":"user","time":{"created":9},"payload":{"text":"queued context"}}]}""")!;
            else if (path.EndsWith("/model", StringComparison.Ordinal) || path.EndsWith("/todograph", StringComparison.Ordinal) || path.EndsWith("/prompt", StringComparison.Ordinal))
            {
                var body = (await JsonNode.ParseAsync(context.Request.Body))!.AsObject();
                if (path.EndsWith("/model", StringComparison.Ordinal)) modelChanges.Add(body);
                else if (path.EndsWith("/todograph", StringComparison.Ordinal)) instructions.Add(body);
                else prompts.Add(body);
                result = new JsonObject { ["data"] = new JsonObject() };
            }
            else
            {
                context.Response.StatusCode = 404;
                return;
            }
            await context.Response.WriteAsJsonAsync(result);
        });
        await app.StartAsync();
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        async Task Save(int revision)
        {
            await File.WriteAllTextAsync(registration, JsonSerializer.Serialize(new { id = "fixture-" + revision, version = "2.2.7", url, pid = 4242, password }));
            File.SetLastWriteTimeUtc(registration, DateTime.UtcNow.AddSeconds(revision));
        }
        try
        {
            await Save(1);
            using var http = new HttpClient(new OpenCodeV2ProtocolHandler(registration)) { BaseAddress = new Uri("http://logical.invalid/") };
            var messages = (await http.GetFromJsonAsync<JsonArray>("session/ses_fixture/message"))!;
            JsonNode Message(string id) => messages.Single(message => message!["info"]!["id"]!.GetValue<string>() == id)!;
            Check(messages.Count == 11 && queries.Count == 2, "Pagination, terminal idle error, queued input or system filtering failed.");
            Check(Message("msg_old_result")["info"]!["parentID"]!.GetValue<string>() == "msg_migrated", "Loaded instructions stole the result parent across a page boundary.");
            Check(Message("msg_error")["info"]!["parentID"]!.GetValue<string>() == "msg_explicit_synthetic", "Explicit synthetic input did not start its own turn.");
            Check(messages[1]!["parts"]![0]!["tool"]!.GetValue<string>() == "shell" && messages[1]!["parts"]![0]!["state"]!["output"]!.GetValue<string>() == "fixture output", "Tool activity projection failed.");
            var error = Message("msg_error")["info"]!["error"]!;
            Check(error["data"]!["statusCode"]!.GetValue<int>() == 404 && error["data"]!["responseBody"]!.GetValue<string>() == "diagnostic body", "Provider error lost details.");
            Check(Message("msg_idle_error_old")["info"]!["parentID"]!.GetValue<string>() == "msg_explicit_synthetic" &&
                Message("msg_idle_error_old")["info"]!["error"]!["name"]!.GetValue<string>() == "compaction.failed", "Terminal idle error lost its request or details.");
            Check(Message("msg_retry_ok")["info"]!["parentID"]!.GetValue<string>() == "msg_after_failure" &&
                Message("msg_retry_ok")["info"]!["error"] is null && !messages.Any(m => m!["info"]!["id"]!.GetValue<string>() == "msg_idle_ok"), "Old failure poisoned a new successful turn or successful idle was projected.");
            Console.WriteLine("PASS: paginated migrated/new turns, exact parent association, system filtering, tool activity and provider errors");

            using (var duplicate = await http.PostAsJsonAsync("session/ses_fixture/prompt_async", new
            {
                messageID = "msg_queued", model = new { providerID = "fixture", modelID = "model" }, system = "ignored duplicate", parts = new[] { new { type = "text", text = "duplicate" } },
            })) duplicate.EnsureSuccessStatusCode();
            Check(prompts.Count == 0 && modelChanges.Count == 0 && instructions.Count == 0, "Queued prompt was duplicated or mutated model/instructions.");
            Console.WriteLine("PASS: queued input idempotence precedes every prompt/config mutation");

            var payload = new
            {
                messageID = "msg_sync", model = new { providerID = "fixture", modelID = "model" }, variant = "high", system = "fixture instructions",
                parts = new object[] { new { type = "text", text = "Return JSON" }, new { type = "file", url = "data:image/png;base64,AA==", filename = "fixture.png", mime = "image/png" } },
            };
            var answer = (await (await http.PostAsJsonAsync("session/ses_fixture/message", payload)).Content.ReadFromJsonAsync<JsonObject>())!;
            Check(answer["info"]!["parentID"]!.GetValue<string>() == "msg_sync", "Synchronous consumer received the wrong turn.");
            using (var duplicate = await http.PostAsJsonAsync("session/ses_fixture/prompt_async", payload)) duplicate.EnsureSuccessStatusCode();
            Check(prompts.Count == 1 && modelChanges.Count == 1 && instructions.Count == 1, "Persisted prompt was duplicated.");
            Check(modelChanges[0]["model"]!["id"]!.GetValue<string>() == "model" && modelChanges[0]["model"]!["variant"]!.GetValue<string>() == "high", "Model translation failed.");
            Check(prompts[0]["files"]![0]!["uri"]!.GetValue<string>() == "data:image/png;base64,AA==" && prompts[0]["files"]![0]!["name"]!.GetValue<string>() == "fixture.png", "Attachment translation failed.");
            Console.WriteLine("PASS: synchronous result consumer, persisted prompt idempotence, model/variant/instructions and attachment URI/name");

            password = "fixture-b";
            await Save(2);
            using (var response = await http.GetAsync("session/ses_fixture/message")) response.EnsureSuccessStatusCode();
            Check(probes == 2 && !wrongAuth, "Registration rotation did not reauthenticate.");
            using (var missing = await http.GetAsync("session/ses_missing")) Check(missing.StatusCode == HttpStatusCode.NotFound, "Native HTTP failure was hidden.");
            Check(OpenCodeChatLinks.FromStored("http://localhost:4096/server/old/session/ses_original") == "/api/opencode/chat/ses_original", "Stored chat link was not projected.");
            Console.WriteLine("PASS: password/registration rotation, native HTTP status and persisted v1 chat-link projection");

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var feedbackHttp = new HttpClient(new OpenCodeV2ProtocolHandler(registration));
            var agents = new OpenCodeTextAgentSessions(feedbackHttp, Options.Create(new OpenCodeServerOptions()), app.Environment);
            try
            {
                await agents.AnswerAsync(new ProcessDto(Guid.NewGuid(), "Ошибка свёртки", false, "fixture/model", null, null, []),
                    "ses_fixture", "msg_compaction_failure", "Fixture", "Return JSON", deadline.Token);
                throw new Exception("Feedback agent accepted a failed compaction as a successful answer.");
            }
            catch (InvalidOperationException failure) when (failure.Message.Contains("compaction.failed") && failure.Message.Contains("required template"))
            { Console.WriteLine("PASS: native compaction/idle failure WITHOUT assistant terminates feedback-agent polling with the exact error; older errors do not affect new turns."); }
        }
        finally
        {
            await app.StopAsync();
            Directory.Delete(root, true);
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
