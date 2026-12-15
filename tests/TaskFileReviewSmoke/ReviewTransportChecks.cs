using System.Net;
using System.Text;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.FileComments;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

internal static class ReviewTransportChecks
{
    public static async Task RunAsync(string output, string repository, string worktree, CancellationToken token)
    {
        using var transport = new ReviewTransport(worktree);
        using var http = new HttpClient(transport);
        var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
        await using var services = new ServiceCollection().AddLogging(log => log.AddConsole().SetMinimumLevel(LogLevel.Error))
            .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "transport.db")).AddGitWorkspaces()
            .AddSingleton<ProcessRunCancellation>().AddScoped<TaskFileCommentService>().AddScoped<TaskFileReviewService>().BuildServiceProvider();
        Guid projectId, taskId; Guid markdownId; Guid firstFileId, secondFileId, hiddenId;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            var process = TodoGraph.Domain.Processes.Process.Create("Review transport", "Prepare review"); process.SetOpenCodeProfile("fixture/model", "Keep scope", null);
            var block = process.Blocks[0]; var stage = block.AddStage("Internal review", "Assess applicability and ask for acceptance");
            block.ConfigureStageBehavior(stage.Id, "Actual human acceptance", new([new("finish", "Finish", null, true)], [],
                [new("approve", "Accept", true), new("revise", "Revise", false, ArtifactDocumentType.EngineeringDecisions)], true));
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
            var project = Project.Create("Transport fixture", repository); projectId = project.Id;
            var task = project.CreateTask("Keep exact file and Markdown IDs", []); taskId = task.Id; task.SetTaskContext(null, "main"); task.SetWorktree(worktree, "task/review");
            task.StartProcess(process);
            task.CompleteCurrentProcessStage(new(null, null, null, "Code prepared", null) { WorkingDirectory = worktree,
                Artifacts = [new("Engineering.md", "# Fixture") { DocumentType = ArtifactDocumentType.EngineeringDecisions }] });
            task.CompleteCurrentProcessStage(new(null, null, "Review", "Need human review", null) { Decision = new(false, "Human needed", null) });
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
            var run = task.CurrentProcessRun!;
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, run, token);
            var artifactComment = await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().AddAsync(run.Id, run.Artifacts.Single(item => item.DocumentType == ArtifactDocumentType.EngineeringDecisions).Id, "Markdown feedback", null, token);
            markdownId = artifactComment.Id;
            run.RecordReviewFeedback(run.CurrentStageExecutionId!.Value, "Explicitly submitted Markdown fixture; Comment ID: " + markdownId, [markdownId]);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, run, token);
        }
        async Task<TaskFileCommentDetail> Add(string text, TaskFileCommentLine? line = null)
        {
            await using var scope = services.CreateAsyncScope(); var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
            var diff = await scope.ServiceProvider.GetRequiredService<IGitDiffReader>().ReadAsync(repository, worktree, "main", false, token);
            var file = diff.Files.Single(item => item.Path == "code.txt");
            return await scope.ServiceProvider.GetRequiredService<TaskFileCommentService>().AddAsync(projectId, taskId, new(Guid.NewGuid(), run.Id, file.Id, file.Version!, text, line), token);
        }
        var inline = await Add("FILE-FIRST-ORIGINAL-CONTEXT", new("New", 1)); firstFileId = inline.Id;
        transport.ExpectedInlineContext = JsonSerializer.Serialize(inline.Target.Line, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        secondFileId = (await Add("FILE-SECOND-ORIGINAL-CONTEXT")).Id;
        hiddenId = (await Add("PASSIVE-NEVER-SEND-TO-AGENT")).Id;
        async Task Submit(Guid id)
        {
            await using var scope = services.CreateAsyncScope(); var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
            await scope.ServiceProvider.GetRequiredService<TaskFileReviewService>().SubmitAsync(projectId, taskId,
                new(Guid.NewGuid(), run.Id, run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, [id]), token);
        }
        async Task<ProcessRun> RunWorker()
        {
            var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
            EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> diagnose = (_, args) =>
            {
                if (args.Exception is not OperationCanceledException) failures.Enqueue(args.Exception.ToString());
            };
            AppDomain.CurrentDomain.FirstChanceException += diagnose;
            using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
                services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
            await worker.StartAsync(token);
            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token); wait.CancelAfter(TimeSpan.FromSeconds(20));
                while (true)
                {
                    await using var scope = services.CreateAsyncScope();
                    var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, wait.Token))!;
                    if (run.Status == ProcessRunStatus.WaitingForUser) return run;
                    Check(run.Status == ProcessRunStatus.Running, "Worker blocked: " + run.Error + "; recent exceptions=" + string.Join("\n", failures.TakeLast(3)));
                    await Task.Delay(30, wait.Token);
                }
            }
            finally { await worker.StopAsync(CancellationToken.None); AppDomain.CurrentDomain.FirstChanceException -= diagnose; }
        }
        await Submit(firstFileId);
        var first = await RunWorker(); var session = first.CurrentStageExecution!.OpenCodeChat;
        Check(transport.WorkIds.Count == 1 && transport.AllIds.ToHashSet().SetEquals([markdownId, firstFileId]), "Initial pre-work exact selected IDs");
        var firstReport = first.Artifacts.Single(item => item.DocumentType == ArtifactDocumentType.ReviewResolution);
        Check(firstReport.ReviewDetails!.CommentIds.ToHashSet().SetEquals([markdownId, firstFileId]), "Initial mixed resolution saved");
        await Submit(secondFileId);
        var second = await RunWorker();
        Check(second.CurrentStageExecution!.OpenCodeChat == session && transport.WorkIds.Count == 2 && transport.ContextCount == 1,
            "Same-chat resume or context dedupe changed");
        Check(transport.AllIds.ToHashSet().SetEquals([markdownId, firstFileId, secondFileId]) && !transport.AllIds.Contains(hiddenId), "Submitted-only context on continuation");
        var reports = second.Artifacts.Where(item => item.DocumentType == ArtifactDocumentType.ReviewResolution).OrderBy(item => item.CreatedAt).ToArray();
        Check(reports.Length == 2 && reports[1].SourceArtifactId == reports[0].Id && reports[1].ReviewDetails!.CommentIds.ToHashSet().SetEquals(transport.AllIds), "Evolving resolution lost earlier replies");
        Check(transport.Texts.All(text => !text.Contains("PASSIVE-NEVER-SEND-TO-AGENT")), "Passive file note leaked to work context");

        await File.WriteAllTextAsync(Path.Combine(output, "transport-result.json"), JsonSerializer.Serialize(new { transport.WorkIds, transport.ContextCount,
            submittedIds = transport.AllIds, hiddenId, sameChat = true, beforeWorkPolicy = true, liveModelCalled = false }), token);
        Console.WriteLine("PASS actual ordinary worker/client transport: new-chat and restarted same-chat resume receive selected original feedback before work, exact mixed IDs/ReviewResolution revision.");
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    private sealed class ReviewTransport(string directory) : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private const string Marker = "Authoritative latest Markdown versions (use these IDs for replacesArtifactId): ";
        private readonly List<object> messages = [];
        private readonly Dictionary<Guid, string> editions = [];
        private ProcessStageResult? result;
        public List<string> WorkIds { get; } = [];
        public HashSet<Guid> AllIds { get; } = [];
        public List<string> Texts { get; } = [];
        public int ContextCount;
        public string ExpectedInlineContext = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            try { return await HandleAsync(request, token); }
            catch (Exception error) { Console.Error.WriteLine($"Fixture transport failure {request.Method} {request.RequestUri}: {error}"); throw; }
        }

        private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/session" && request.Method == HttpMethod.Get) return Reply(Array.Empty<object>());
            if (path == "/session" && request.Method == HttpMethod.Post) return Reply(new { id = "ses_file_review_fixture", directory });
            if (path is "/permission" or "/question") return Reply(Array.Empty<object>());
            if (path == "/session/status" || request.Method == HttpMethod.Patch) return Reply(new { });
            if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Reply(messages.ToArray());
            if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var id = body.RootElement.GetProperty("messageID").GetString()!;
                var text = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!; Texts.Add(text);
                messages.Add(new { info = new { id, role = "user" }, parts = Array.Empty<object>() });
                if (text.StartsWith("TodoGraph Stage execution context")) ContextCount++;
                if (id.Contains("_document_"))
                {
                    using var document = JsonDocument.Parse(text[(text.IndexOf('\n') + 1)..]);
                    editions[document.RootElement.GetProperty("artifactId").GetGuid()] = document.RootElement.GetProperty("markdown").GetString()!;
                }
                if (path.EndsWith("/prompt_async"))
                {
                    var system = body.RootElement.GetProperty("system").GetString()!;
                    Check(system.Contains("targetKind:\"WholeFile\"") && system.Contains("targetKind:\"DiffLine\"") && system.Contains("ORIGINAL FILE line number") &&
                        system.Contains("SAME exact file Comment IDs") && system.Contains("MetadataOnly"), "Pre-work inline instructions missing");
                    Check(editions.Values.Any(content => content.Contains("\"targetKind\":\"DiffLine\"") && content.Contains(ExpectedInlineContext)), "Exact server-read inline original missing BEFORE work/resume/recovery");
                    var markerAt = text.LastIndexOf(Marker, StringComparison.Ordinal); Check(markerAt >= 0, "No pre-work registry");
                    using var registry = JsonDocument.Parse(text[(markerAt + Marker.Length)..]);
                    var documents = registry.RootElement.EnumerateArray().ToArray();
                    foreach (var feedback in documents.Where(item => item.GetProperty("documentType").GetString() == "ReviewFeedback"))
                    {
                        var feedbackId = feedback.GetProperty("artifactId").GetGuid(); Check(editions.ContainsKey(feedbackId), "Feedback not delivered BEFORE work");
                        foreach (var commentId in feedback.GetProperty("reviewDetails").GetProperty("CommentIds").EnumerateArray()) AllIds.Add(commentId.GetGuid());
                    }
                    string answer;
                    if (id.EndsWith("_work"))
                    {
                        WorkIds.Add(id); Check(AllIds.Count >= 2, "No mixed feedback input");
                        var previous = documents.SingleOrDefault(item => item.GetProperty("documentType").GetString() == "ReviewResolution");
                        Guid? priorId = previous.ValueKind == JsonValueKind.Undefined ? null : previous.GetProperty("artifactId").GetGuid();
                        result = new(null, null, "Review the reported applicability; this is not acceptance", "Fixture analysis recorded", null)
                        {
                            Decision = new(false, "Still requires human acceptance", null),
                            Artifacts = [new("Review.md", "# Fixture applicability analysis", priorId) { DocumentType = ArtifactDocumentType.ReviewResolution,
                                ReviewResponses = AllIds.Select(commentId => new ReviewCommentResponse(commentId, ReviewCommentOutcome.Planned,
                                    "Fixture analysis only", "Supplied original feedback inspected", "Regression planned, not implemented")).ToArray() }],
                        };
                        answer = "Applicability assessed; human decision remains.";
                    }
                    else answer = JsonSerializer.Serialize(result, Json);
                    messages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                        parts = new[] { new { type = "text", text = answer } } });
                }
                return Reply(new { });
            }
            throw new Exception("Unexpected native request " + request.Method + " " + request.RequestUri);
        }
        private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, Json), Encoding.UTF8, "application/json") };
    }
}
