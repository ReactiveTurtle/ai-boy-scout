using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions.Transport;
using ModuleContracts.Sessions;
using Microsoft.Extensions.DependencyInjection;
using SessionManagement;
using TodoGraph.GitChangesPlugin;

internal static class ReviewNativeChecks
{
    public static async Task RunAsync(CancellationToken token)
    {
        var wire = new Wire(); var transport = new Transport(wire); var agent = new NativeReviewFixture(transport);
        var chat = Guid.NewGuid(); var item = Guid.NewGuid(); var comment = Guid.NewGuid();
        wire.Comment = comment;
        var answer = await agent.ReplyAsync(chat, item, comment, "fixture/reviewer", "test", "context", false, token);
        Check(answer.CommentId == comment && wire.Prompts == 1 && wire.Instructions == RepositoryReviewAgent.Contract, "Read-back contract before prompt and addressed answer");
        await agent.ReplyAsync(chat, item, comment, "fixture/reviewer", "test", "context", true, token);
        Check(wire.Prompts == 1, "Recovery reads saved input, never resubmits");
        wire.Instructions = "changed";
        await Reject(() => agent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", true, token));
        wire.Instructions = RepositoryReviewAgent.Contract; wire.Allow = true;
        await Reject(() => agent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", true, token));
        wire.Allow = false; wire.Input = null; wire.Reads = 0;
        await Reject(() => agent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", true, token));
        Check(wire.Prompts == 1, "Unknown admission does not send again");
        wire.Queued = true; wire.Reads = 0;
        await agent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", true, token);
        Check(wire.Prompts == 1, "Queued payload.text is recovered without duplicate");
        wire.Input = new JsonObject { ["id"] = "msg_foreign", ["type"] = "user", ["text"] = "foreign" };
        await Reject(() => agent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", true, token));
        await Reject(() => Task.FromResult(RepositoryReviewAgent.Parse(JsonSerializer.Serialize(new { commentId = Guid.NewGuid(), outcome = "Answered", reply = "Wrong ID" }), comment)));
        await Reject(() => Task.FromResult(RepositoryReviewAgent.Parse(JsonSerializer.Serialize(new { commentId = comment, outcome = "Fixed", reply = "False mutation" }), comment)));
        var parentWire = new Wire { Comment = comment, ExpectedContract = RepositoryReviewAgent.Contract + "\n" + RepositoryReviewAgent.ParentContract };
        var parentAgent = new NativeReviewFixture(new Transport(parentWire));
        var parentContext = JsonSerializer.Serialize(new { original = new { target = new { comparison = "Parent", baseRef = "refs/heads/main", baseCommit = "captured-fork" } } });
        await parentAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, parentContext, false, token);
        Check(parentWire.Instructions == parentWire.ExpectedContract && parentWire.Prompts == 1, "Parent comparison guidance is read back before first prompt, not just documented");
        await parentAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, parentContext, true, token);
        Check(parentWire.Prompts == 1, "Recovered Parent uses same addressed context/contract, never resends");
        parentWire.Instructions = RepositoryReviewAgent.Contract;
        await Reject(() => parentAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, parentContext, true, token));
        foreach (var comparison in new[] { "Parent", "Unstaged" })
        {
            var expected = RepositoryReviewAgent.Contract + (comparison == "Parent" ? "\n" + RepositoryReviewAgent.ParentContract : "") + "\n" + RepositoryReviewAgent.RangeContract;
            var rangeWire = new Wire { Comment = comment, ExpectedContract = expected };
            var rangeAgent = new NativeReviewFixture(new Transport(rangeWire));
            var context = JsonSerializer.Serialize(new { original = new { target = new { comparison, line = new { side = "New", number = 3, endNumber = 5, text = "first\nmiddle\nlast" } } } });
            await rangeAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, context, false, token);
            Check(rangeWire.Instructions == expected && rangeWire.Prompts == 1, "Range guidance read back before prompt: " + comparison);
            await rangeAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, context, true, token);
            Check(rangeWire.Prompts == 1, "Range recovery never resends");
            rangeWire.Instructions = expected.Replace("\n" + RepositoryReviewAgent.RangeContract, "");
            await Reject(() => rangeAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, context, true, token));
        }
        foreach (var comparison in new[] { "Parent", "Unstaged" })
        {
            var expected = RepositoryReviewAgent.Contract + (comparison == "Parent" ? "\n" + RepositoryReviewAgent.ParentContract : "") +
                "\n" + RepositoryReviewAgent.ConversationContract + "\n" + RepositoryReviewAgent.RangeContract;
            var discussionWire = new Wire { Comment = comment, ExpectedContract = expected };
            var discussionAgent = new NativeReviewFixture(new Transport(discussionWire));
            var context = JsonSerializer.Serialize(new { original = new { target = new { comparison, line = new { side = "New", number = 3, endNumber = 5 } } },
                conversation = new[] { new { replySequence = 7, quotedAiReply = "Предложение ИИ, не поручение", humanAction = "Reply", humanText = "Уточнить предложение" } } });
            await discussionAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, context, false, token);
            Check(discussionWire.Instructions == expected && discussionWire.Prompts == 1, "Conversation/provenance instructions read back before first prompt: " + comparison);
            await discussionAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, context, true, token);
            Check(discussionWire.Prompts == 1, "Conversation recovery reuses the same input and contract");
            discussionWire.Instructions = expected.Replace("\n" + RepositoryReviewAgent.ConversationContract, "");
            await Reject(() => discussionAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, context, true, token));
        }
        var failureWire = new Wire { Comment = comment, ModelFailure = true };
        var failureAgent = new NativeReviewFixture(new Transport(failureWire));
        await Reject(() => failureAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", false, token));
        Check(failureWire.Prompts == 1 && failureWire.Interrupts == 1, "Owned native failure awaits opt-in interrupt without replacement input/session");
        await Reject(() => failureAgent.ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", true, token));
        Check(failureWire.Prompts == 1 && failureWire.Interrupts == 2, "Failed saved-input recovery stays addressed and never resubmits");
        var defaultWire = new Wire { Comment = comment, ModelFailure = true };
        await Reject(() => new NativeReviewFixture(new Transport(defaultWire), interruptOnFailure: false).ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", false, token));
        Check(defaultWire.Interrupts == 0, "Shared read-only seam defaults to no automatic interruption");
        var foreignWire = new Wire { Comment = comment, Input = new() { ["id"] = "msg_foreign", ["type"] = "user", ["text"] = "foreign" } };
        await Reject(() => new NativeReviewFixture(new Transport(foreignWire)).ReplyAsync(chat, item, comment, "fixture/reviewer", null, "context", false, token));
        Check(foreignWire.Prompts == 0 && foreignWire.Interrupts == 0, "Foreign input is neither replaced nor interrupted");
        var boundaryWire = new Wire { Comment = comment }; var boundaryAgent = new NativeReviewFixture(new Transport(boundaryWire));
        var longModel = "fixture/" + new string('m', 248); var longVariant = new string('v', 128);
        await boundaryAgent.ReplyAsync(chat, item, comment, longModel, longVariant, "context", false, token);
        await boundaryAgent.ReplyAsync(chat, item, comment, longModel, longVariant, "context", true, token);
        Check(boundaryWire.Prompts == 1, "256-character model and 128-character variant remain supported on submit/recovery");
        await Reject(() => boundaryAgent.ReplyAsync(chat, item, comment, longModel + "m", longVariant, "context", false, token));
        await Reject(() => boundaryAgent.ReplyAsync(chat, item, comment, longModel, longVariant + "v", "context", false, token));
        boundaryWire.Model!["id"] = "changed-model";
        await Reject(() => boundaryAgent.ReplyAsync(chat, item, comment, longModel, longVariant, "context", true, token));
        Check(boundaryWire.Prompts == 1 && boundaryWire.Interrupts == 0, "Invalid or changed profile cannot submit/recover/interrupt another run");
        Check(!new ReadOnlyChatRunRequest(chat, Directory, "worktree-review", RepositoryReviewAgent.Contract, "msg_fixture", "context", "fixture/reviewer", null, true).InterruptOnFailure,
            "Shared request interruption is opt-in by default");
        Console.WriteLine("PASS: actual SessionManagement IReadOnlyChatRuns over authenticated controlled wire; owner instruction/parse contract; Parent/range/conversation read-back, deny-all, queued/saved reconciliation, no unknown resend, addressed failure interruption.");
    }
    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException) { return; }
        throw new Exception("Native guard accepted invalid state");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    // Compose the public request like the owning runner; never recreate a native
    // transport adapter in the plugin/test. DI resolves SessionManagement's real implementation.
    private sealed class NativeReviewFixture(ISessionTransport transport, bool interruptOnFailure = true)
    {
        public async Task<RepositoryReviewAnswer> ReplyAsync(Guid chatId, Guid itemId, Guid commentId, string model, string? variant, string context, bool recoverOnly, CancellationToken token)
        {
            var services = new ServiceCollection().AddLogging().AddSessionManagement(Path.GetFullPath("artifacts/repository-review-wire/sessions.sqlite"));
            services.AddSingleton<ISessionTransport>(transport); services.AddSingleton<IChatSessions>(new RegisteredChats());
            await using var provider = services.BuildServiceProvider(); await using var scope = provider.CreateAsyncScope();
            var text = await scope.ServiceProvider.GetRequiredService<IReadOnlyChatRuns>().RunAsync(new(chatId, Directory, "worktree-review", RepositoryReviewAgent.InstructionsFor(context),
                "msg_worktree_review_" + itemId.ToString("N"), context, model, variant, !recoverOnly) { InterruptOnFailure = interruptOnFailure },
                () => Task.CompletedTask, () => Task.CompletedTask, token);
            return RepositoryReviewAgent.Parse(text, commentId);
        }
    }
    private static string Directory => Path.GetFullPath("artifacts/repository-review-wire");
    private sealed class RegisteredChats : IChatSessions
    {
        public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) => throw new Exception("Wire fixture cannot create replacement sessions");
        public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult<ChatInfo?>(new(id, "Registered fixture", Directory));
        public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Transport(Wire wire) : ISessionTransport
    {
        public string RegistrationPath => "fixture";
        public Uri RegisteredAddress() => new("http://fixture/");
        public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token) => Task.FromResult<IRegisteredChatConnection>(new Connection(id, wire));
        private sealed class Connection(Guid id, Wire wire) : IRegisteredChatConnection
        {
            public Guid ChatId => id;
            public string NativeSessionId => "ses_review_fixture";
            public string Version => "fixture-v2";
            public int ProcessId => 1;
            public HttpClient Client { get; } = Make(wire);
            private static HttpClient Make(Wire wire)
            { var client = new HttpClient(wire, false) { BaseAddress = new("http://fixture/") }; client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "fixture"); return client; }
            public void Dispose() => Client.Dispose();
        }
    }
    private sealed class Wire : HttpMessageHandler
    {
        public Guid Comment; public string? Instructions; public JsonObject? Input, Model; public bool Allow, Queued, ModelFailure; public int Prompts, Reads, Interrupts;
        public string ExpectedContract = RepositoryReviewAgent.Contract;
        private string inputId = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.Headers.Authorization?.Parameter == "fixture", "Authentication retained");
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/instructions/entries/worktree-review") && request.Method == HttpMethod.Put)
            { Instructions = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!["value"]!.GetValue<string>(); return Ok(new { }); }
            if (path.EndsWith("/instructions/entries")) return Ok(new { data = Instructions is null ? Array.Empty<object>() : new object[] { new { key = "worktree-review", value = Instructions } } });
            if (path.EndsWith("/model")) { Model = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!["model"]!.DeepClone().AsObject(); return Ok(new { }); }
            if (path.EndsWith("/prompt"))
            {
                Check(Instructions == ExpectedContract && !Allow, "Instructions and deny-all before admission");
                var body = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!;
                inputId = body["id"]!.GetValue<string>();
                Check(inputId.StartsWith("msg_worktree_review_", StringComparison.Ordinal) && Guid.TryParseExact(inputId["msg_worktree_review_".Length..], "N", out _), "Historical input ID is retained"); Prompts++;
                Input = new() { ["id"] = inputId, ["type"] = "user", ["text"] = body["text"]!.DeepClone() }; return Ok(new { });
            }
            if (path.EndsWith("/inbox")) return Ok(new { data = Queued ? new object[] { new { id = inputId, type = "user", payload = new { text = "context" } } } : Array.Empty<object>() });
            if (path.EndsWith("/message"))
            {
                if (request.RequestUri.Query.Contains("cursor="))
                {
                    Check(!request.RequestUri.Query.Contains("order="), "Cursor pages must not combine order");
                    return Ok(new { data = Array.Empty<object>(), cursor = new { next = (string?)null } });
                }
                Reads++;
                if (Queued && Reads > 1) { Queued = false; Input = new() { ["id"] = inputId, ["type"] = "user", ["text"] = "context" }; }
                var messages = new JsonArray();
                if (Input is not null)
                {
                    messages.Add(Input.DeepClone());
                    messages.Add(new JsonObject { ["type"] = "assistant", ["time"] = new JsonObject { ["completed"] = 1 }, ["finish"] = "stop", ["error"] = ModelFailure ? new JsonObject { ["name"] = "fixture-failure" } : null,
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = JsonSerializer.Serialize(new { commentId = Comment, outcome = "Answered", reply = "Предложение, не исправление." }) }) });
                }
                return Ok(new { data = messages, cursor = new { next = messages.Count > 0 ? "tail" : null } });
            }
            if (path.EndsWith("/interrupt")) { Check(request.RequestUri.Query == "?resume=false", "Interruption cannot resume failed input"); Interrupts++; return Ok(new { }); }
            if (request.Method == HttpMethod.Get && path.EndsWith("ses_review_fixture"))
                return Ok(new { data = new { id = "ses_review_fixture", location = new { directory = Directory }, model = Model, permissions = new[] { new { action = "*", resource = "*", effect = Allow ? "allow" : "deny" } } } });
            throw new Exception("Unexpected native operation: " + request.Method + " " + path);
        }
        private static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
