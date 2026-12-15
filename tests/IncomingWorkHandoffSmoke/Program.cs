using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "incoming-work-handoff", Guid.NewGuid().ToString("N")))).FullName;
var execution = Guid.NewGuid();
var predecessor = Guid.NewGuid();
var older = Guid.NewGuid();
var stage = Guid.NewGuid();
const string remaining = "Adapt version guards, hover coverage, WIDTH-03 expectations and PNG storage. Product UI was already accepted on HEAD 7eda7c8c.";
const string staleClaim = "WIDTH-03 still needs to be shown and accepted. This old factual claim is retained in the latest document edition.";
var staleDocument = ProcessArtifact.Rehydrate(Guid.NewGuid(), ProcessArtifactKind.Markdown, "ReviewResolution.md", "text/markdown",
    staleClaim, null, null, null, null, older, null, ProcessArtifactStatus.Processed, DateTimeOffset.UtcNow.AddHours(-1),
    DateTimeOffset.UtcNow.AddHours(-1), ArtifactDocumentType.Supporting);
ProcessRunLogEntry[] log = [
    new(1, older, stage, 1, ProcessRunLogEntryKind.StageConclusion, "OLD result: WIDTH-03 was shown and accepted."),
    new(2, older, stage, 1, ProcessRunLogEntryKind.UserComment, "Approve the shown WIDTH-03."),
    new(3, predecessor, stage, 2, ProcessRunLogEntryKind.StageConclusion, remaining),
    new(4, predecessor, stage, 2, ProcessRunLogEntryKind.StageAssessment, "fix-ui: agree the remaining adaptation; do not repeat the accepted product result."),
    new(5, execution, stage, 3, ProcessRunLogEntryKind.StageConclusion, "OWN current execution: unchanged UI accepted again; this does not resolve adaptation."),
    new(6, execution, stage, 3, ProcessRunLogEntryKind.UserComment, "Approve only the specified adaptation; keep the full UI plan and OFF open."),
];
var input = new OpenCodeStageInput("Fixture", root, Guid.NewGuid(), Guid.NewGuid(), "UI return", "HANDOFF",
    "Preserve scope", "Original request", null, null, null, null, null, null,
    Guid.NewGuid(), "Process", Guid.NewGuid(), stage, "UI acceptance", 3, null, "test/model", null,
    "Do only the current stage", "Agree remaining adaptation", [], log, [staleDocument], []);
using var transport = new Capture();
using var http = new HttpClient(transport);
var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
await client.AddTaskLogContextAsync("ses_fixture", root, execution, input, default);
var context = transport.Context;
Check(context.Contains(ProcessReviewBoundaryInstructions.Content, StringComparison.Ordinal), "Initial execution context lost mandatory review boundary instructions.");
Check(context.Contains(ProcessRouteInstructions.Content, StringComparison.Ordinal), "Initial execution context lost independent routing instructions.");
var begin = context.IndexOf("Incoming execution purpose", StringComparison.Ordinal);
var end = context.IndexOf("Execution-start handoff", StringComparison.Ordinal);
Check(begin >= 0 && end > begin, "Incoming purpose is missing or hidden behind historical summaries.");
var entry = context[begin..end];
Check(entry.Contains(remaining) && entry.Contains("[4] StageAssessment"), "Exact predecessor evidence was lost.");
Check(!entry.Contains("OWN current execution") && !entry.Contains("OLD result"), "Current or older unrelated result replaced the incoming purpose.");
Check(context.Contains("[6] UserComment") && context.Contains("OFF open"), "Latest actual human scope was lost.");
Check(transport.Payloads.Any(p => p.GetProperty("parts")[0].GetProperty("text").GetString()!.Contains(staleClaim)),
    "Contradictory document evidence was silently removed instead of retaining it with reconciliation instructions.");
var calls = transport.Payloads.Count;
Check(!await client.AddTaskLogContextAsync("ses_fixture", root, execution, input, default) && calls == transport.Payloads.Count,
    "Unchanged context was duplicated.");
for (var turn = 0; turn < 2; turn++)
{
    var result = await client.PromptStageAsync("ses_fixture", root, execution, "test/model", null, input.BasePrompt,
        "Handle the specified adaptation only", "Configured owning implementation route: implement", turn == 0 ? null : 6, default);
    Check(result.Decision is { TransitionId: "implement", Passed: true }, "Transport lost the established adaptation route.");
}
transport.InfrastructureWait = true;
var blocked = await client.PromptStageAsync("ses_fixture", root, execution, "test/model", null, input.BasePrompt,
    "Task API unavailable; no product defect established", "Keep the blocker in the same execution", 7, default);
Check(blocked.Decision is { Passed: false, TransitionId: null } && blocked.UserPrompt is not null,
    "Infrastructure wait became a product revision.");
transport.InfrastructureWait = false; transport.ConditionalRouting = true;
var conditional = await client.PromptStageAsync("ses_fixture", root, execution, "test/model", null, input.BasePrompt,
    "Use the independent implementation condition", "Workflow routing:Conditions; omit passed", 8, default);
Check(conditional.Decision is { Passed: null, TransitionId: "implement" }, "Conditional result parsing invented or required passed.");
await File.WriteAllTextAsync(Path.Combine(root, "outgoing.json"), JsonSerializer.Serialize(transport.Payloads));
Check(transport.PromptCount == 8, "Expected work and formatting on initial, resumed, blocked and conditional turns.");
Console.WriteLine("PASS: exact incoming purpose survives current-stage conclusions; latest human scope and idempotence retained.");
Console.WriteLine("PASS: actual initial/resumed/format payloads contain adaptation, accepted-evidence and infrastructure-wait rules.");
Console.WriteLine("Scripted HTTP decisions only; no live LLM, Service Management application or browser compliance claimed. Evidence: " + root);

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class Capture : HttpMessageHandler
{
    private readonly List<object> messages = [];
    public List<JsonElement> Payloads { get; } = [];
    public string Context { get; private set; } = "";
    public int PromptCount { get; private set; }
    public bool InfrastructureWait { get; set; }
    public bool ConditionalRouting { get; set; }
    public static void CheckPolicy(string system)
    {
        if (!system.Contains(ProcessRouteInstructions.Content, StringComparison.Ordinal))
            throw new InvalidOperationException("Initial/resumed/format/recovery system omitted independent routing rules.");
        if (!system.Contains(ProcessReviewBoundaryInstructions.Content, StringComparison.Ordinal))
            throw new InvalidOperationException("Initial/resumed/format/recovery system omitted independent review boundary rules.");
        foreach (var text in new[] { "Incoming-work routing", "handed-off adaptation is still open", "Reuse applicable accepted evidence",
            "blocker alone is not a product-code defect", "Missing permission still blocks", "E2E/OFF coverage must remain open",
            "Later recorded demonstration/acceptance takes precedence over an older document's pending-show assertion",
            "A new execution or a technical-only return does not invalidate acceptance of unchanged product content",
            "changed test expectations require applicable approval and affected checks, not automatic" })
            if (!system.Contains(text, StringComparison.Ordinal)) throw new InvalidOperationException("Missing policy: " + text);
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status") return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Json(messages);
        if (request.Method != HttpMethod.Post || !(path.EndsWith("/message") || path.EndsWith("/prompt_async")))
            throw new InvalidOperationException("Unexpected request: " + path);
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var p = body.RootElement;
        Payloads.Add(p.Clone());
        var id = p.GetProperty("messageID").GetString()!;
        var text = p.GetProperty("parts")[0].GetProperty("text").GetString()!;
        messages.Add(new { info = new { id, role = "user" }, parts = Array.Empty<object>() });
        if (p.TryGetProperty("noReply", out var noReply) && noReply.GetBoolean())
        {
            if (text.StartsWith("TodoGraph Stage execution context")) Context = text;
            return Json(new { });
        }
        CheckPolicy(p.GetProperty("system").GetString()!);
        PromptCount++;
        var answer = id.EndsWith("_work") ? "Established fixture evidence; awaiting result formatting." :
            JsonSerializer.Serialize(new ProcessStageResult(null, null, InfrastructureWait ? "Restore task API access before the pending demonstration." : null,
                InfrastructureWait ? "API unavailable, no product defect established." : "Specified adaptation agreed; existing UI acceptance retained.", null)
                { Decision = new(ConditionalRouting ? null : !InfrastructureWait, "Scripted fixture evidence", InfrastructureWait ? null : "implement") }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        messages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
            parts = new[] { new { type = "text", text = answer } } });
        return Json(new { });
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}
