using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "itr155-documents", Guid.NewGuid().ToString("N")))).FullName;
foreach (var hasCriterion in new[] { false, true })
{
    await using var services = new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
        .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, $"{hasCriterion}.db"))
        .AddSingleton<IServer>(new AdvertisedServer())
        .AddSingleton<ProcessRunCancellation>().BuildServiceProvider();
    var definition = Definition.Create("Document context", "Record the baseline");
    definition.SetOpenCodeProfile("test/model", "Use the confirmed task scope", null);
    var stage = definition.Blocks[0].AddStage("Check baseline", "Update Baseline.md using verified refs and SHA");
    if (hasCriterion) definition.Blocks[0].UpdateStageCompletionCriteria(stage.Id, "Baseline evidence recorded");
    var project = Project.Create("Document fixture", root);
    var task = project.CreateTask("Update database-backed baseline", []);
    task.StartProcess(definition);
    var run = task.CurrentProcessRun!;
    task.CompleteCurrentProcessStage(new(null, null, "Уточните родительскую ветку", "Initial baseline", null)
    {
        Artifacts = [new("Baseline.md", "# Старая база") { DocumentType = ArtifactDocumentType.Supporting, Role = ArtifactRole.Reference },
            new("Guide.md", "# Unchanged evidence\n" + new string('x', 20_000)) { DocumentType = ArtifactDocumentType.Supporting, Role = ArtifactRole.Material }],
    });
    var oldId = run.Artifacts.Single(item => item.Name == "Baseline.md").Id;
    var guideId = run.Artifacts.Single(item => item.Name == "Guide.md").Id;
    task.SubmitProcessUserResponse("feature/parent");
    task.CompleteCurrentProcessStage(new(null, null, null, "Parent established", null)
    {
        Artifacts = [new("Baseline.md", "# Подтверждённая база", oldId) { DocumentType = ArtifactDocumentType.Supporting }],
    });
    var initialId = run.Artifacts.Last().Id;
    var execution = run.CurrentStageExecutionId!.Value;
    var session = "ses_documents_" + hasCriterion;
    run.SetOpenCodeChat(execution, session, "http://localhost:4096/session/" + session);
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
    }
    var transport = new DocumentTransport(hasCriterion, ArtifactRoleInstructions.Describe(AdvertisedServer.Address, project.Id, task.Id, run.Id));
    using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
        services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(default);
    try
    {
        var waiting = await WaitFor(ProcessRunStatus.WaitingForUser);
        Check(transport.WorkEditionIds.SequenceEqual([initialId]), "Initial work did not receive the exact latest database edition.");
        var resumedId = waiting.Artifacts.Last().Id;
        Check(waiting.Artifacts.Last().SourceArtifactId == initialId, "Initial work did not revise the existing Baseline.md.");
        await worker.StopAsync(default);
        await using (var scope = services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var current = (await runs.GetForProjectTaskAsync(task.Id, default))!;
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessArtifacts.Where(item => item.Id == resumedId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Role, ArtifactRole.Material));
            task.RestoreProcessRun(current);
            task.SubmitProcessUserResponse("База подтверждена, продолжай");
            await runs.SaveAsync(task.Id, current, default);
        }
        using var restartedWorker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
            services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await restartedWorker.StartAsync(default);
        ProcessRun completed;
        try { completed = await WaitFor(ProcessRunStatus.Completed); }
        finally { await restartedWorker.StopAsync(default); }
        Check(transport.WorkEditionIds.SequenceEqual([initialId, resumedId]), "Resumed work used a stale edition or only received IDs during formatting.");
        Check(transport.FormattedEditionIds.SequenceEqual(transport.WorkEditionIds), "Work and formatting received different document snapshots.");
        Check(completed.Artifacts.Count == 5 && completed.LatestMarkdownArtifactIds().Count == 2 &&
            completed.Artifacts.Last().SourceArtifactId == resumedId && completed.Artifacts.Last().Content == "# Проверенная база 2",
            "Baseline revisions were duplicated or not persisted against exact latest IDs.");
        Check(completed.CurrentStageExecutionId is null && completed.StageExecutions.Last().Id == execution &&
            completed.StageExecutions.Last().OpenCodeChat!.SessionId == session, "Continuation changed the execution/chat.");
        Check(transport.Context.Contains("stored in the TodoGraph database") && transport.WorkInstructionsExplainStorage,
             "The agent is not told how to locate/revise database documents without asking for a path or ID.");
        Check(transport.WorkRoles.SequenceEqual(["Reference", "Material"]), "New work did not receive the user's current artifact role after continuation.");
        Check(transport.DocumentDeliveries.Count == 3 && transport.DocumentDeliveries.Count(id => id == guideId) == 1 &&
            transport.DocumentDeliveries.Count(id => id == initialId) == 1 && transport.DocumentDeliveries.Count(id => id == resumedId) == 1 &&
            !transport.DocumentDeliveries.Contains(oldId), "Unchanged/superseded document content was sent again after restart.");
        Check(!transport.PromptContainsDocumentText,
            "Full document content leaked into repeated context/work/formatting prompts.");
        Console.WriteLine($"PASS: each document edition is delivered once before work; restart sends only changed editions; compact work/formatting registries preserve exact revisions; criterion={hasCriterion}; prompt characters={transport.PromptCharacters}.");
    }
    finally { await worker.StopAsync(default); }

    async Task<ProcessRun> WaitFor(ProcessRunStatus status)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            await using var scope = services.CreateAsyncScope();
            var actual = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
            if (actual.Status == status) return actual;
            if (actual.Status == ProcessRunStatus.Blocked || watch.Elapsed > TimeSpan.FromSeconds(15))
                throw new InvalidOperationException($"Expected {status}, got {actual.Status}: {actual.Error}");
            await Task.Delay(30);
        }
    }
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class DocumentTransport(bool hasCriterion, string artifactAccess) : HttpMessageHandler
{
    private const string Marker = "Authoritative latest Markdown versions (use these IDs for replacesArtifactId): ";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly List<object> messages = [];
    private ProcessStageResult? result;
    public List<Guid> WorkEditionIds { get; } = [];
    public List<string> WorkRoles { get; } = [];
    public List<Guid> FormattedEditionIds { get; } = [];
    public List<Guid> DocumentDeliveries { get; } = [];
    private readonly Dictionary<Guid, string> editions = [];
    public int PromptCharacters;
    public bool PromptContainsDocumentText;
    public string Context = "";
    public bool WorkInstructionsExplainStorage;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status" || request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Json(messages.ToArray());
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var id = body.RootElement.GetProperty("messageID").GetString()!;
            var text = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
            messages.Add(new { info = new { id, role = "user" }, parts = Array.Empty<object>() });
            if (text.StartsWith("TodoGraph Stage execution context")) Context = text;
            if (id.Contains("_document_", StringComparison.Ordinal))
            {
                using var edition = JsonDocument.Parse(text[(text.IndexOf('\n') + 1)..]);
                var artifactId = edition.RootElement.GetProperty("artifactId").GetGuid();
                DocumentDeliveries.Add(artifactId);
                editions[artifactId] = edition.RootElement.GetProperty("markdown").GetString()!;
            }
            if (path.EndsWith("/prompt_async"))
            {
                var system = body.RootElement.GetProperty("system").GetString()!;
                if (!text.Contains(artifactAccess, StringComparison.Ordinal) || !system.Contains("fresh screenshot", StringComparison.Ordinal) ||
                    !system.Contains("classify it yourself", StringComparison.Ordinal) || !system.Contains("actual artifact", StringComparison.Ordinal) ||
                    !system.Contains("ORIGINAL artifact", StringComparison.Ordinal))
                    throw new InvalidOperationException("Initial/resumed work or formatting lacks current classification/freshness policy and exact scoped artifact access.");
                PromptCharacters += text.Length;
                PromptContainsDocumentText |= text.Contains(new string('x', 100)) || text.Contains("# Подтверждённая база") || text.Contains("# Проверенная база");
                if (!text.Contains(Marker)) throw new InvalidOperationException("Work/formatting turn lacks authoritative current document IDs.");
                using var documents = JsonDocument.Parse(text[(text.LastIndexOf(Marker, StringComparison.Ordinal) + Marker.Length)..]);
                if (documents.RootElement.GetArrayLength() != 2) throw new InvalidOperationException("Superseded document editions leaked into current metadata.");
                var baseline = documents.RootElement.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Baseline.md");
                var currentId = baseline.GetProperty("artifactId").GetGuid();
                if (baseline.GetProperty("name").GetString() != "Baseline.md") throw new InvalidOperationException("Baseline metadata missing.");
                if (baseline.TryGetProperty("markdown", out _) || !editions.ContainsKey(currentId))
                    throw new InvalidOperationException("The registry duplicates content or references an edition not delivered before work.");
                string answer;
                if (id.EndsWith("_work"))
                {
                    WorkEditionIds.Add(currentId);
                    WorkRoles.Add(baseline.GetProperty("role").GetString()!);
                    WorkInstructionsExplainStorage = text.Contains("stored in the TodoGraph database") &&
                        text.Contains("Do not ask the user") && text.Contains("replacesArtifactId:null");
                    var expected = WorkEditionIds.Count == 1 ? "# Подтверждённая база" : "# Проверенная база 1";
                    if (editions[currentId] != expected) throw new InvalidOperationException("Work saw stale content.");
                    result = new(null, null, WorkEditionIds.Count == 1 ? "Подтвердите проверенную базу" : null, "Baseline checked", null)
                    {
                        Artifacts = [new("Baseline.md", $"# Проверенная база {WorkEditionIds.Count}", currentId) { DocumentType = ArtifactDocumentType.Supporting }],
                        Decision = hasCriterion ? new(WorkEditionIds.Count > 1, "Evidence recorded", null) : null,
                    };
                    answer = "Baseline checked using supplied database edition.";
                }
                else
                {
                    FormattedEditionIds.Add(currentId);
                    answer = JsonSerializer.Serialize(result, Options);
                }
                messages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = answer } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected document request: {request.Method} {path}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, Options), Encoding.UTF8, "application/json") };
}

sealed class AdvertisedServer : IServer
{
    public const string Address = "http://127.0.0.1:52389";
    public IFeatureCollection Features { get; } = new FeatureCollection();
    public AdvertisedServer()
    {
        var addresses = new ServerAddressesFeature();
        addresses.Addresses.Add(Address);
        Features.Set<IServerAddressesFeature>(addresses);
    }
    public Task StartAsync<TContext>(Microsoft.AspNetCore.Hosting.Server.IHttpApplication<TContext> application, CancellationToken cancellationToken) where TContext : notnull => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public void Dispose() { }
}
