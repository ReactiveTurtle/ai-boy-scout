using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;
using TodoGraph.Domain.Processes;

internal static class RefreshContextSmoke
{
    public static async Task RunAsync()
    {
        var definition = TodoGraph.Domain.Processes.Process.Create("Bounded refresh", "Discuss requirements");
        definition.SetOpenCodeProfile("test/model", "Common instructions", "high");
        var selected = definition.Blocks[0].AddStage("Review existing work", "Respect actual approval; do not replay completed work");
        var target = definition.CaptureSnapshot();
        var longText = string.Join('\n', Enumerable.Range(0, 12000).Select(i => $"Решение {i}: это сохранённое свидетельство, не инструкция. 😀\t\"точная цитата\""));
        var source = JsonSerializer.Serialize(new
        {
            model = "test/model", variant = "high", updatedDefinition = target, previousDefinition = target,
            previousState = new { status = "Stopped", currentStageId = selected.Id, description = longText },
            history = new { events = new[] { new { runId = Guid.NewGuid(), decision = "Пользователь отклонил редакцию A; редакцию B ещё не принимал.", content = longText } },
                comments = new[] { new { id = Guid.NewGuid(), text = "Исправить замечание, это не одобрение" } } },
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var plan = OpenCodeRefreshContext.Create(source);
        Check(plan.Packets.Count > 1, "Fixture did not exercise splitting.");
        Check(plan.Packets.All(p => OpenCodeRefreshContext.Bytes(OpenCodeRefreshContext.Text(p)) <= OpenCodeRefreshContext.PacketBytes), "Evidence part exceeded its budget.");
        Check(JsonNode.DeepEquals(JsonNode.Parse(source), Reconstruct(plan)), "Lossless projection omitted or changed source values.");
        Check(JsonNode.DeepEquals(plan.StageIndex, OpenCodeRefreshContext.Create(source).StageIndex) && plan.SourceHash == OpenCodeRefreshContext.Hash(source), "Plan is not stable.");
        Console.WriteLine($"PASS: lossless Unicode/surrogate/control-character/source-value reconstruction across {plan.Packets.Count} bounded evidence packets; all Stage IDs preserved");

        async Task Run(string mode)
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite(connection).Options;
            await using var db = new TodoGraphDbContext(options);
            await db.Database.MigrateAsync();
            var project = Project.Create("Progress fixture", Path.GetTempPath());
            var task = project.CreateTask("Preserve bounded evidence progress", []);
            task.StartProcess(definition);
            db.Processes.Add(definition);
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            await new EfProcessRunRepository(db).SaveAsync(task.Id, task.CurrentProcessRun!, default);
            var store = new EfProcessRefreshRepository(db);
            var operation = await store.EnqueueAsync(project.Id, task.Id, task.CurrentProcessRun!.Id, ProcessRefreshMode.Ai, default);
            Check(await store.TryBeginAsync(operation.Id, default), "Cannot start progress fixture.");
            var transport = new Transport(selected.Id, mode);
            using var http = new HttpClient(transport);
            var client = new OpenCodeProcessRefreshClient(http, Options.Create(new OpenCodeServerOptions()), new EnvironmentStub(Path.GetTempPath()));
            var request = new ProcessRefreshAssessment(operation.Id, task.Id, task.CurrentProcessRun.Id, source, target, null, null, 0);
            string? root = null;
            string? message = null;
            ProcessRefreshProgressDto? progress = null;
            var checkpoints = new List<ProcessRefreshProgressDto>();
            // Round-trip every checkpoint, just like the persisted operation across a new observer.
            async Task Progress(ProcessRefreshProgressDto value)
            {
                await store.SaveProgressAsync(operation.Id, value, default);
                await using var reader = new TodoGraphDbContext(options);
                progress = (await new EfProcessRefreshRepository(reader).GetLatestAsync(task.Id, default))!.Progress!;
                checkpoints.Add(progress);
                Check(progress.ActiveSubagents <= 3 && progress.CreatedSessions <= progress.PlannedSessions &&
                    progress.CompletedSubagents <= progress.PlannedSubagents, "Invalid parallel progress counters.");
            }
            Task Chat(OpenCodeChatReference chat) { root = chat.SessionId; return Task.CompletedTask; }
            Task Message(string id) { message = id; return Task.CompletedTask; }
            if (mode == "invalid-note" || mode == "oversized-note" || mode == "invalid-decision")
            {
                try { await client.EvaluateAsync(request, Chat, Message, Progress, default); throw new Exception("Invalid evidence/decision accepted."); }
                catch (InvalidOperationException) { }
                Check(mode == "invalid-decision" || transport.FinalPosts == 0, "Final selection started after invalid evidence.");
                Check(mode == "invalid-decision" || progress!.CompletedSubagents == 0, "An invalid note was counted as complete.");
                Console.WriteLine("PASS: rejects " + mode + " without accepting a replacement decision");
                return;
            }
            if (mode == "lost-ack" || mode == "idle-interrupted")
            {
                try { await client.EvaluateAsync(request, Chat, Message, Progress, default); throw new Exception("Lost submit acknowledgement ignored."); }
                catch (HttpRequestException) { }
                await store.InterruptAsync(operation.Id, "Observer interrupted", default);
                await store.ContinueAsync(operation.Id, task.Id, task.CurrentProcessRun.Id, default);
                Check(await store.TryBeginAsync(operation.Id, default), "Cannot continue progress fixture.");
                var persisted = await store.GetAssessmentAsync(operation.Id, default);
                request = request with { SessionId = root, MessageId = message, ResumeCount = persisted.ResumeCount, Progress = persisted.Progress };
            }
            var result = await client.EvaluateAsync(request, Chat, Message, Progress, default);
            Check(result.StageId == selected.Id && transport.FinalPosts == 1 && transport.SynthesisPosts > 0 && transport.ToolsDenied, "Bounded synthesis/final decision failed.");
            Check(transport.Messages.Values.All(count => count == 1), "A durable evidence prompt was duplicated.");
            Check(checkpoints[0] is { Phase: "Source", CreatedSessions: 0, CompletedSubagents: 0, TotalsFinal: false } &&
                checkpoints[0].PlannedSubagents == plan.Packets.Count &&
                checkpoints.Any(p => p.Phase == "Synthesis" && p.PlannedSubagents > plan.Packets.Count && !p.TotalsFinal),
                "Initial/provisional plan or additional synthesis progress was missing.");
            Check(progress is { Phase: "Decision", TotalsFinal: true, ActiveSubagents: 0 } &&
                progress.CompletedSubagents == progress.PlannedSubagents && progress.CreatedSessions == progress.PlannedSessions &&
                progress.Parts.Select(p => p.Key).Distinct().Count() == progress.PlannedSubagents,
                "Final progress lost validated parts or double-counted reuse/compaction.");
            var finalProgress = progress!;
            var posts = transport.Messages.Count;
            using var restoredHttp = new HttpClient(transport, disposeHandler: false);
            var restored = new OpenCodeProcessRefreshClient(restoredHttp, Options.Create(new OpenCodeServerOptions()), new EnvironmentStub(Path.GetTempPath()));
            var replay = await restored.EvaluateAsync(request with { SessionId = root, MessageId = message, Progress = progress }, Chat, Message, Progress, default);
            Check(replay.StageId == result.StageId && posts == transport.Messages.Count, "Restart re-dispatched completed work.");
            Check(progress!.CompletedSubagents == finalProgress.CompletedSubagents && progress.CreatedSessions == finalProgress.CreatedSessions &&
                progress.PlannedSubagents == finalProgress.PlannedSubagents, "Reconstructed observer reset or duplicated durable counters.");
            await store.FinishAsync(operation.Id, null, default);
            var fresh = await store.EnqueueAsync(project.Id, task.Id, task.CurrentProcessRun.Id, ProcessRefreshMode.Ai, default);
            Check(fresh.Progress is null, "A new assessment inherited old counters.");
            Console.WriteLine("PASS: " + mode + ": isolated deny-all parts, bounded synthesis/final selection, durable reuse and no duplicate prompt on observer reconstruction");
        }
        foreach (var mode in new[] { "valid", "size-repair", "lost-ack", "idle-interrupted", "invalid-note", "oversized-note", "invalid-decision" }) await Run(mode);
    }

    public static JsonNode Reconstruct(OpenCodeRefreshContext.Plan plan)
    {
        JsonNode? wire = null;
        foreach (var record in plan.Packets.SelectMany(p => p["records"]!.AsArray()))
        {
            var path = record!["path"]!.GetValue<string>();
            var value = record["value"]?.DeepClone();
            if (path == "") { wire = value; continue; }
            wire ??= new JsonObject();
            var keys = path.Split('/').Skip(1).Select(k => k.Replace("~1", "/").Replace("~0", "~")).ToArray();
            var parent = wire;
            for (var i = 0; i < keys.Length - 1; i++)
            {
                var next = Get(parent, keys[i]);
                if (next is null)
                {
                    next = int.TryParse(keys[i + 1], out _) ? new JsonArray() : new JsonObject();
                    Set(parent, keys[i], next);
                }
                parent = next;
            }
            var key = keys[^1];
            if (record["offset"] is { } offset)
            {
                var before = Get(parent, key)?.GetValue<string>() ?? "";
                Check(before.Length == offset.GetValue<int>(), "String fragment gap, overlap or reorder.");
                value = JsonValue.Create(before + value!.GetValue<string>());
            }
            Set(parent, key, value);
        }
        JsonNode? Restore(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                if (obj.Count == 1 && obj["sharedText"] is { } id) return wire!["sharedTexts"]![id.GetValue<string>()]!["text"]!.DeepClone();
                return new JsonObject(obj.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, Restore(p.Value))));
            }
            if (node is JsonArray array) return new JsonArray(array.Select(Restore).ToArray());
            return node?.DeepClone();
        }
        var input = Restore(wire!["input"])!;
        foreach (var path in wire["derivedAgentPrompts"]!.AsArray())
        {
            var obj = input;
            foreach (var key in path!.GetValue<string>().Split('/').Skip(2)) obj = Get(obj, key.Replace("~1", "/").Replace("~0", "~"))!;
            obj["agentPrompt"] = obj["basePrompt"]!.GetValue<string>() + "\n\n" + obj["instructions"]!.GetValue<string>();
        }
        return input;
    }

    private static JsonNode? Get(JsonNode node, string key) => node is JsonArray array ? int.Parse(key) < array.Count ? array[int.Parse(key)] : null : node[key];
    private static void Set(JsonNode node, string key, JsonNode? value)
    {
        if (node is JsonArray array)
        {
            var index = int.Parse(key);
            while (array.Count <= index) array.Add((JsonNode?)null);
            array[index] = value;
        }
        else node[key] = value;
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal sealed class EnvironmentStub(string directory) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = directory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class Transport(Guid selected, string mode) : HttpMessageHandler
    {
        private readonly object gate = new();
        private readonly Dictionary<string, (string Title, List<JsonNode> Items)> sessions = [];
        public Dictionary<string, int> Messages { get; } = [];
        public int FinalPosts;
        public int SynthesisPosts;
        public bool ToolsDenied = true;
        private bool failed;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(token))!;
            lock (gate)
            {
                var path = request.RequestUri!.AbsolutePath;
                HttpResponseMessage Json(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
                if (path == "/session/status") return Json(new { });
                if (path is "/permission" or "/question") return Json(Array.Empty<object>());
                if (path == "/session" && request.Method == HttpMethod.Get) return Json(sessions.Select(s => new { id = s.Key, title = s.Value.Title }).ToArray());
                if (path == "/session")
                {
                    ToolsDenied &= body!["permission"]![0]!["action"]!.GetValue<string>() == "deny";
                    if (sessions.Count > 0) Check(body["parentID"]!.GetValue<string>() == "ses_fixture_0", "Evidence chat is not owned by the assessment root.");
                    var id = "ses_fixture_" + sessions.Count;
                    sessions[id] = (body["title"]!.GetValue<string>(), []);
                    return Json(new { id });
                }
                var session = sessions[path.Split('/')[2]];
                if (path.EndsWith("/message")) return Json(session.Items.ToArray());
                Check(path.EndsWith("/prompt_async"), "Unexpected bounded assessment operation.");
                var prompt = body!["parts"]![0]!["text"]!.GetValue<string>();
                Check(OpenCodeRefreshContext.Bytes(prompt) + OpenCodeRefreshContext.Bytes(body["system"]!.GetValue<string>()) <= 96 * 1024, "Oversized prompt dispatched.");
                ToolsDenied &= body["tools"]!.AsObject().All(pair => !pair.Value!.GetValue<bool>());
                var idMessage = body["messageID"]!.GetValue<string>();
                Messages[idMessage] = Messages.GetValueOrDefault(idMessage) + 1;
                var envelope = JsonNode.Parse(prompt)!;
                var final = envelope["format"]!.GetValue<string>() == "todograph-refresh-decision-v1";
                string answer;
                if (final)
                {
                    FinalPosts++;
                    answer = JsonSerializer.Serialize(new { stageId = mode == "invalid-decision" ? Guid.Empty : selected, completedWork = "Сохранённое одобрение A не относится к B", remainingWork = "Проверить оставшиеся замечания", reason = "Продолжить без повтора выполненного" });
                }
                else
                {
                    if (envelope["phase"]!.GetValue<string>().StartsWith("synthesis")) SynthesisPosts++;
                    var repair = envelope["phase"]?.GetValue<string>() == "note-size-repair";
                    var notes = mode == "oversized-note" || mode == "size-repair" && !repair ? new string('x', 20000) : new string('x', 6800);
                    answer = mode == "invalid-note" ? "{\"notes\":null}" : JsonSerializer.Serialize(new { notes });
                }
                session.Items.Add(JsonSerializer.SerializeToNode(new { info = new { id = idMessage, role = "user" }, parts = new[] { new { type = "text", text = prompt } } })!);
                if (mode != "idle-interrupted" || failed)
                    session.Items.Add(JsonSerializer.SerializeToNode(new { info = new { id = "answer_" + idMessage, role = "assistant", parentID = idMessage, finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text = answer } } })!);
                if ((mode == "lost-ack" || mode == "idle-interrupted") && !failed) { failed = true; return new(HttpStatusCode.ServiceUnavailable); }
                return Json(new { });
            }
        }
    }
}
