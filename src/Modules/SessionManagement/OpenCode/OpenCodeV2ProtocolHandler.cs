using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace SessionManagement.OpenCode;

/// <summary>
/// Native v2 wire protocol projected onto TodoGraph's existing internal message/Inbox DTOs.
/// Old-looking request paths are internal operations only; no v1 server is contacted.
/// </summary>
public sealed class OpenCodeV2ProtocolHandler(string registrationPath) : HttpMessageHandler
{
    private readonly SemaphoreSlim discovery = new(1);
    private OpenCodeSharedServiceConnection? connection;
    private readonly List<OpenCodeSharedServiceConnection> retiredConnections = [];
    private DateTime registrationTime;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        OpenCodeSharedServiceConnection shared;
        try { shared = await ConnectAsync(token); }
        catch (InvalidOperationException error) { throw new HttpRequestException("OpenCode v2 shared service is unavailable.", error); }
        var path = request.RequestUri!.AbsolutePath.Trim('/');
        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        var directory = query.TryGetValue("directory", out var dir) ? dir.ToString() : null;
        var locationQuery = directory is null ? "" : "?location[directory]=" + Uri.EscapeDataString(directory);
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(token))!.AsObject();
        var segments = path.Split('/');
        try
        {
            if (path == "global/event")
                return await shared.Client.GetAsync("api/event?types=permission.asked&types=permission.replied&types=form.created&types=form.replied&types=form.cancelled&types=session.deleted",
                    HttpCompletionOption.ResponseHeadersRead, token);
            if (path == "provider") return Json(await ModelsAsync(shared.Client, locationQuery, token));
            if (path == "project")
            {
                var projects = (await GetAsync(shared.Client, "api/project", token)).AsArray();
                var references = new JsonArray(projects.Select(p => (JsonNode)new JsonObject
                {
                    ["id"] = p!["id"]!.DeepClone(), ["worktree"] = p["canonical"]!.DeepClone(),
                    ["sandboxes"] = p["sandboxes"]?.DeepClone() ?? new JsonArray(),
                }).ToArray());
                // Native pending requests are Location-scoped, including non-repository sessions.
                // Project canonical roots alone miss a session opened in a subfolder or home directory.
                foreach (var location in (await GetAsync(shared.Client, "api/debug/location", token)).AsArray())
                    references.Add(new JsonObject { ["id"] = location!["project"]?["id"]?.DeepClone() ?? JsonValue.Create("location:" + Text(location, "directory")),
                        ["worktree"] = location["directory"]!.DeepClone(), ["sandboxes"] = new JsonArray() });
                return Json(references);
            }
            if (path == "permission" || path == "question")
            {
                var native = (await GetAsync(shared.Client, (path == "permission" ? "api/permission/request" : "api/form") + locationQuery, token))["data"]!.AsArray();
                return Json(path == "permission" ? Permissions(native) : Questions(native));
            }
            if (segments[0] is "question" or "permission" && segments.Length == 3)
            {
                var identity = DecodeRequest(Uri.UnescapeDataString(segments[1]));
                var sessionPath = "api/session/" + Escape(identity.Session);
                if (segments[0] == "permission")
                    await SendAsync(shared.Client, HttpMethod.Post, sessionPath + "/permission/" + Escape(identity.Id) + "/reply",
                        new JsonObject { ["decision"] = body!["reply"]!.DeepClone() }, token);
                else if (segments[2] == "reject")
                    await SendAsync(shared.Client, HttpMethod.Delete, sessionPath + "/form/" + Escape(identity.Id), null, token);
                else
                {
                    var form = (await GetAsync(shared.Client, sessionPath + "/form/" + Escape(identity.Id), token))["data"]!;
                    var fields = form["fields"]!.AsArray();
                    var answers = body!["answers"]!.AsArray();
                    if (fields.Count != answers.Count) throw new InvalidOperationException("OpenCode form fields changed; refresh the question.");
                    var answer = new JsonObject();
                    for (var i = 0; i < fields.Count; i++)
                    {
                        var values = answers[i]!.AsArray();
                        var options = fields[i]!["options"]?.AsArray();
                        string Value(JsonNode? value)
                        {
                            var label = value!.GetValue<string>();
                            return options?.FirstOrDefault(o => Text(o!, "label") == label)?["value"]?.GetValue<string>() ?? label;
                        }
                        answer[Text(fields[i]!, "key")] = Text(fields[i]!, "type") == "multiselect"
                            ? new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(Value(v))).ToArray())
                            : JsonValue.Create(values.Count == 0 ? "" : Value(values[0]));
                    }
                    await SendAsync(shared.Client, HttpMethod.Post, sessionPath + "/form/" + Escape(identity.Id) + "/reply",
                        new JsonObject { ["answer"] = answer }, token);
                }
                return Json(JsonValue.Create(true)!);
            }
            if (path == "session/status")
            {
                var active = (await GetAsync(shared.Client, "api/session/active", token))["data"]!.AsObject();
                var statuses = new JsonObject();
                foreach (var item in active) statuses[item.Key] = new JsonObject { ["type"] = "busy" };
                return Json(statuses);
            }
            if (path == "session")
            {
                if (request.Method == HttpMethod.Post)
                {
                    var payload = SessionCreatePayload(body!, directory);
                    var result = await SendAsync(shared.Client, HttpMethod.Post, "api/session", payload, token);
                    return Json(Session(result!["data"]!));
                }
                var listQuery = "?limit=100&order=desc";
                foreach (var name in new[] { "directory", "search" })
                    if (query.TryGetValue(name, out var value)) listQuery += "&" + name + "=" + Uri.EscapeDataString(value.ToString());
                var sessions = await PagesAsync(shared.Client, "api/session" + listQuery, token);
                return Json(new JsonArray(sessions.Select(s => Session(s!)).ToArray()));
            }
            if (segments[0] != "session" || segments.Length < 2)
                throw new NotSupportedException("Unmapped TodoGraph OpenCode operation: " + path);
            var sessionId = Uri.UnescapeDataString(segments[1]);
            var api = "api/session/" + Escape(sessionId);
            if (segments.Length == 2)
            {
                if (request.Method == HttpMethod.Delete)
                {
                    await SendAsync(shared.Client, HttpMethod.Delete, api, null, token);
                    return Json(JsonValue.Create(true)!);
                }
                if (request.Method == HttpMethod.Patch)
                {
                    await SendAsync(shared.Client, HttpMethod.Patch, api, body, token);
                    return Json(JsonValue.Create(true)!);
                }
                return Json(Session((await GetAsync(shared.Client, api, token))["data"]!));
            }
            if (segments[2] == "children")
            {
                var children = await PagesAsync(shared.Client, "api/session?parentID=" + Escape(sessionId) + "&limit=100&order=desc", token);
                return Json(new JsonArray(children.Select(s => Session(s!)).ToArray()));
            }
            if (segments[2] == "abort")
            {
                await SendAsync(shared.Client, HttpMethod.Post, api + "/interrupt?resume=false", null, token);
                return Json(JsonValue.Create(true)!); // Idle is also a successful stop; no new execution is resumed.
            }
            if (segments[2] == "message" && request.Method == HttpMethod.Get)
            {
                var messages = await MessagesAsync(shared.Client, api, token);
                if (query.TryGetValue("limit", out var limit) && int.TryParse(limit, out var count))
                    messages = new JsonArray(messages.TakeLast(count).Select(m => m!.DeepClone()).ToArray());
                return Json(messages);
            }
            if (segments[2] is "message" or "prompt_async" && request.Method == HttpMethod.Post)
            {
                var promptId = body!["messageID"]?.GetValue<string>() ?? "msg_todograph_" + Guid.NewGuid().ToString("N");
                // Reconcile both projected and queued input before any model/config mutation.
                var existing = await MessagesAsync(shared.Client, api, token);
                if (!existing.Any(m => Text(m!["info"]!, "id") == promptId))
                {
                    if (body["model"] is { } model)
                        await SendAsync(shared.Client, HttpMethod.Post, api + "/model", new JsonObject { ["model"] = Model(model, body["variant"]) }, token);
                    if (body["system"] is { } system)
                        await SendAsync(shared.Client, HttpMethod.Put,
                            "api/experimental/session/" + Escape(sessionId) + "/instructions/entries/todograph",
                            new JsonObject { ["value"] = system.DeepClone() }, token);
                    if (body["tools"] is JsonObject tools)
                    {
                        var saved = (await GetAsync(shared.Client, api, token))["data"]!["permissions"]?.AsArray().DeepClone().AsArray() ?? new JsonArray();
                        foreach (var tool in tools)
                            saved.Add(new JsonObject { ["action"] = Action(tool.Key), ["resource"] = "*", ["effect"] = tool.Value!.GetValue<bool>() ? "allow" : "deny" });
                        await SendAsync(shared.Client, HttpMethod.Patch, api, new JsonObject { ["permissions"] = saved }, token);
                    }
                    var parts = body["parts"]!.AsArray();
                    var files = new JsonArray(parts.Where(p => Text(p!, "type") == "file").Select(p => (JsonNode)new JsonObject
                    {
                        ["uri"] = p!["url"]!.DeepClone(), ["name"] = p["filename"]?.DeepClone(),
                    }).ToArray());
                    var payload = new JsonObject
                    {
                        ["id"] = promptId,
                        ["text"] = string.Join("\n", parts.Where(p => Text(p!, "type") == "text").Select(p => Text(p!, "text"))),
                        ["files"] = files, ["resume"] = body["noReply"]?.GetValue<bool>() != true,
                        ["delivery"] = "queue",
                    };
                    await SendAsync(shared.Client, HttpMethod.Post, api + "/prompt", payload, token);
                }
                if (segments[2] == "prompt_async" || body["noReply"]?.GetValue<bool>() == true)
                    return Json(JsonValue.Create(true)!);
                // Two existing consumers intentionally wait synchronously for a completed answer.
                while (true)
                {
                    var messages = await MessagesAsync(shared.Client, api, token);
                    var answer = messages.LastOrDefault(m => Text(m!["info"]!, "parentID") == promptId);
                    if (answer?["info"]?["time"]?["completed"] is not null && Text(answer["info"]!, "finish") != "tool-calls")
                        return Json(answer.DeepClone());
                    if (answer?["info"]?["error"] is not null) return Json(answer.DeepClone());
                    await Task.Delay(500, token);
                }
            }
            throw new NotSupportedException("Unmapped TodoGraph OpenCode operation: " + path);
        }
        catch (NativeHttpException error)
        {
            return new HttpResponseMessage(error.StatusCode) { Content = JsonContent.Create(new { message = error.Message }) };
        }
    }

    private async Task<OpenCodeSharedServiceConnection> ConnectAsync(CancellationToken token)
    {
        await discovery.WaitAsync(token);
        try
        {
            var changed = File.GetLastWriteTimeUtc(registrationPath);
            if (connection is not null && changed == registrationTime) return connection;
            var next = await OpenCodeSharedServiceConnection.ConnectAsync(registrationPath, token);
            // Other requests (including the Inbox stream) may still be using the previous client.
            // Keep it alive until this factory-owned handler is disposed.
            if (connection is not null) retiredConnections.Add(connection);
            connection = next;
            registrationTime = changed;
            return next;
        }
        finally { discovery.Release(); }
    }

    internal static JsonArray ProjectMessages(JsonArray timeline)
    {
        var projected = new JsonArray();
        string? parent = null;
        foreach (var item in timeline)
        {
            var message = item!;
            var type = Text(message, "type");
            // Execution can fail during compaction, before any assistant message exists.
            // Only idle is terminal: an intermediate compaction failure may still be recovered.
            var terminalError = type == "idle" && message["error"] is not null;
            if (type is not ("user" or "synthetic" or "assistant") && !terminalError) continue;
            var info = new JsonObject { ["id"] = message["id"]!.DeepClone(), ["role"] = type == "assistant" || terminalError ? "assistant" : "user", ["time"] = message["time"]!.DeepClone() };
            var parts = new JsonArray();
            if (type == "assistant" || terminalError)
            {
                info["parentID"] = parent;
                info["finish"] = message["finish"]?.DeepClone();
                if (message["error"] is { } error) info["error"] = new JsonObject
                {
                    ["name"] = error["type"]?.DeepClone(), ["data"] = new JsonObject
                    {
                        ["message"] = error["message"]?.DeepClone(), ["statusCode"] = error["status"]?.DeepClone(),
                        ["responseBody"] = error["response"]?["body"]?.DeepClone(),
                    },
                };
                foreach (var content in message["content"]?.AsArray() ?? [])
                {
                    var part = content!.DeepClone();
                    if (Text(part, "type") == "tool")
                    {
                        part["tool"] = part["name"]?.DeepClone();
                        var state = part["state"]!;
                        if (state["content"] is JsonArray output)
                            state["output"] = string.Join("\n", output.Where(p => Text(p!, "type") == "text").Select(p => Text(p!, "text")));
                    }
                    parts.Add(part);
                }
            }
            else
            {
                // Loading nested AGENTS.md injects instructions inside the current turn, not a new request.
                if (type != "synthetic" || message["metadata"]?["instruction"] is null)
                    parent = Text(message, "id");
                parts.Add(new JsonObject { ["type"] = "text", ["text"] = message["text"]?.DeepClone() });
            }
            projected.Add(new JsonObject { ["info"] = info, ["parts"] = parts });
        }
        return projected;
    }

    private static async Task<JsonArray> MessagesAsync(HttpClient client, string api, CancellationToken token)
    {
        var timeline = await PagesAsync(client, api + "/message?limit=100&order=asc", token);
        var messages = ProjectMessages(timeline);
        var pending = (await GetAsync(client, api + "/inbox", token))["data"]!.AsArray();
        foreach (var input in pending.Where(p => Text(p!, "type") is "user" or "synthetic"))
        {
            if (messages.Any(m => Text(m!["info"]!, "id") == Text(input!, "id"))) continue;
            messages.Add(new JsonObject
            {
                ["info"] = new JsonObject { ["id"] = input!["id"]!.DeepClone(), ["role"] = "user", ["time"] = input["time"]!.DeepClone() },
                ["parts"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = input["payload"]?["text"]?.DeepClone() }),
            });
        }
        return messages;
    }

    private static async Task<JsonArray> PagesAsync(HttpClient client, string path, CancellationToken token)
    {
        var all = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var nextPath = path;
        while (true)
        {
            var page = await GetAsync(client, nextPath, token);
            foreach (var item in page["data"]!.AsArray()) all.Add(item!.DeepClone());
            var cursor = page["cursor"]?["next"]?.GetValue<string>();
            if (cursor is null) return all;
            if (!seen.Add(cursor)) throw new InvalidOperationException("OpenCode returned a repeated pagination cursor.");
            var baseUri = new Uri("http://opencode.local/" + path);
            var query = QueryHelpers.ParseQuery(baseUri.Query).Where(kv => kv.Key is not ("order" or "cursor"))
                .ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
            query["cursor"] = cursor;
            nextPath = QueryHelpers.AddQueryString(baseUri.AbsolutePath.TrimStart('/'), query!);
        }
    }

    internal static JsonObject SessionCreatePayload(JsonObject body, string? directory)
    {
        var payload = new JsonObject { ["title"] = body["title"]?.DeepClone() };
        if (directory is not null) payload["location"] = new JsonObject { ["directory"] = directory };
        if (body["parentID"] is { } parent) payload["parentID"] = parent.DeepClone();
        if (body["model"] is { } model) payload["model"] = Model(model, null);
        if (body["permission"] is { } rules) payload["permissions"] = Rules(rules.AsArray());
        return payload;
    }

    internal static JsonNode Session(JsonNode native)
    {
        var session = native.DeepClone();
        session["directory"] = native["location"]!["directory"]!.DeepClone();
        return session;
    }

    private static JsonObject Model(JsonNode model, JsonNode? variant)
    {
        var value = new JsonObject { ["providerID"] = model["providerID"]!.DeepClone(), ["id"] = (model["id"] ?? model["modelID"])!.DeepClone() };
        if ((variant ?? model["variant"]) is { } selected) value["variant"] = selected.DeepClone();
        return value;
    }

    private static string Action(string action) => action switch { "bash" => "shell", "task" => "subagent", "write" or "apply_patch" or "patch" => "edit", "list" => "read", _ => action };
    private static JsonArray Rules(JsonArray rules) => new(rules.Select(rule => (JsonNode)new JsonObject
    {
        ["action"] = Action(Text(rule!, "permission")), ["resource"] = rule!["pattern"]!.DeepClone(), ["effect"] = rule["action"]!.DeepClone(),
    }).ToArray());

    private static JsonArray Permissions(JsonArray requests) => new(requests.Select(p => (JsonNode)new JsonObject
    {
        ["id"] = EncodeRequest(Text(p!, "sessionID"), Text(p!, "id")), ["sessionID"] = p!["sessionID"]!.DeepClone(),
        ["permission"] = p["action"]!.DeepClone(), ["patterns"] = p["resources"]!.DeepClone(), ["always"] = p["save"]?.DeepClone() ?? new JsonArray(),
        ["metadata"] = p["metadata"]?.DeepClone() ?? new JsonObject(), ["tool"] = p["source"] is { } source
            ? new JsonObject { ["messageID"] = source["messageID"]?.DeepClone(), ["callID"] = source["id"]?.DeepClone() }
            : new JsonObject { ["messageID"] = "", ["callID"] = "" },
    }).ToArray());

    private static JsonArray Questions(JsonArray forms) => new(forms.Where(f => Text(f!["metadata"] ?? new JsonObject(), "kind") == "question").Select(f => (JsonNode)new JsonObject
    {
        ["id"] = EncodeRequest(Text(f!, "sessionID"), Text(f!, "id")), ["sessionID"] = f!["sessionID"]!.DeepClone(),
        ["questions"] = new JsonArray(f["fields"]!.AsArray().Select(field => (JsonNode)new JsonObject
        {
            ["header"] = field!["title"]?.DeepClone() ?? JsonValue.Create("Вопрос"),
            ["question"] = field["description"]?.DeepClone() ?? field["title"]?.DeepClone(),
            ["multiple"] = Text(field, "type") == "multiselect", ["custom"] = field["custom"]?.DeepClone() ?? JsonValue.Create(true),
            ["options"] = new JsonArray((field["options"]?.AsArray() ?? []).Select(option => (JsonNode)new JsonObject
            {
                ["label"] = option!["label"]!.DeepClone(), ["description"] = option["description"]?.DeepClone() ?? JsonValue.Create(""),
            }).ToArray()),
        }).ToArray()),
    }).ToArray());

    private static async Task<JsonObject> ModelsAsync(HttpClient client, string query, CancellationToken token)
    {
        var models = (await GetAsync(client, "api/model" + query, token))["data"]!.AsArray();
        var enabled = models.Where(m => m!["enabled"]!.GetValue<bool>() && Text(m, "type") == "chat").ToArray();
        var providers = new JsonArray();
        foreach (var group in enabled.GroupBy(m => Text(m!, "providerID")))
        {
            var entries = new JsonObject();
            foreach (var model in group)
            {
                var variants = new JsonObject();
                foreach (var variant in model!["variants"]!.AsArray()) variants[Text(variant!, "id")] = new JsonObject();
                entries[Text(model, "id")] = new JsonObject { ["name"] = model["name"]!.DeepClone(), ["status"] = model["status"]!.DeepClone(), ["variants"] = variants };
            }
            providers.Add(new JsonObject { ["id"] = group.Key, ["models"] = entries });
        }
        return new JsonObject { ["all"] = providers, ["connected"] = new JsonArray(enabled.Select(m => Text(m!, "providerID")).Distinct().Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()) };
    }

    private static string EncodeRequest(string session, string id) => "v2_" + WebEncoders.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(session + "\n" + id));
    private static (string Session, string Id) DecodeRequest(string value)
    {
        if (!value.StartsWith("v2_", StringComparison.Ordinal)) throw new ArgumentException("Refresh the migrated OpenCode request before replying.");
        var parts = System.Text.Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(value[3..])).Split('\n');
        if (parts.Length != 2 || !parts[0].StartsWith("ses", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(parts[1]))
            throw new ArgumentException("Invalid OpenCode request identity.");
        return (parts[0], parts[1]);
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
    private static string Text(JsonNode node, string key) => node[key]?.GetValue<string>() ?? "";
    private static HttpResponseMessage Json(JsonNode node) => new(HttpStatusCode.OK) { Content = JsonContent.Create(node) };
    private static Task<JsonNode> GetAsync(HttpClient client, string path, CancellationToken token) => ReadAsync(client, HttpMethod.Get, path, null, token);
    private static async Task<JsonNode?> SendAsync(HttpClient client, HttpMethod method, string path, JsonNode? body, CancellationToken token) =>
        await ReadAsync(client, method, path, body, token);
    private static async Task<JsonNode> ReadAsync(HttpClient client, HttpMethod method, string path, JsonNode? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) throw new NativeHttpException(response.StatusCode);
        if (response.StatusCode == HttpStatusCode.NoContent) return JsonValue.Create(true)!;
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token)) ?? throw new InvalidOperationException("OpenCode returned empty JSON.");
    }
    private sealed class NativeHttpException(HttpStatusCode statusCode) : Exception("OpenCode v2 request failed: " + (int)statusCode)
    {
        public HttpStatusCode StatusCode { get; } = statusCode;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            connection?.Dispose();
            foreach (var retired in retiredConnections) retired.Dispose();
            discovery.Dispose();
        }
        base.Dispose(disposing);
    }
}
