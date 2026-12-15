using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TodoGraph.Api.OpenCode;

sealed record WireButton(string Label, string Payload);
sealed record WireMessage(string Text, WireButton[][] Rows);

sealed class VkTransport : HttpMessageHandler
{
    private long updateId;
    private long messageId = 10000;
    private readonly List<JsonElement> updates = [];
    private readonly Dictionary<string, long> sentIds = [];
    public ConcurrentDictionary<long, WireMessage> Messages { get; } = [];
    public int Calls { get; private set; }
    public bool FailAuth { get; set; }
    public int FailureCode { get; set; }
    public string? FailureMethod { get; set; }
    public bool FailNextPrompt { get; set; }
    public bool FailNextSendAfterAccept { get; set; }
    public bool FailNextEdit { get; set; }
    public HashSet<long> Uneditable { get; } = [];
    public int FailLongPoll { get; set; }

    public long Text(string text, long? replyTo = null, long peer = 100, long user = 100, long group = 123, string? payload = null)
    {
        lock (updates)
        {
            updates.Add(JsonSerializer.SerializeToElement(new { type = "message_new", group_id = group,
                @object = new { message = new { id = 0, conversation_message_id = ++updateId, peer_id = peer, from_id = user, @out = 0,
                    text, payload, reply_message = replyTo is { } id ? new { id = 0, conversation_message_id = id } : null } } }));
            return updateId;
        }
    }
    public long Button(long message, string label, bool prefix = false, long peer = 100, long user = 100) =>
        RawButton(Messages[message].Rows.SelectMany(row => row).Single(button => prefix ? button.Label.StartsWith(label) : button.Label == label).Payload, peer, user);
    public long RawButton(string payload, long peer = 100, long user = 100) => Text("Button label is not an answer", peer: peer, user: user, payload: payload);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        if (request.Method == HttpMethod.Get)
        {
            if (request.RequestUri!.Host != "lp.vk.com") throw new InvalidOperationException("Unexpected Long Poll host.");
            var query = Parse(request.RequestUri.Query.TrimStart('?'));
            if (query["act"] != "a_check" || query["key"] != "secret-key") throw new InvalidOperationException("Bad Long Poll request.");
            lock (updates)
            {
                if (FailLongPoll != 0) { var failure = FailLongPoll; FailLongPoll = 0; return Ok(new { failed = failure, ts = updateId.ToString() }); }
                var ts = long.Parse(query["ts"]);
                return Ok(new { ts = updateId.ToString(), updates = updates.Where((_, index) => index >= ts).ToArray() });
            }
        }
        var form = Parse(await request.Content!.ReadAsStringAsync(ct));
        if (request.RequestUri!.Query.Length != 0 || form["v"] != "5.199" || !form.ContainsKey("access_token")) throw new InvalidOperationException("Credentials/protocol mismatch.");
        if (FailAuth || FailureCode != 0 && (FailureMethod is null || FailureMethod == request.RequestUri.Segments.Last()))
            return Ok(new { error = new { error_code = FailureCode != 0 ? FailureCode : 5, error_msg = form["access_token"],
                request_params = new[] { new { key = "access_token", value = form["access_token"] } } } });
        object result;
        switch (request.RequestUri.Segments.Last())
        {
            case "groups.getById": result = new { groups = new[] { new { id = 123, name = "Тестовое сообщество с длинным русским названием для проверки переноса" } } }; break;
            case "groups.getLongPollServer": result = new { server = "https://lp.vk.com/wh123", key = "secret-key", ts = updateId.ToString() }; break;
            case "messages.send":
                if (form.ContainsKey("peer_id") || form["peer_ids"] != "100") throw new InvalidOperationException("Expected personal recipient and cmid response mode.");
                if (sentIds.TryGetValue(form["random_id"], out var existing)) return Ok(new { response = new[] { new { peer_id = 100, message_id = 0, conversation_message_id = existing } } });
                var message = ReadMessage(form);
                if (FailNextPrompt && message.Rows.Length > 0) { FailNextPrompt = false; return Error(); }
                Messages[++messageId] = message;
                sentIds[form["random_id"]] = messageId;
                if (FailNextSendAfterAccept) { FailNextSendAfterAccept = false; return Error(); }
                result = new[] { new { peer_id = 100, message_id = 0, conversation_message_id = messageId } }; break;
            case "messages.edit":
                if (form.ContainsKey("message_id") || form["peer_id"] != "100") throw new InvalidOperationException("Expected cmid edit mode.");
                var target = long.Parse(form["cmid"]);
                if (Uneditable.Contains(target)) return Ok(new { error = new { error_code = 909 } });
                Messages[target] = ReadMessage(form);
                if (FailNextEdit) { FailNextEdit = false; return Error(); }
                result = 1; break;
            default: throw new InvalidOperationException("Unexpected VK method.");
        }
        return Ok(new { response = result });
    }
    private static WireMessage ReadMessage(Dictionary<string, string> form)
    {
        var text = form["message"];
        if (text.Length > 4096) throw new InvalidOperationException("VK message too long.");
        using var keyboard = JsonDocument.Parse(form["keyboard"]);
        var rows = keyboard.RootElement.GetProperty("buttons").EnumerateArray().Select(row => row.EnumerateArray().Select(button =>
        {
            var action = button.GetProperty("action");
            var label = action.GetProperty("label").GetString()!;
            if (action.GetProperty("type").GetString() != "text" || label.Length > 40) throw new InvalidOperationException("Invalid VK button.");
            return new WireButton(label, action.GetProperty("payload").GetString()!);
        }).ToArray()).ToArray();
        if (rows.Length > 6 || rows.Any(row => row.Length > 5) || rows.Length > 0 && !keyboard.RootElement.GetProperty("inline").GetBoolean()) throw new InvalidOperationException("Invalid inline keyboard dimensions.");
        return new(text, rows);
    }
    private static Dictionary<string, string> Parse(string input) => input.Split('&').Select(part => part.Split('=', 2))
        .ToDictionary(parts => WebUtility.UrlDecode(parts[0]), parts => WebUtility.UrlDecode(parts[1]));
    private static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static HttpResponseMessage Error() => new(HttpStatusCode.ServiceUnavailable) { Content = JsonContent.Create(new { error = new { error_code = 10 } }) };
}

sealed class NativeTransport(string directory) : HttpMessageHandler
{
    public Dictionary<string, OpenCodeQuestionRequest> Questions { get; } = [];
    public Dictionary<string, OpenCodePermissionRequest> Permissions { get; } = [];
    public ConcurrentBag<(string Path, JsonElement Json)> Replies { get; } = [];
    public bool FailNextReply { get; set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        object result;
        if (request.Method == HttpMethod.Post)
        {
            if (FailNextReply) { FailNextReply = false; throw new HttpRequestException("Fixture connection lost"); }
            var id = path.Split('/')[2];
            using var body = JsonDocument.Parse(request.Content is not null ? await request.Content.ReadAsStringAsync(ct) : "{}");
            Replies.Add((path, body.RootElement.Clone()));
            if (path.StartsWith("/permission")) Permissions.Remove(id); else Questions.Remove(id);
            result = true;
        }
        else result = path switch
        {
            "/project" => new[] { new { id = "fixture", worktree = directory, sandboxes = Array.Empty<string>() } },
            "/permission" => Permissions.Values.ToArray(), "/question" => Questions.Values.ToArray(),
            "/session/ses_native" => new { id = "ses_native", title = "Native task", directory },
            _ => throw new InvalidOperationException($"Unexpected OpenCode path {path}."),
        };
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
    }
}
