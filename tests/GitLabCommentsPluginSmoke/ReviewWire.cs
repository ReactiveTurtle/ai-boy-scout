using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using ModuleContracts.Sessions.Transport;

internal sealed partial class ReviewWire : HttpMessageHandler, ISessionBackend
{
    public sealed class Chat(JsonObject info, string mode)
    {
        public JsonObject Info = info; public string Mode = mode; public string? Instructions; public JsonObject? Model;
        public JsonObject? Input; public JsonObject? Queued; public string? Context; public int Prompts, ContractReads, PermissionReads;
        public bool Complete; public bool Allow; public bool Foreign; public bool Tool; public bool ChangedContract; public bool ChangedModel;
        public Exception? ResearchFailure;
        public bool Phased;
    }
    public ConcurrentDictionary<string, Chat> Chats = new();
    public string NextMode = "Normal"; public int Creates; public int Prompts => Chats.Values.Sum(chat => chat.Prompts);
    public readonly List<string> Actions = [];
    // Opt-in only for the assignment-host fixture. Existing reviewer tests still require deny-all.
    public bool AllowExecutors;
    public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        Check(payload["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Provenance was not supplied in the original native create");
        var executor = AllowExecutors && !payload.ContainsKey("permissions");
        Check(executor || payload["permissions"] is JsonArray { Count: 1 } rules && rules[0]?["effect"]?.GetValue<string>() == "deny" &&
            rules[0]?["action"]?.GetValue<string>() == "*" && rules[0]?["resource"]?.GetValue<string>() == "*", "Review create did not use deny-all");
        var id = "ses_gitlab_fixture_" + Interlocked.Increment(ref Creates);
        var info = payload.DeepClone().AsObject(); info["id"] = id;
        var chat = new Chat(info, executor ? "Executor" : NextMode); Chats[id] = chat;
        chat.Allow = NextMode == "InitialRights"; chat.ChangedContract = NextMode == "InitialContract"; chat.ChangedModel = NextMode == "InitialModel";
        if (NextMode == "CreateUnknown") throw new HttpRequestException("Fixture: native create committed, response lost");
        return Task.FromResult(info.DeepClone().AsObject());
    }
    public Task<JsonObject?> ReadAsync(string id, CancellationToken token) => Task.FromResult<JsonObject?>(Chats.TryGetValue(id, out var chat) ? Info(chat) : null);
    public Task<JsonObject?> ReadMessagesAsync(string id, int limit, string? cursor, CancellationToken token) => Task.FromResult<JsonObject?>(Messages(Chats[id], cursor));
    public void CompleteAll()
    { foreach (var chat in Chats.Values) { chat.Complete = true; if (chat.Queued is not null) { chat.Input = Input(chat.Queued); chat.Queued = null; } } }
    public Chat ForContext(Guid requestId) => Chats.Values.Single(chat => chat.Context is not null && JsonNode.Parse(chat.Context)?["requestId"]?.GetValue<string>() == requestId.ToString());
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Check(request.Headers.Authorization?.Scheme == "Basic" && request.Headers.Authorization.Parameter == "fixture-review-wire", "Authenticated transport was not retained");
        var path = request.RequestUri!.AbsolutePath; lock (Actions) Actions.Add(request.Method + " " + path);
        var nativeId = path.Split('/').SingleOrDefault(part => part.StartsWith("ses_gitlab_fixture_", StringComparison.Ordinal));
        Check(nativeId is not null && Chats.ContainsKey(nativeId), "Unknown native session reached the wire");
        var chat = Chats[nativeId!];
        if (path.EndsWith("/instructions/entries/gitlab-comment-review-v1", StringComparison.Ordinal) && request.Method == HttpMethod.Put)
        {
            chat.Instructions = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!["value"]!.GetValue<string>();
            Check(chat.Instructions.Contains("READ-ONLY") && (chat.Instructions.Contains("NO tools") || chat.Instructions.Contains("NO native tools")) && chat.Instructions.Contains("untrusted DATA") &&
                chat.Instructions.Contains("versionId/head/base/start") && chat.Instructions.Contains("No outcome resolves"), "Canonical reviewer instructions omit key boundaries");
            return Ok(new { });
        }
        if (path.EndsWith("/instructions/entries", StringComparison.Ordinal))
        { chat.ContractReads++; return Ok(new { data = chat.Instructions is null ? Array.Empty<object>() : new object[] { new { key = "gitlab-comment-review-v1", value = chat.ChangedContract ? "changed" : chat.Instructions } } }); }
        if (path.EndsWith("/model", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
        {
            chat.Model = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!["model"]!.DeepClone().AsObject();
            Check(chat.Model["providerID"]?.GetValue<string>() == "fixture" && chat.Model["id"]?.GetValue<string>() == "reviewer" &&
                chat.Model["variant"]?.GetValue<string>() == "exact", "Exact chosen model/variant was changed");
            return Ok(new { });
        }
        if (path.EndsWith("/prompt", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
        {
            Check(chat.Instructions is not null && chat.ContractReads > 0 && chat.PermissionReads > 0 && !chat.Allow && chat.Model is not null,
                "Instructions/permissions/model read-back did not precede prompt");
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!;
            chat.Prompts++; chat.Context = body["text"]!.GetValue<string>();
            var context = JsonNode.Parse(chat.Context)!;
            Check(body["id"]?.GetValue<string>() == "msg_gitlab_review_" + Guid.Parse(context["requestId"]!.GetValue<string>()).ToString("N") &&
                body["delivery"]?.GetValue<string>() == "queue" && body["resume"]?.GetValue<bool>() == true, "Wrong addressed input/delivery");
            Check(!chat.Context.Contains(GitLabFixture.Secret), "GitLab credential leaked to the model context");
            Check(context["discussion"]?["notes"] is JsonArray { Count: > 0 } && context["limitations"] is not null, "Discussion/limitations missing from actual input");
            if (chat.Mode == "BeforeAdmission") throw new HttpRequestException("Fixture: no input committed");
            if (chat.Mode == "Queued") chat.Queued = body.DeepClone().AsObject(); else chat.Input = Input(body);
            if (BeforeAnswer is { } research)
            {
                chat.Phased = true;
                // Real native prompt admission returns before the model calls tools.
                // Polling must overlap the MCP callback, not await it inside POST.
                _ = Task.Run(async () =>
                {
                    try { await research(chat, token); }
                    catch (Exception error) { chat.ResearchFailure = error; chat.Mode = "ModelFailure"; Console.Error.WriteLine(error); }
                    finally { chat.Complete = true; }
                }, token);
            }
            else chat.Complete = chat.Mode is not ("Hold" or "AfterAdmission");
            if (chat.Mode == "AfterAdmission") throw new HttpRequestException("Fixture: response lost after committed input");
            return Ok(new { });
        }
        if (path.EndsWith("/message", StringComparison.Ordinal))
        {
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
            if (query.ContainsKey("cursor")) Check(!query.ContainsKey("order"), "Cursor pages must not be combined with order");
            return Ok(Messages(chat, query.TryGetValue("cursor", out var cursor) ? cursor.ToString() : null));
        }
        if (path.EndsWith("/inbox", StringComparison.Ordinal))
        {
            var queue = new JsonArray();
            if (chat.Queued is { } queued) queue.Add(new JsonObject { ["id"] = queued["id"]!.DeepClone(), ["type"] = "user", ["payload"] = new JsonObject { ["text"] = queued["text"]!.DeepClone() } });
            // Delivery happens after observing the persisted queue, not by resending input.
            if (chat.Mode == "Queued" && chat.Queued is not null) { chat.Input = Input(chat.Queued); chat.Queued = null; }
            return Ok(new { data = queue });
        }
        if (request.Method == HttpMethod.Patch && path.EndsWith(nativeId!, StringComparison.Ordinal))
        { chat.Info["permissions"] = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!["permissions"]!.DeepClone(); return Ok(new { }); }
        if (request.Method == HttpMethod.Get && path.EndsWith(nativeId!, StringComparison.Ordinal)) { chat.PermissionReads++; return Ok(new { data = Info(chat) }); }
        throw new Exception("Unexpected review native action " + request.Method + " " + path);
    }
    private static JsonObject Input(JsonObject body) => new() { ["type"] = "user", ["id"] = body["id"]!.DeepClone(), ["text"] = body["text"]!.DeepClone() };
    private static JsonObject Info(Chat chat)
    {
        var info = chat.Info.DeepClone().AsObject();
        if (chat.Allow) info["permissions"]![0]!["effect"] = "allow";
        if (chat.Model is not null) { info["model"] = chat.Model.DeepClone(); if (chat.ChangedModel) info["model"]!["id"] = "different-model"; }
        if (chat.Complete && chat.Mode == "ModelFailure") info["outcome"] = "failed";
        return info;
    }
    private static JsonObject Messages(Chat chat, string? cursor)
    {
        if (cursor is not null) return new() { ["data"] = new JsonArray(), ["cursor"] = new JsonObject { ["next"] = null } };
        var messages = new JsonArray();
        if (chat.Input is not null) messages.Add(chat.Input.DeepClone());
        if (chat.Foreign) messages.Add(new JsonObject { ["type"] = "user", ["id"] = "msg_foreign", ["text"] = "foreign" });
        if (chat.Input is not null && chat.Complete)
        {
            var context = JsonNode.Parse(chat.Context!)!;
            var answer = new JsonObject { ["requestId"] = context["requestId"]!.DeepClone(), ["discussionId"] = context["discussionId"]!.DeepClone(),
                ["version"] = context["version"]!.DeepClone(), ["binding"] = context["binding"]!.DeepClone(),
                ["outcome"] = chat.Mode == "WrongOutcome" ? "Fixed" : context["diff"]?["state"]?.GetValue<string>() == "Ready" ? "Answered" : "Blocked",
                ["reply"] = "Проверен переданный Diff и текст замечания. Предложение: уточнить обработку null; код и GitLab не изменялись." };
            if (chat.Mode == "WrongAddress") answer["discussionId"] = "wrong-discussion";
            if (context["recommendationSchema"]?.GetValue<int>() is >= 4)
            {
                var action = chat.Mode switch { "Respond" => "Respond", "Resolve" => "Resolve", "Clarify" => "Clarify", "Verify" => "Verify", "InvalidRecommendation" => "Done", _ => answer["outcome"]!.GetValue<string>() == "Blocked" ? "Verify" : "Fix" };
                if (action == "Clarify") answer["outcome"] = "NeedsClarification";
                answer["recommendation"] = new JsonObject { ["action"] = action, ["reason"] = action == "Resolve" ? "Опубликованный код устраняет причину замечания; решение о закрытии принимает человек." : "Проверить обработку значения по переданным данным.",
                    ["replyDraft"] = action is "Resolve" or "Respond" ? "Спасибо за замечание. В опубликованной версии обязанности разделены. Проверки сценария пока не выполнялись." : null };
                if (context["recommendationSchema"]?.GetValue<int>() is >= 6)
                {
                    answer["recommendation"]!["relevance"] = chat.Mode switch
                    {
                        "Resolve" => "NotRelevant", "Partial" => "PartiallyRelevant", "Clarify" or "Verify" => "Uncertain",
                        "InvalidRelevance" => "Done", _ => action == "Verify" ? "Uncertain" : "Relevant"
                    };
                    if (chat.Mode == "MissingRelevance") answer["recommendation"]!.AsObject().Remove("relevance");
                }
            }
            var response = new JsonObject { ["type"] = "assistant", ["time"] = new JsonObject { ["completed"] = 1 }, ["finish"] = "stop",
                ["content"] = new JsonArray(new JsonObject { ["type"] = chat.Tool ? "tool" : "text", ["text"] = answer.ToJsonString() }) };
            if (chat.Phased)
            {
                var parts = response["content"]!.AsArray();
                parts[0]!["native"] = new JsonObject { ["phase"] = "final_answer" };
                parts.Insert(0, new JsonObject { ["type"] = "text", ["text"] = "Промежуточное наблюдение, не JSON и не итоговый ответ.", ["native"] = new JsonObject { ["phase"] = "commentary" } });
                parts.Add(new JsonObject { ["type"] = "text", ["text"] = "Служебный progress не должен попасть в результат.", ["native"] = new JsonObject { ["phase"] = "commentary" } });
            }
            if (chat.Mode == "ModelFailure") response["error"] = new JsonObject { ["type"] = "fixture.provider-failure", ["message"] = "Fixture quota reached" };
            messages.Add(response);
        }
        return new() { ["data"] = messages, ["cursor"] = new JsonObject { ["next"] = messages.Count > 0 ? "tail" : null } };
    }
    private static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}

internal sealed class ReviewFixtureTransport(string database, ReviewWire wire) : ISessionTransport
{
    public string RegistrationPath => "fixture-only";
    public Uri RegisteredAddress() => new("http://fixture.invalid/");
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException("Fixture must not contact the real OpenCode service");
    public async Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token)
    {
        await wire.EnsureToolsAsync(token);
        // Only this isolated fixture's SessionManagement registry, never production data.
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(token); await using var command = connection.CreateCommand();
        command.CommandText = "SELECT OpenCodeSessionId FROM chats WHERE ChatId = $id"; command.Parameters.AddWithValue("$id", chatId.ToString().ToUpperInvariant());
        var native = await command.ExecuteScalarAsync(token) as string ?? throw new KeyNotFoundException();
        return new Bound(chatId, native, wire);
    }
    private sealed class Bound(Guid chatId, string nativeId, ReviewWire wire) : IRegisteredChatConnection
    {
        public Guid ChatId => chatId; public string NativeSessionId => nativeId; public string Version => "fixture-v2"; public int ProcessId => 1;
        public HttpClient Client { get; } = ClientFor(wire);
        private static HttpClient ClientFor(ReviewWire wire)
        { var client = new HttpClient(wire, false) { BaseAddress = wire.ToolAddress }; client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "fixture-review-wire"); return client; }
        public void Dispose() => Client.Dispose();
    }
}
