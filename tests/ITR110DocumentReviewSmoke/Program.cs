using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/verify-document-review.ps1 with a unique -SessionId; this smoke shares build outputs.");
var scenario = args.ElementAtOrDefault(2) ?? "all";
if (scenario is not ("lines" or "all" or "images")) throw new ArgumentException("Select lines, all or images.");
var root = Directory.CreateDirectory(Path.Combine(args[0], $"document-review-{Guid.NewGuid():N}")).FullName;
try
{
    const string oldWorkflowJson = """{"transitions":[{"id":"finish","label":"Finish","targetStageId":null,"requiresCompletion":true}],"fields":[],"actions":[{"id":"approve","label":"Approve","isApproval":true}],"requiresApproval":true}""";
    Check(ProcessStageWorkflow.FromJson(oldWorkflowJson)!.ToJson() == oldWorkflowJson,
        "The optional feedback-action setting changed historical workflow bytes/hash content.");
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath(Environment.GetEnvironmentVariable("TODOGRAPH_SMOKE_UI") ?? "src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "documents.db"));
    builder.Services.AddSignalR(); builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>(); builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>(); builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new DocumentTransport(root, receiptOnly: scenario == "images");
    using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(client);
    await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles();
    app.MapProcessEndpoints(); app.MapProjectEndpoints(); app.MapProcessRunEndpoints(); app.MapInboxEndpoints(); app.MapGitLabReviewEndpoints();
    app.MapFallbackToFile("index.html");
    var definition = Definition.Create("Document review fixture", "Implement actual choices");
    definition.SetOpenCodeProfile("test/model", "Publish accepted requirements and actual engineering decisions", null);
    var block = definition.Blocks[0]; block.UpdateStageTitle(block.Stages[0].Id, "Development fixture");
    var review = block.AddStage("Review fixture", "Review engineering decisions");
    var mr = block.AddStage("MR fixture", "Ask the user for own MR");
    var analysis = block.AddStage("Analysis fixture", "Analyze each remark, root cause and prevention before code changes");
    block.ConfigureStageBehavior(analysis.Id, "Every submitted remark has evidence and a prevention plan", new ProcessStageWorkflow(
        [new("develop", "Fix confirmed code issues", block.Stages[0].Id, true), new("review", "Show a rejected remark explanation", review.Id, true)], [], [], false));
    block.ConfigureStageBehavior(review.Id, "The human accepted current engineering decisions", new ProcessStageWorkflow(
        [new("revise", "Analyze before fixing", analysis.Id, false), new("mr", "Prepare MR", mr.Id, true)], [new("comment", "Общее замечание по коду", StageInputKind.Multiline, false)],
        [new("approve", "Результат принят, к MR", true), new("revise", "Нужны исправления", false, ArtifactDocumentType.EngineeringDecisions)], true));
    var legacyDefinition = Definition.Create("Legacy documents", "Ask for review"); legacyDefinition.SetOpenCodeProfile("test/model", "Keep old content", null);
    var project = Project.Create("Document UI smoke", root);
    var legacy = project.CreateTask("Legacy material", []); legacy.StartProcess(legacyDefinition);
    const string oldContent = "    preserve indentation\r\n\r\nAccepted legacy requirement\r\n";
    legacy.CompleteCurrentProcessStage(new(null, null, "Review legacy", "Legacy version", null) { Artifacts = [new("Legacy.md", oldContent)] });
    var legacyArtifact = legacy.CurrentProcessRun!.Artifacts.Single();
    Guid legacyCommentId;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync();
        Check(!db.Database.HasPendingModelChanges(), "Migration snapshot must match runtime model.");
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(legacyDefinition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(legacy.Id, legacy.CurrentProcessRun, CancellationToken.None);
        legacyCommentId = (await scope.ServiceProvider.GetRequiredService<ArtifactReviewHandler>().AddAsync(project.Id, legacy.Id,
            legacy.CurrentProcessRun.Id, legacyArtifact.Id, "General legacy comment", null, CancellationToken.None))!.Id;
        var migrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var index = Array.FindIndex(migrations, item => item.EndsWith(scenario == "images" ? "AddArtifactCommentImages" : "AddDocumentPurposesAndLineComments"));
        Check(index > 0, "New document migration is missing.");
        await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]); db.ChangeTracker.Clear(); await db.Database.MigrateAsync();
    }
    Guid taskId; Guid oldEngineeringId; Guid currentEngineeringId; Guid requirementId;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
        var task = savedProject.CreateTask("Read one current engineering document", []); taskId = task.Id; task.StartProcess(definition);
        task.CompleteCurrentProcessStage(new(null, null, null, "Actual implementation done", null) { Artifacts = [
            new("Requirements.md", "# Requirements\r\n\r\nAccepted behavior\r\nScope boundary\r\n") { DocumentType = ArtifactDocumentType.Requirements },
            new("Engineering.md", "# Obsolete engineering body\nOld choice\n") { DocumentType = ArtifactDocumentType.EngineeringDecisions },
            new("Baseline.md", "# Current baseline\nSupporting evidence") { DocumentType = ArtifactDocumentType.Supporting }
        ] });
        var run = task.CurrentProcessRun!;
        oldEngineeringId = run.Artifacts.Single(item => item.DocumentType == ArtifactDocumentType.EngineeringDecisions).Id;
        requirementId = run.Artifacts.Single(item => item.DocumentType == ArtifactDocumentType.Requirements).Id;
        await projects.SaveChangesAsync(CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<ArtifactReviewHandler>().AddAsync(project.Id, task.Id, run.Id, oldEngineeringId,
            "Old edition remark", new(2, 2, "Old choice"), CancellationToken.None);
        task.CompleteCurrentProcessStage(ReviewResult("# Engineering decisions current\n\nActual transaction choice\nOwn scope only\n\n```csharp\nDoWork();\n```\n<script>window.untrustedDocument=true</script>\n\n- First **bold** item\n- Second item\n\n[Reference][ref]\n\n| Column | Other |\n| --- | --- |\n| Value | Detail |\n\n[ref]: https://example.com\n\n**Across\nsource lines**\n\n- Parent\n  continuation with *emphasis*\n  - Nested item", oldEngineeringId));
        currentEngineeringId = run.Artifacts.Last().Id;
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, CancellationToken.None);
    }
    app.MapPost("/smoke/document-revision", async (IProjectRepository projects, IProcessRunRepository runs) =>
    {
        var p = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!; var task = p.Tasks.Single(item => item.Id == taskId);
        var run = (await runs.GetForProjectTaskAsync(taskId, CancellationToken.None))!; task.RestoreProcessRun(run);
        var current = run.Artifacts.Single(item => item.DocumentType == ArtifactDocumentType.EngineeringDecisions && run.LatestMarkdownArtifactIds().Contains(item.Id));
        task.SubmitProcessUserResponse("Another reviewer requested a documentation clarification");
        task.CompleteCurrentProcessStage(ReviewResult("# New engineering edition\n\nThe current text moved\nDifferent current scope\n", current.Id));
        await runs.SaveAsync(taskId, run, CancellationToken.None); return new { ok = true };
    });
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{taskId}/process-run";
    var runDto = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
    var prefix = $"/api/projects/{project.Id}/tasks/{taskId}/process-runs/{runDto.Id}/artifacts";
    foreach (var anchor in new[] { new MarkdownCommentAnchor(0, 1, "bad"), new(3, 200, "bad") })
        Check((await caller.PostAsJsonAsync($"{prefix}/{currentEngineeringId}/comments", new { text = "Invalid", anchor })).StatusCode == HttpStatusCode.BadRequest,
            "Invalid line range was accepted.");
    Check((await caller.PostAsJsonAsync($"{prefix}/{currentEngineeringId}/comments", new { text = "Mismatch", anchor = new MarkdownCommentAnchor(3, 4, "wrong quote") })).StatusCode == HttpStatusCode.Conflict,
        "Mismatched quote was accepted.");
    var crlfComment = await caller.PostAsJsonAsync($"{prefix}/{requirementId}/comments", new { text = "CRLF normalized anchor", anchor = new MarkdownCommentAnchor(3, 4, "Accepted behavior\nScope boundary") });
    crlfComment.EnsureSuccessStatusCode();
    Check((await crlfComment.Content.ReadFromJsonAsync<ArtifactCommentDto>())!.Anchor!.QuotedText == "Accepted behavior\nScope boundary", "CRLF anchor did not round trip.");
    var blank = await caller.PostAsJsonAsync($"{prefix}/{currentEngineeringId}/comments", new { text = "Blank line comment", anchor = new MarkdownCommentAnchor(2, 2, "") });
    blank.EnsureSuccessStatusCode();
    var legacyRun = (await caller.GetFromJsonAsync<ProcessRunDto>($"/api/projects/{project.Id}/tasks/{legacy.Id}/process-run"))!;
    var legacyEndpoint = $"/api/projects/{project.Id}/tasks/{legacy.Id}/process-runs/{legacyRun.Id}";
    var legacyComments = (await caller.GetFromJsonAsync<ArtifactCommentDto[]>(legacyEndpoint + "/artifact-comments"))!;
    Check(legacyRun.Artifacts.Single().Content == oldContent && legacyRun.Artifacts.Single().DocumentType is null &&
          legacyComments.Single().Id == legacyCommentId && legacyComments.Single().Anchor is null, "Migration altered old content/comment semantics.");
    var adopted = await caller.PostAsJsonAsync(legacyEndpoint + $"/artifacts/{legacyArtifact.Id}/document-purpose", new { documentType = "Requirements" });
    adopted.EnsureSuccessStatusCode();
    var adoptedRun = (await adopted.Content.ReadFromJsonAsync<ProcessRunDto>())!;
    Check(adoptedRun.Status == ProcessRunStatus.WaitingForUser && adoptedRun.Artifacts.Count == 2 && adoptedRun.TaskLog.Count == legacyRun.TaskLog.Count &&
          adoptedRun.Artifacts.Last().Content == oldContent && adoptedRun.Artifacts.Last().SourceArtifactId == legacyArtifact.Id &&
          adoptedRun.Artifacts.Last().DocumentType == ArtifactDocumentType.Requirements, "Explicit legacy adoption rewrote content/history or resumed the workflow.");
    Check((await caller.PostAsJsonAsync($"{prefix}/{currentEngineeringId}/document-purpose", new { documentType = "Requirements" })).StatusCode == HttpStatusCode.Conflict,
        "An already-declared engineering document was relabeled as requirements.");
    var allCurrentIds = runDto.Artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown &&
        !runDto.Artifacts.Any(next => next.SourceArtifactId == item.Id)).Select(item => item.Id).ToArray();
    var commentsEndpoint = $"/api/projects/{project.Id}/tasks/{taskId}/process-runs/{runDto.Id}/artifact-comments";
    var savedCommentCount = (await caller.GetFromJsonAsync<ArtifactCommentDto[]>(commentsEndpoint))!.Length;
    var staleAction = await caller.PostAsJsonAsync(endpoint + "/continue", new { expectedRunId = runDto.Id,
        stageExecutionId = runDto.CurrentStageExecutionId, interactionId = Guid.NewGuid(), actionId = "revise",
        values = new Dictionary<string, string> { ["comment"] = "Must not become a saved feedback comment" }, artifactIds = allCurrentIds });
    Check(staleAction.StatusCode == HttpStatusCode.Conflict &&
        (await caller.GetFromJsonAsync<ArtifactCommentDto[]>(commentsEndpoint))!.Length == savedCommentCount &&
        !(await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!.Artifacts.Any(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback),
        "A stale feedback action persisted comments or a feedback artifact.");

    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), client,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(CancellationToken.None);
    try
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var value in new[] { "tests/ITR110DocumentReviewSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), taskId.ToString(),
            oldEngineeringId.ToString(), currentEngineeringId.ToString(), scenario }) start.ArgumentList.Add(value);
        using var browser = System.Diagnostics.Process.Start(start)!;
        try { await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(scenario == "lines" ? 45 : 100)); }
        catch (TimeoutException) {
            browser.Kill(entireProcessTree: true);
            using var diagnosticTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var diagnostic = await caller.GetFromJsonAsync<ProcessRunDto>(endpoint, diagnosticTimeout.Token);
            throw new TimeoutException($"Browser scenario '{scenario}' exceeded its deadline; run={diagnostic?.Status}, Stage={diagnostic?.CurrentStageId}, error={diagnostic?.Error}");
        }
        Check(browser.ExitCode == 0, $"Document browser scenario '{scenario}' failed.");
        if (scenario is "all" or "images") {
        var png = Convert.FromBase64String(await File.ReadAllTextAsync("tests/Fixtures/reply-image.png.base64"));
        Check(!transport.ReviewImageParts.IsEmpty, "No attached review image reached OpenCode.");
        foreach (var part in transport.ReviewImageParts)
        {
            var context = JsonSerializer.Deserialize<ArtifactCommentDto>(part.Context[(part.Context.IndexOf('\n') + 1)..], new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Check(part.Name == "Selected.png" && part.Bytes.SequenceEqual(png) && context?.ArtifactId == currentEngineeringId &&
                context.Text == "Please correct the actual implementation decision here" && context.Anchor == new MarkdownCommentAnchor(3, 4, "Actual transaction choice\nOwn scope only"),
                "Only the selected remark's image should reach OpenCode with its original edition, exact anchor and image bytes.");
        }
        }
        if (scenario == "all") {
        Check(transport.RemarkContext.Contains("Строки Markdown: 3–4") && transport.RemarkContext.Contains("Actual transaction choice\nOwn scope only") &&
              transport.RemarkContext.Contains("Актуальная редакция этого документа"), "The agent did not receive the exact original range/quote and latest edition.");
        var finished = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
        Check(finished.StageExecutions.Any(item => item.StageId == analysis.Id) &&
               finished.Artifacts.Any(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback) &&
               finished.Artifacts.Any(item => item.DocumentType == ArtifactDocumentType.ReviewResolution && item.ReviewDetails!.Responses.Any(reply => reply.Outcome == ReviewCommentOutcome.Planned)) &&
              finished.Artifacts.Where(item => item.DocumentType == ArtifactDocumentType.ReviewResolution).Last().ReviewDetails!.Responses.All(item => item.Outcome is ReviewCommentOutcome.Addressed or ReviewCommentOutcome.Rejected),
             "The separate analysis Stage or actual linked outcome artifacts were missing.");
        }
    }
    finally { using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await worker.StopAsync(stopTimeout.Token); }
    // Domain publication refuses fragmentation/retyping before mutating outputs.
    var check = project.CreateTask("Purpose invariants", []); check.StartProcess(definition);
    check.CompleteCurrentProcessStage(new(null, null, null, "Initial doc", null) { Artifacts = [new("Req.md", "# Accepted") { DocumentType = ArtifactDocumentType.Requirements }] });
    var existing = check.CurrentProcessRun!.Artifacts.Single();
    Reject(() => check.CompleteCurrentProcessStage(new(null, null, "Review", "Bad", null) { Decision = new(false, "Need review", null),
        Artifacts = [new("Another req.md", "Fragment") { DocumentType = ArtifactDocumentType.Requirements }] }));
    Reject(() => check.CompleteCurrentProcessStage(new(null, null, "Review", "Bad", null) { Decision = new(false, "Need review", null),
        Artifacts = [new("Changed.md", "Wrong purpose", existing.Id) { DocumentType = ArtifactDocumentType.EngineeringDecisions }] }));
    Check(check.CurrentProcessRun.Artifacts.Count == 1, "Rejected publication partly appended documents.");
    var idsToAnswer = new[] { Guid.NewGuid(), Guid.NewGuid() };
    var runForResponses = check.CurrentProcessRun;
    runForResponses.RecordReviewFeedback(runForResponses.CurrentStageExecutionId!.Value, "# Actual submitted fixture remarks", idsToAnswer);
    ReviewCommentResponse Reply(Guid id) => new(id, ReviewCommentOutcome.Planned, "Verified cause", "Read relevant code", "Add the missing regression");
    check.CompleteCurrentProcessStage(new(null, null, "Review analysis", "Analysis complete", null) { Decision = new(false, "Need human review", null),
        Artifacts = [new("Review.md", "# Root cause and prevention") { DocumentType = ArtifactDocumentType.ReviewResolution, ReviewResponses = idsToAnswer.Select(Reply).ToArray() }] });
    var report = runForResponses.Artifacts.Last();
    check.SubmitProcessUserResponse("Clarify the analysis");
    Reject(() => check.CompleteCurrentProcessStage(new(null, null, "Review", "Bad ID", null) { Decision = new(false, "Review", null),
        Artifacts = [new("Review.md", "# Unknown ID", report.Id) { DocumentType = ArtifactDocumentType.ReviewResolution, ReviewResponses = [Reply(Guid.NewGuid())] }] }));
    Reject(() => check.CompleteCurrentProcessStage(new(null, null, "Review", "Dropped prior reply", null) { Decision = new(false, "Review", null),
        Artifacts = [new("Review.md", "# Dropped ID", report.Id) { DocumentType = ArtifactDocumentType.ReviewResolution, ReviewResponses = [Reply(idsToAnswer[0])] }] }));
    foreach (var invalidReply in new[] { Reply(idsToAnswer[0]) with { Outcome = (ReviewCommentOutcome)99 },
        Reply(idsToAnswer[0]) with { Explanation = " " }, Reply(idsToAnswer[0]) with { Evidence = "" }, Reply(idsToAnswer[0]) with { Prevention = "" } })
        Reject(() => check.CompleteCurrentProcessStage(new(null, null, "Review", "Invalid reply details", null) { Decision = new(false, "Review", null),
            Artifacts = [new("Review.md", "# Incomplete decision", report.Id) { DocumentType = ArtifactDocumentType.ReviewResolution,
                ReviewResponses = [invalidReply, Reply(idsToAnswer[1])] }] }));
    Check(runForResponses.Artifacts.Count == 3, "Rejected responses overwrote prior feedback/decisions.");
    Console.WriteLine(scenario switch
    {
        "images" => "PASS (images): SQLite migration, original edition/line anchor, stored PNG bytes and selected-only OpenCode file delivery.",
        "lines" => "PASS (lines): real HTTP/SQLite migration/anchor compatibility, direct publication invariants and focused rendered-line browser scenario.",
        _ => "PASS (all): real HTTP/SQLite migrations, exact anchors/stale drafts, immutable feedback, analysis Planned -> Addressed/Rejected decisions and acceptance/review/MR routes."
    });
    await app.StopAsync();
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static ProcessStageResult ReviewResult(string markdown, Guid previous) => new(null, null, "Review current engineering decisions", "Current edition ready", null)
{ Decision = new(false, "Need human review", null), Artifacts = [new("Engineering.md", markdown, previous)] };
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
static void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; } throw new Exception("Invalid document publication was accepted."); }

sealed class DocumentTransport(string root, bool receiptOnly) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly ConcurrentDictionary<string, string> contexts = new();
    private readonly ConcurrentDictionary<string, string> comments = new();
    public string RemarkContext = "";
    public readonly ConcurrentBag<(string Name, byte[] Bytes, string Context)> ReviewImageParts = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/project") return Json(new[] { new { id = "fixture", worktree = root, sandboxes = Array.Empty<string>() } });
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status") return Json(new { });
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post) { var id = "ses_" + Guid.NewGuid().ToString("N"); messages[id] = []; return Json(new { id, directory = root }); }
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) { lock (messages[session]) return Json(messages[session].ToArray()); }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)); var payload = doc.RootElement.Clone();
             var id = payload.GetProperty("messageID").GetString()!; var text = payload.GetProperty("parts")[0].GetProperty("text").GetString()!;
             if (id.Contains("_review_image_", StringComparison.Ordinal))
                 foreach (var part in payload.GetProperty("parts").EnumerateArray().Where(item => item.GetProperty("type").GetString() == "file"))
                     ReviewImageParts.Add((part.GetProperty("filename").GetString()!, Convert.FromBase64String(part.GetProperty("url").GetString()!.Split(',')[1]), text));
            lock (messages[session]) messages[session].Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (text.StartsWith("TodoGraph Stage execution context")) contexts[session] = text;
            if (text.StartsWith("User comment:")) comments[session] = text;
        if (path.EndsWith("/prompt_async"))
            {
                var context = contexts[session]; var title = Regex.Match(context, @"Stage: (.+) \([0-9a-f-]+\); execution").Groups[1].Value;
                var result = new ProcessStageResult(null, null, null, "Controlled document action", null);
                var details = context.Split('\n').Where(line => line.StartsWith("Structured review context: "))
                    .Select(line => ReviewArtifactDetails.FromJson(line["Structured review context: ".Length..])!).ToArray();
                var previousReport = Regex.Matches(context, @"Artifact ID: ([0-9a-f-]+); name: Review decisions.md;");
                Guid? reportId = previousReport.Count > 0 ? Guid.Parse(previousReport[^1].Groups[1].Value) : null;
                var priorResponses = details.SelectMany(item => item.Responses).GroupBy(item => item.CommentId).ToDictionary(group => group.Key, group => group.Last());
                var latestInputs = details.LastOrDefault(item => item.Responses.Count == 0)?.CommentIds ?? [];
                var rejected = context.Contains("not a defect");
                if (title == "Analysis fixture" || title == "Development fixture")
                    foreach (var idToAnswer in latestInputs) priorResponses[idToAnswer] = new(idToAnswer,
                        title == "Analysis fixture" ? rejected ? ReviewCommentOutcome.Rejected : ReviewCommentOutcome.Planned : ReviewCommentOutcome.Addressed,
                        title == "Analysis fixture" ? "Root cause: the boundary scenario was omitted" : "Actual code decision corrected and checked",
                        "Inspected the code and the original requirement; checked the relevant branch",
                        "Add a regression case for the missing boundary and include it in the engineering checks");
                ProcessArtifactResult ResponseArtifact() => new("Review decisions.md", "# Review decisions\n\nRoot cause, per-comment result, actual evidence and prevention are explicit.", reportId)
                    { DocumentType = ArtifactDocumentType.ReviewResolution, ReviewResponses = priorResponses.Values.ToArray() };
                if (title == "Development fixture")
                {
                    var match = Regex.Matches(context, @"Artifact ID: ([0-9a-f-]+); name: Engineering.md;")[^1];
                    result = result with { Artifacts = [new("Engineering.md", "# Engineering after code fix\n\nFixed actual code choice\nVerified own scope", Guid.Parse(match.Groups[1].Value)), ResponseArtifact()] };
                }
                else if (title == "Analysis fixture") result = result with { Decision = new(true, "Explicit root cause and prevention were recorded", rejected ? "review" : "develop"), Artifacts = [ResponseArtifact()] };
                else if (title == "Review fixture")
                {
                    if (text.Contains("\"IsApproval\":true")) result = result with { Decision = new(true, "Actual current approval", "mr") };
                     else if (text.StartsWith("Continue the current Stage"))
                     {
                         RemarkContext = context + comments.GetValueOrDefault(session);
                         result = receiptOnly
                             ? result with { UserPrompt = "Review image received", Decision = new(false, "Evidence received, no code changes in this fixture", null) }
                             : result with { Decision = new(false, "Remarks need code fixes", "revise") };
                     }
                    else result = result with { UserPrompt = "Review corrected engineering choices", Decision = new(false, "Need actual human decision", null) };
                }
                else result = result with { UserPrompt = "Send own MR URL" };
                lock (messages[session]) messages[session].Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)) } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected document fixture call: {request.Method} {path}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
