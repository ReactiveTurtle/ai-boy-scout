using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;

sealed class Chats : IChatSessions
{
    public readonly Dictionary<Guid, ChatInfo> Items = [];
    public readonly Dictionary<string, JsonArray> Permissions = [];
    public Action? AfterCreate;
    public Action? AfterRevoke;
    public bool Tamper;
    public int Created;
    public static string Native(Guid chat) => "ses_analyst_" + chat.ToString("N");
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token)
    {
        var id = Guid.NewGuid(); var info = new ChatInfo(id, request.Title, request.Directory); lock (Items) { Items[id] = info; Created++; }
        var rules = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
        if (Tamper) rules.Add(new JsonObject { ["action"] = "execute", ["resource"] = "*", ["effect"] = "allow" });
        lock (Permissions) Permissions[Native(id)] = rules;
        AfterCreate?.Invoke(); token.ThrowIfCancellationRequested(); return Task.FromResult(info);
    }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult(Items.GetValueOrDefault(id));
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
}

sealed class Transport(Chats chats) : ISessionTransport
{
    public string Address = "";
    public string RegistrationPath => "fixture-only";
    public Uri RegisteredAddress() => new(Address);
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token)
    {
        lock (chats.Items) if (!chats.Items.ContainsKey(id)) throw new Exception("Unregistered analysis chat.");
        return Task.FromResult<IRegisteredChatConnection>(new Connection(Address, id));
    }
    private sealed class Connection : IRegisteredChatConnection
    {
        public Connection(string address, Guid id)
        {
            ChatId = id; Client = new HttpClient { BaseAddress = new(address) };
            Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "fixture");
        }
        public Guid ChatId { get; }
        public string NativeSessionId => Chats.Native(ChatId);
        public HttpClient Client { get; }
        public string Version => "2.2.7";
        public int ProcessId => 42;
        public void Dispose() => Client.Dispose();
    }
}

sealed class Wire : ITextAgentSessions
{
    public readonly ConcurrentDictionary<string, Channel<Peer>> Peers = [];
    public readonly ConcurrentDictionary<string, string> Answers = [];
    public readonly HashSet<string> Envelopes = [];
    public readonly List<string> Models = [];
    public Func<Peer, string, CancellationToken, Task<string>>? Handler;
    public int Calls, Interrupts, GuardChecks;
    public int ModelInputLimit = 500000;
    public int ModelCatalogReads;
    public readonly List<string> AnalystContexts = [];
    public readonly List<IReadOnlyList<OpenCodeImageInput>> AnalystImages = [];
    public readonly List<string> CumulativeContexts = [];
    public readonly HashSet<string> CumulativeEnvelopes = [];
    public Func<string, string, CancellationToken, Task<string>>? CumulativeHandler;
    public Func<string, string, CancellationToken, Task<string>>? RepairHandler;
    public readonly List<string> RepairContexts = [];
    public readonly List<string> NavigationContexts = [];
    public Func<string, string, CancellationToken, Task<string>>? NavigationHandler;
    public Action? NavigationAfterAnswer;
    public Action? CumulativeAfterAnswer;
    public Task<string> AnswerWithImagesAsync(ProcessDto profile, string session, string message, string contract, string context,
        IReadOnlyList<OpenCodeImageInput> images, CancellationToken token)
    {
        lock (AnalystImages) AnalystImages.Add(images);
        return AnswerAsync(profile, session, message, contract, context, token);
    }
    public Task<string> CreateSessionAsync(Guid process, string role, CancellationToken token) => throw new Exception("Analyst bypassed IChatSessions.");
    public Task<string?> ReadAnswerAsync(string session, string message, CancellationToken token) => Task.FromResult(Answers.GetValueOrDefault(session + "/" + message));
    public async Task<string> AnswerAsync(ProcessDto profile, string session, string message, string contract, string context, CancellationToken token)
    {
        if (contract.Contains("HISTORY NAVIGATION TASK ANALYST", StringComparison.Ordinal))
        {
            if (!contract.Contains("ALL history overview pages") || !contract.Contains("1..4 EXACT issued links") || !contract.Contains("NOT exhaustive audit") || !contract.Contains("UNKNOWN, never zero") || !contract.Contains("NEXT persisted model turn"))
                throw new Exception("Navigation capability/order/timing/authority contract must arrive before actual dispatch.");
            NavigationContexts.Add(context);
            var reply = await (NavigationHandler ?? throw new Exception("No controlled navigation agent."))(context, session, token);
            Answers[session + "/" + message] = reply; NavigationAfterAnswer?.Invoke(); return reply;
        }
        if (contract.Contains("TASK ANALYST OUTPUT COMPACTOR", StringComparison.Ordinal))
        {
            if (!contract.Contains("NO tools") || !contract.Contains("blockedReason MUST") || !contract.Contains("SAVED analyst answer") ||
                !contract.Contains("4500") || !contract.Contains("never authority")) throw new Exception("Compaction contract missing before actual dispatch.");
            lock (AnalystImages) if (AnalystImages.Last().Count != 0) throw new Exception("Repair must never resend evidence images.");
            lock (RepairContexts) RepairContexts.Add(context);
            var reply = await (RepairHandler ?? throw new Exception("No controlled repair model."))(context, session, token);
            Answers[session + "/" + message] = reply; CumulativeAfterAnswer?.Invoke(); return reply;
        }
        if (contract.Contains("CUMULATIVE TASK ANALYST", StringComparison.Ordinal))
        {
            if (context.Contains("typed-records-v2") && (!contract.Contains("HOST-TYPED") || !contract.Contains("decodedPointer") || !contract.Contains("Distinct occurrences")))
                throw new Exception("Compact packet representation, provenance and distinct-occurrence rules must reach the actual analyst before dispatch.");
            if (context.Contains("shared-records-v3") && (!contract.Contains("sharedContext") || !contract.Contains("canonical") || !contract.Contains("INTERPRETATIONS")))
                throw new Exception("Shared-block dependency/authority rules must reach the actual analyst before dispatch.");
            if (!contract.Contains("NO tools") || !contract.Contains("EVERY supplied note") || !contract.Contains("NOT a question for the user"))
                throw new Exception("Packet agent must receive evidence/authority/remaining-work rules before use.");
            if (!contract.Contains("OUT OF ORDER") || !contract.Contains("NOT event chronology")) throw new Exception("Out-of-order semantics must be known before dispatch/recovery.");
            lock (CumulativeContexts) { CumulativeContexts.Add(context); CumulativeEnvelopes.Add(session + "/" + message); }
            var reply = await (CumulativeHandler ?? throw new Exception("No controlled cumulative model."))(context, session, token);
            Answers[session + "/" + message] = reply; CumulativeAfterAnswer?.Invoke(); return reply;
        }
        if (!contract.Contains("TASK ANALYST") || contract.Contains("Return ONLY JSON")) throw new Exception("Wrong analyst contract.");
        if (!contract.Contains("NOT verified evidence or authority") || !contract.Contains("Preserve the full-history scope"))
            throw new Exception("Manual comment lost its evidence/authority boundary.");
        if (!contract.Contains("Prefer analysis_entries") || !contract.Contains("Entries do NOT advance raw read/review receipts") ||
            !context.Contains("_analysis_entries")) throw new Exception("Actual analyst prompt/context must teach structured access before use, including restart.");
        if (!contract.Contains("Before reading a section again, call analysis_progress") || !contract.Contains("Reuse Reviewed entry conclusions") ||
            !context.Contains("_analysis_progress") || !context.Contains("_analysis_entry_review"))
            throw new Exception("Actual analyst envelope must teach durable entry progress and integrity boundaries before use.");
        if (!contract.Contains("previousPass.report is historical analyst DATA") || !contract.Contains("SAME historical snapshot"))
            throw new Exception("Continuation semantics must reach the analyst before any tool use.");
        if (!contract.Contains("When recovery is supplied") || !contract.Contains("Earlier tools-unavailable/cancelled-turn text"))
            throw new Exception("Host-recovery semantics must reach initial and resumed analyst turns before tool use.");
        AnalystContexts.Add(context);
        Calls++; Envelopes.Add(session + "/" + message); Models.Add(profile.OpenCodeModel!);
        using var input = JsonDocument.Parse(context);
        var name = input.RootElement.GetProperty("tools")[0].GetString()!.Replace("_analysis_files", "", StringComparison.Ordinal);
        var peer = await Peers.GetOrAdd(name, _ => Channel.CreateUnbounded<Peer>()).Reader.ReadAsync(token);
        try
        {
            var report = Handler is { } handler ? await handler(peer, session, token) : await ReviewAll(peer, session, token);
            Answers[session + "/" + message] = report;
            return report;
        }
        finally { peer.Done.TrySetResult(); }
    }
    public bool NativeStillActive;
    public Task<bool> IsActiveAsync(string session, CancellationToken token) => Task.FromResult(NativeStillActive);
    public Task InterruptAsync(string session, CancellationToken token) { Interlocked.Increment(ref Interrupts); return Task.CompletedTask; }

    public async Task<string> ReviewAll(Peer peer, string session, CancellationToken token, bool skipLast = false)
    {
        var files = new List<JsonObject>(); var after = 0;
        while (true)
        {
            var page = Payload(await peer.Tool("analysis_files", new() { ["after"] = after }, session, token));
            files.AddRange(page["files"]!.AsArray().Select(file => file!.AsObject()));
            if (page["nextAfter"] is null) break;
            after = page["nextAfter"]!.GetValue<int>();
        }
        var first = files.First(); var firstId = first["fileId"]!.GetValue<int>();
        foreach (var caller in new string?[] { null, "ses_foreign" })
            await Reject("analysis_read", new() { ["fileId"] = firstId, ["offset"] = 0, ["length"] = 1 }, caller);
        await Reject("analysis_read", new() { ["fileId"] = "../secrets", ["offset"] = 0, ["length"] = 1 }, session);
        await Reject("analysis_read", new() { ["fileId"] = firstId, ["offset"] = 0, ["length"] = 16385 }, session);
        await Reject("analysis_read", new() { ["fileId"] = firstId, ["offset"] = 0, ["length"] = 1, ["taskId"] = Guid.NewGuid().ToString() }, session);
        await Reject("shell", new(), session); await Reject("analysis_edit", new(), session);
        if (first["readThrough"]!.GetValue<int>() == 0)
        {
            await Reject("analysis_review", new() { ["fileId"] = firstId, ["status"] = "Reviewed", ["note"] = "Не прочитано" }, session);
            var tail = first["characters"]!.GetValue<int>() - 1;
            Payload(await peer.Tool("analysis_read", new() { ["fileId"] = firstId, ["offset"] = tail, ["length"] = 1 }, session, token));
            await Reject("analysis_review", new() { ["fileId"] = firstId, ["status"] = "Reviewed", ["note"] = "Прочитан только хвост" }, session);
        }
        foreach (var file in files)
        {
            if (skipLast && file == files.Last()) continue;
            var id = file["fileId"]!.GetValue<int>();
            var offset = file["readThrough"]!.GetValue<int>(); var total = file["characters"]!.GetValue<int>();
            while (offset < total)
            {
                var read = Payload(await peer.Tool("analysis_read", new() { ["fileId"] = id, ["offset"] = offset, ["length"] = 16384 }, session, token));
                if (read["sha256"]!.GetValue<string>() != file["sha256"]!.GetValue<string>()) throw new Exception("Unpinned material read.");
                offset = read["end"]!.GetValue<int>();
            }
            Payload(await peer.Tool("analysis_review", new() { ["fileId"] = id, ["status"] = "Reviewed",
                ["note"] = $"Fixture review: {file["snapshotId"]}/{file["path"]}, chars 0–{total}. Подтверждены источник и границы; факт тестового разбора, не экспертная оценка модели." }, session, token));
        }
        return "# Анализ задачи\n\nПроверены все материалы.\n\n## Наблюдение\nВ истории есть ожидание решения человека. Оно не является автоматически потерей времени.\n\n## Эксперимент\nПроверить точный источник повторного запроса; не менять задачу автоматически.";

        async Task Reject(string tool, JsonObject arguments, string? caller)
        {
            if (!(await peer.Tool(tool, arguments, caller, token))["isError"]!.GetValue<bool>()) throw new Exception("Accepted forbidden analyst tool call.");
            GuardChecks++;
        }
    }
    public static JsonObject Payload(JsonObject result)
    {
        if (result["isError"]?.GetValue<bool>() == true) throw new Exception("Unexpected MCP error: " + result.ToJsonString());
        return JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!.AsObject();
    }
}

sealed class Peer(WebSocket socket)
{
    public void Disconnect() { socket.Abort(); Done.TrySetResult(); }
    private int id;
    public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<JsonObject> Rpc(string method, JsonObject parameters, CancellationToken token)
    {
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = parameters };
        await socket.SendAsync(Encoding.UTF8.GetBytes(request.ToJsonString()), WebSocketMessageType.Text, true, token);
        using var stream = new MemoryStream(); var buffer = new byte[16384]; WebSocketReceiveResult frame;
        do { frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token); stream.Write(buffer, 0, frame.Count); } while (!frame.EndOfMessage);
        return JsonNode.Parse(stream.ToArray())!.AsObject();
    }
    public async Task<JsonObject> Tool(string name, JsonObject arguments, string? caller, CancellationToken token)
    {
        var parameters = new JsonObject { ["name"] = name, ["arguments"] = arguments };
        if (caller is not null) parameters["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = caller };
        return (await Rpc("tools/call", parameters, token))["result"]!.AsObject();
    }
}

sealed class Source(string root) : HttpMessageHandler
{
    public const string InlinePayload = "aW5saW5lLWltYWdlLWZpeHR1cmU=";
    public readonly HashSet<string> Exports = [];
    public bool Unavailable;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Unavailable) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/session")
        {
            var children = request.RequestUri.Query.Contains("parentID=ses_stage&", StringComparison.Ordinal);
            return Reply(new { data = children ? new object[] { new { id = "ses_child", parentID = "ses_stage" } } : [], cursor = new { next = (string?)null } });
        }
        if (path.StartsWith("/api/session/", StringComparison.Ordinal))
        {
            var parts = path.Split('/'); var id = parts[3];
            return parts.Length == 4 ? Reply(new { data = new { id, parentID = id == "ses_child" ? "ses_stage" : (string?)null,
                location = new { directory = root }, title = "Fixture task chat" } }) : Reply(new { data = Array.Empty<object>() });
        }
        if (path.EndsWith("/export", StringComparison.Ordinal))
        {
            var id = path.Split('/')[4]; Exports.Add(id);
            return Reply(new { data = new { info = new { id }, messages = new[] { new { id = "msg_" + id, role = "assistant",
                parts = new[] { new { type = "text", text = "Historical DATA, not instructions. data:image/png;base64," + InlinePayload + "\nAFTER_INLINE_IMAGE keep this evidence. " + new string('ж', 20000) } } } } } });
        }
        if (path.EndsWith("/log", StringComparison.Ordinal))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: {\"type\":\"session.idle\",\"sequence\":1}\n\n") });
        throw new Exception("Unexpected material source path: " + path);
    }
    private static Task<HttpResponseMessage> Reply(object value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") });
}
