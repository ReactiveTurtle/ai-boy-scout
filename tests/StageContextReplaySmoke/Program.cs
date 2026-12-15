using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
var output = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "stage-context-replay", Guid.NewGuid().ToString("N")))).FullName;
var execution = Guid.NewGuid();
var stage = Guid.NewGuid();
var obsoleteId = Guid.NewGuid();
var currentId = Guid.NewGuid();
var planId = Guid.NewGuid();
var comment = new ArtifactCommentDto(Guid.NewGuid(), currentId, "Preserve this unresolved validator remark", DateTimeOffset.UtcNow)
    { Anchor = new(1, 1, "# Current implementation") };
var log = new ProcessRunLogEntry[]
{
    new(1, execution, stage, 1, ProcessRunLogEntryKind.ProcessRefreshed, "Requirements approved on the old base; reuse the existing worktree, not old permission for a revised plan."),
    new(2, execution, stage, 1, ProcessRunLogEntryKind.UserComment,
        "Approved the exact UI test plan: " + JsonSerializer.Serialize(new SubmittedStageAction("approve", true, new Dictionary<string, string>(), [planId]), json)),
    new(3, execution, stage, 1, ProcessRunLogEntryKind.StageConclusion, "API startup fails: ServiceRatePlanDtoValidator cannot resolve bool requireBaseRates. No browser tests ran."),
    new(4, execution, stage, 1, ProcessRunLogEntryKind.StageAssessment, "Unresolved API DI blocker; retain the already approved test plan and return to its execution after repair."),
    new(5, execution, stage, 1, ProcessRunLogEntryKind.StageAutoContinuationRequested, "Technical continuation is not new human approval."),
};
var input = new OpenCodeStageInput("Context fixture", output, Guid.NewGuid(), Guid.NewGuid(), "Resume UI tests", "TASK-CONTEXT",
    "Use the agreed scenarios", "Create the service", "feature/parent", null, null, null, null, null,
    Guid.NewGuid(), "Context process", Guid.NewGuid(), stage, "UI verification", 1, null, "test/model", null,
    "Stay in scope", "Continue the agreed tests after the blocker is fixed", [], log,
    [Artifact(obsoleteId, "Implementation.md", "# Obsolete implementation\n" + new string('x', 1_000_000), null),
        Artifact(currentId, "Implementation.md", "# Current implementation\nThe API startup blocker is unresolved.", obsoleteId),
        Artifact(planId, "UiTestPlan.md", "# Approved UI tests\nRun the exact agreed scenarios.", null)], [comment]);
await Exercise(input, execution, "fixture");

if (args.Length == 1)
{
    var audit = Path.GetFullPath(args[0]);
    var saved = JsonSerializer.Deserialize<ProcessRunDto>(await File.ReadAllTextAsync(Path.Combine(audit, "run.json")), json)!;
    using var task = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(audit, "task.json")));
    using var originalSession = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(audit, "sessions", "ses_e34e3e814ffeFgLL8y9QehKBqn.json")));
    var originalContext = originalSession.RootElement.GetProperty("data").GetProperty("messages").EnumerateArray()
        .Where(item => item.TryGetProperty("text", out var text) && text.GetString()!.StartsWith("TodoGraph Stage execution context", StringComparison.Ordinal))
        .Select(item => item.GetProperty("text").GetString()!).Single();
    var comments = JsonSerializer.Deserialize<SavedComments[]>(await File.ReadAllTextAsync(Path.Combine(audit, "comments.json")), json)!
        .Single(item => item.RunId == saved.Id).Comments;
    var currentExecution = saved.StageExecutions.Single(item => item.ExecutionId == saved.CurrentStageExecutionId);
    var replay = input with
    {
        ProjectName = "ServiceManagement", ProjectId = task.RootElement.GetProperty("projectId").GetGuid(), ProjectTaskId = saved.ProjectTaskId,
        TaskTitle = saved.Title, TaskNumber = task.RootElement.GetProperty("taskNumber").GetString(),
        TaskDescription = saved.Description, InitialTaskDescription = task.RootElement.GetProperty("initialDescription").GetString()!,
        ParentBranch = task.RootElement.GetProperty("parentBranch").GetString(), WorkingDirectory = saved.WorkingDirectory!,
        ProcessId = saved.ProcessId, ProcessName = saved.ProcessName, BlockId = currentExecution.BlockId,
        StageId = currentExecution.StageId, StageTitle = currentExecution.StageTitle, ExecutionNumber = currentExecution.ExecutionNumber,
        CompletionCriteria = saved.CurrentStageCompletionCriteria, Workflow = saved.CurrentStageWorkflow,
        TaskLog = saved.TaskLog.Select(item => new ProcessRunLogEntry(item.Sequence, item.StageExecutionId, item.StageId,
            item.ExecutionNumber, Enum.Parse<ProcessRunLogEntryKind>(item.Kind), item.Text)).ToArray(),
        Artifacts = saved.Artifacts.Select(item => ProcessArtifact.Rehydrate(item.Id, item.Kind, item.Name, item.ContentType, item.Content,
            item.SourceSystem, item.SourceId, item.SourceGroupId, item.AuthorUserId, item.StageExecutionId, item.SourceArtifactId,
            item.Status, item.CreatedAt, item.CompletedAt, item.DocumentType, item.ReviewDetails)).ToArray(),
        ArtifactComments = comments,
    };
    var result = await Exercise(replay, currentExecution.ExecutionId, "task-b10316b4");
    Check(result.ContextCharacters < originalContext.Length / 20, "Real-task context was not reduced by at least 20x.");
    Check(result.Transport.Context.Contains("ServiceRatePlanDtoValidator", StringComparison.Ordinal) &&
        result.Transport.Context.Contains("План из 16 групп UI-тестов согласован", StringComparison.Ordinal),
        "The captured task lost the API blocker or the test-plan approval.");
    Check(result.Transport.Context[..result.Transport.Context.IndexOf("Task log, oldest first", StringComparison.Ordinal)]
        .Contains("ServiceRatePlanDtoValidator", StringComparison.Ordinal), "The execution-start handoff hid the preceding API blocker behind a later UI success.");
    Console.WriteLine($"PASS replay: original context {originalContext.Length:N0} -> {result.ContextCharacters:N0} characters; " +
        $"entire initial delivery {result.TotalCharacters:N0}; current-run records={replay.TaskLog.Count}; " +
        "all records retained verbatim, current editions/comments preserved, no source-data changes or model calls.");
}
Console.WriteLine("Captured actual outgoing HTTP message payloads: " + output);

ProcessArtifact Artifact(Guid id, string name, string text, Guid? previous) => ProcessArtifact.Rehydrate(id, ProcessArtifactKind.Markdown,
    name, "text/markdown", text, null, null, null, null, execution, previous, ProcessArtifactStatus.Processed, DateTimeOffset.UtcNow,
    DateTimeOffset.UtcNow, ArtifactDocumentType.Supporting);

async Task<(int ContextCharacters, int TotalCharacters, CapturingTransport Transport)> Exercise(OpenCodeStageInput source, Guid executionId, string name)
{
    var transport = new CapturingTransport();
    using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    Check(await client.AddTaskLogContextAsync("ses_replay", source.WorkingDirectory, executionId, source, default), "Initial context not sent.");
    var context = transport.Context;
    Check(!context.Contains("Complete task chronology", StringComparison.Ordinal) && !context.Contains("# Obsolete implementation", StringComparison.Ordinal),
        "Historical payload leaked into the working context.");
    foreach (var entry in source.TaskLog)
        Check(context.Contains($"[{entry.Sequence}] {entry.Kind}: {entry.Text}", StringComparison.Ordinal), "Lost or modified log entry " + entry.Sequence);
    Check(context.IndexOf("Execution-start handoff", StringComparison.Ordinal) < context.IndexOf("Task log, oldest first", StringComparison.Ordinal),
        "Latest evidence was not placed before the historical current-run log.");
    Check(context.Contains("not an exhaustive list of open blockers or permissions", StringComparison.Ordinal), "The partial handoff pretends to be authoritative state.");
    var replaced = source.Artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && item.SourceArtifactId.HasValue)
        .Select(item => item.SourceArtifactId!.Value).ToHashSet();
    var current = source.Artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && !replaced.Contains(item.Id)).ToArray();
    Check(transport.Documents.Count == current.Length, "Wrong number of current editions.");
    foreach (var document in current)
    {
        var sent = transport.Documents.Single(item => item.GetProperty("artifactId").GetGuid() == document.Id);
        Check(sent.GetProperty("markdown").GetString() == document.Content, "Document content changed.");
    }
    foreach (var item in source.ArtifactComments.Where(item => current.Any(document => document.Id == item.ArtifactId)))
        Check(transport.Comments.Any(sent => sent.GetProperty("id").GetGuid() == item.Id && sent.GetProperty("text").GetString() == item.Text),
            "Current edition review comment lost.");
    var count = transport.Messages.Count;
    Check(!await client.AddTaskLogContextAsync("ses_replay", source.WorkingDirectory, executionId, source, default) && transport.Messages.Count == count,
        "Unchanged context/documents/comments were sent again.");
    await File.WriteAllTextAsync(Path.Combine(output, name + "-outgoing.json"), JsonSerializer.Serialize(transport.Messages, json));
    Console.WriteLine($"PASS {name}: current log, latest evidence, document revisions/comments and idempotent delivery; no historical editions or definitions.");
    return (context.Length, transport.Messages.Sum(item => item.Text.Length), transport);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
sealed record SavedComments(Guid RunId, ArtifactCommentDto[] Comments);
sealed record CapturedMessage(string Id, string Text);
sealed class CapturingTransport : HttpMessageHandler
{
    public List<CapturedMessage> Messages { get; } = [];
    public List<JsonElement> Documents { get; } = [];
    public List<JsonElement> Comments { get; } = [];
    public string Context => Messages.Single(item => item.Text.StartsWith("TodoGraph Stage execution context", StringComparison.Ordinal)).Text;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.RequestUri!.AbsolutePath.EndsWith("/message", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected HTTP route.");
        if (request.Method == HttpMethod.Get)
            return Json(Messages.Select(item => new { info = new { id = item.Id, role = "user" }, parts = Array.Empty<object>() }));
        CheckPost(request);
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var root = body.RootElement;
        if (!root.GetProperty("noReply").GetBoolean()) throw new InvalidOperationException("Replay attempted to run a model.");
        var text = root.GetProperty("parts")[0].GetProperty("text").GetString()!;
        Messages.Add(new(root.GetProperty("messageID").GetString()!, text));
        if (text.StartsWith("TodoGraph document edition", StringComparison.Ordinal)) Documents.Add(ParsePayload(text));
        if (text.StartsWith("TodoGraph review comment", StringComparison.Ordinal)) Comments.Add(ParsePayload(text));
        return Json(new { });
    }
    private static void CheckPost(HttpRequestMessage request)
    { if (request.Method != HttpMethod.Post) throw new InvalidOperationException("Unexpected HTTP method."); }
    private static JsonElement ParsePayload(string text)
    { using var parsed = JsonDocument.Parse(text[(text.IndexOf('\n') + 1)..]); return parsed.RootElement.Clone(); }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
