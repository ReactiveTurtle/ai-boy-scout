using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var output = Directory.CreateDirectory(Path.GetFullPath("artifacts/openspec-handoff")).FullName;
var template = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
template.ValidateBudget();
Check(ProcessTextCodec.Write(CatalogUpdate.Correct(template)) == ProcessTextCodec.Write(template), "Template policy is not idempotent.");

if (args is ["--capture"] or ["--apply"])
{
    const string endpoint = "http://127.0.0.1:5207/api/processes/8d537020-40fe-4d74-8911-ac9305003f42";
    using var client = new HttpClient();
    var before = (await client.GetFromJsonAsync<ProcessDto>(endpoint))!;
    var definition = ProcessTextCodec.Read(before.SourceText);
    var corrected = CatalogUpdate.Correct(definition);
    CatalogUpdate.VerifyPreserved(definition, corrected);
    var proposed = ProcessTextCodec.Write(corrected);
    Check(!proposed.Contains("actual supported execution-context contract", StringComparison.Ordinal), "Unsupported contract remains.");
    Check(ProcessTextCodec.Write(CatalogUpdate.Correct(corrected)) == proposed, "Catalog update is not idempotent.");
    if (args[0] == "--capture")
    {
        await File.WriteAllTextAsync(Path.Combine(output, "catalog-before.json"), JsonSerializer.Serialize(before, json));
        await File.WriteAllTextAsync(Path.Combine(output, "catalog-proposed.md"), proposed);
        Console.WriteLine($"PASS capture revision {before.DefinitionRevision}; max bytes={corrected.Blocks.SelectMany(block => block.Stages).Max(stage => ProcessDefinition.InstructionBytes(corrected.Prompt, stage))}; no live writes.");
        return;
    }
    var captured = JsonSerializer.Deserialize<ProcessDto>(await File.ReadAllTextAsync(Path.Combine(output, "catalog-before.json")), json)!;
    Check(before.DefinitionRevision == captured.DefinitionRevision && before.SourceText == captured.SourceText,
        "Catalog changed after capture; inspect and capture again, no write performed.");
    if (proposed != before.SourceText)
    {
        using var response = await client.PutAsJsonAsync(endpoint + "/source", new
        {
            expectedRevision = before.DefinitionRevision, sourceText = proposed,
            summary = "OpenSpec: штатная передача привязки через versioned Supporting artifact вместо несуществующего execution-context API",
        });
        Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
    var after = (await client.GetFromJsonAsync<ProcessDto>(endpoint))!;
    Check(after.SourceText == proposed, "Saved source differs from verified proposal.");
    await File.WriteAllTextAsync(Path.Combine(output, "catalog-after.json"), JsonSerializer.Serialize(after, json));
    Console.WriteLine($"PASS versioned PUT/GET revision {before.DefinitionRevision} -> {after.DefinitionRevision}; no run refresh, response, launch or stop.");
    return;
}
Check(args.Length == 0, "Usage: [--capture | --apply]");
var root = Directory.CreateDirectory(Path.Combine(output, Guid.NewGuid().ToString("N"))).FullName;
await using var services = new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
    .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"))
    .AddSingleton<ProcessRunCancellation>().BuildServiceProvider();
var process = Definition.Create("OpenSpec binding fixture", "Publish the verified binding");
process.SetOpenCodeProfile("test/model", "Preserve actual approvals", null);
process.Blocks[0].AddStage("Plan", "Use the delivered OpenSpecContext.md and verify actual files before editing.");
var project = Project.Create("Isolated fixture", root);
var task = project.CreateTask("Verified OpenSpec binding", []);
task.StartProcess(process);
var run = task.CurrentProcessRun!;
var binding = $"# OpenSpecContext\ntaskId: {task.Id}\nmode: hybrid\nroot: {root}\nworktree: {root}\nstore: null\nchange: fixture-task-change\nschema: spec-driven";
task.CompleteCurrentProcessStage(new(null, null, "Уточните привязку", "Earlier unresolved binding", null)
{
    Artifacts = [new("OpenSpecContext.md", "# Old binding\nchange: unknown") { DocumentType = ArtifactDocumentType.Supporting }],
});
var obsolete = run.Artifacts.Single().Id;
task.SubmitProcessUserResponse("Привязка подтверждена для этой задачи");
task.CompleteCurrentProcessStage(new(null, null, null, "Verified binding published", null)
{
    WorkingDirectory = root,
    Artifacts = [new("OpenSpecContext.md", binding, obsolete) { DocumentType = ArtifactDocumentType.Supporting }],
});
var initialId = run.Artifacts.Last().Id;
var execution = run.CurrentStageExecutionId!.Value;
const string session = "ses_openspec_handoff";
run.SetOpenCodeChat(execution, session, "http://localhost:4096/session/" + session);
await using (var scope = services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
}
var transport = new BindingTransport(binding);
using var http = new HttpClient(transport);
var clientAgent = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
using var worker = Worker();
await worker.StartAsync(default);
ProcessRun waiting;
try { waiting = await WaitFor(ProcessRunStatus.WaitingForUser); }
finally { await worker.StopAsync(default); }
Check(transport.WorkIds.SequenceEqual([initialId]), "The next Stage did not receive the exact latest binding before work.");
var resumedId = waiting.Artifacts.Last().Id;
Check(waiting.Artifacts.Last().SourceArtifactId == initialId, "The binding was duplicated instead of versioned.");
await using (var scope = services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var current = (await runs.GetForProjectTaskAsync(task.Id, default))!;
    task.RestoreProcessRun(current);
    task.SubmitProcessUserResponse("Продолжай проверку");
    await runs.SaveAsync(task.Id, current, default);
}
// New worker AND HTTP client simulate restart. Durable remote message IDs are retained by the transport.
using var restartedHttp = new HttpClient(transport, disposeHandler: false);
var restartedClient = new OpenCodeSessionClient(restartedHttp, Options.Create(new OpenCodeServerOptions()));
using var restarted = Worker(restartedClient);
await restarted.StartAsync(default);
ProcessRun completed;
try { completed = await WaitFor(ProcessRunStatus.Completed); }
finally { await restarted.StopAsync(default); }
Check(transport.WorkIds.SequenceEqual([initialId, resumedId]) && transport.FormattingIds.SequenceEqual(transport.WorkIds), "Resume/formatting used stale binding.");
Check(transport.Deliveries.SequenceEqual([initialId, resumedId]) && !transport.Deliveries.Contains(obsolete), "Duplicate or obsolete binding delivery.");
Check(completed.Artifacts.Count(item => item.Kind == ProcessArtifactKind.Markdown) == 3 && completed.WorkingDirectory == root && completed.StageExecutions.Last().Id == execution &&
    completed.StageExecutions.Last().OpenCodeChat!.SessionId == session, "Restart changed the worktree, execution or artifact chain.");
await File.WriteAllTextAsync(Path.Combine(output, "outgoing.json"), JsonSerializer.Serialize(transport.Payloads, json));
Console.WriteLine("PASS SQLite -> next Stage -> HTTP work/formatting -> worker/client restart: exact binding ID/body, latest-only delivery, version chain and same chat/worktree; no model/CLI/runtime calls.");

OpenCodeProcessRunWorker Worker(OpenCodeSessionClient? agent = null) => new(services.GetRequiredService<IServiceScopeFactory>(), agent ?? clientAgent,
    services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
async Task<ProcessRun> WaitFor(ProcessRunStatus expected)
{
    var watch = Stopwatch.StartNew();
    while (true)
    {
        await using var scope = services.CreateAsyncScope();
        var actual = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
        if (actual.Status == expected) return actual;
        if (actual.Status == ProcessRunStatus.Blocked || watch.Elapsed > TimeSpan.FromSeconds(20))
            throw new InvalidOperationException($"Expected {expected}, got {actual.Status}: {actual.Error}");
        await Task.Delay(30);
    }
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class BindingTransport(string binding) : HttpMessageHandler
{
    private const string Marker = "Authoritative latest Markdown versions (use these IDs for replacesArtifactId): ";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly List<object> messages = [];
    private readonly Dictionary<Guid, string> editions = [];
    private ProcessStageResult? result;
    public List<Guid> WorkIds { get; } = [];
    public List<Guid> FormattingIds { get; } = [];
    public List<Guid> Deliveries { get; } = [];
    public List<object> Payloads { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status" || request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Json(messages.ToArray());
        if (request.Method != HttpMethod.Post || !(path.EndsWith("/message") || path.EndsWith("/prompt_async")))
            throw new InvalidOperationException("Unexpected HTTP operation: " + request);
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var id = body.RootElement.GetProperty("messageID").GetString()!;
        var text = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
        Payloads.Add(new { id, text });
        messages.Add(new { info = new { id, role = "user" }, parts = Array.Empty<object>() });
        if (id.Contains("_document_", StringComparison.Ordinal))
        {
            using var document = JsonDocument.Parse(text[(text.IndexOf('\n') + 1)..]);
            var artifact = document.RootElement;
            var artifactId = artifact.GetProperty("artifactId").GetGuid();
            if (artifact.GetProperty("name").GetString() != "OpenSpecContext.md" || artifact.GetProperty("documentType").GetString() != "Supporting")
                throw new InvalidOperationException("Binding metadata lost.");
            Deliveries.Add(artifactId);
            editions.Add(artifactId, artifact.GetProperty("markdown").GetString()!);
        }
        if (path.EndsWith("/prompt_async"))
        {
            var marker = text.LastIndexOf(Marker, StringComparison.Ordinal);
            if (marker < 0) throw new InvalidOperationException("No authoritative edition registry before work.");
            using var registry = JsonDocument.Parse(text[(marker + Marker.Length)..]);
            var artifact = registry.RootElement.EnumerateArray().Single();
            var currentId = artifact.GetProperty("artifactId").GetGuid();
            if (!editions.TryGetValue(currentId, out var content)) throw new InvalidOperationException("Work began before binding delivery.");
            string answer;
            if (id.EndsWith("_work"))
            {
                WorkIds.Add(currentId);
                var expected = binding + (WorkIds.Count == 1 ? "" : "\nverified: fixture");
                if (content != expected) throw new InvalidOperationException("Binding content changed or stale edition supplied.");
                result = new(null, null, WorkIds.Count == 1 ? "Проверьте план" : null, "Fixture evidence; not real approval or file verification", null)
                {
                    Artifacts = WorkIds.Count == 1
                        ? [new("OpenSpecContext.md", binding + "\nverified: fixture", currentId) { DocumentType = ArtifactDocumentType.Supporting }]
                        : [],
                };
                answer = "Verified fixture delivery; no actual OpenSpec edits.";
            }
            else { FormattingIds.Add(currentId); answer = JsonSerializer.Serialize(result, Options); }
            messages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                parts = new[] { new { type = "text", text = answer } } });
        }
        return Json(new { });
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, Options), Encoding.UTF8, "application/json") };
}
