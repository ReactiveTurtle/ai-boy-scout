using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
const string commitPrefix = "Локальный коммит после ";
const string checkpointPrefix = "Проверка rebase после ";
const string policy = "Коммит на этапе реализации не делай: сначала отдельная проверка rebase, затем отдельный локальный коммит слоя.";
string[] layers = ["Domain", "Application", "Infrastructure", "API", "UI"];
// Historical migration: its per-layer rebase prerequisite was superseded by ITR-182.
if (args.Contains("--apply")) throw new InvalidOperationException("Historical migration; use ITR182PostImplementationBaselineSmoke for the current catalog.");
var reference = ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-13.md")));
var referenceStages = reference.Blocks.SelectMany(block => block.Stages).ToArray();

ProcessDefinition Correct(ProcessDefinition original)
{
    var block = original.Blocks.Single(item => item.Stages.Any(stage => stage.Title == "Реализация: Domain"));
    var stages = block.Stages.ToList();
    foreach (var layer in layers)
    {
        var implementation = stages.Single(stage => stage.Title == "Реализация: " + layer);
        var checkpoint = stages.Single(stage => stage.Title == checkpointPrefix + layer);
        var successorTitle = layer == "UI" ? "Тестирование UI: Playwright-сценарии" : "Реализация: " + layers[Array.IndexOf(layers, layer) + 1];
        var successor = stages.Single(stage => stage.Title == successorTitle);
        var commit = stages.SingleOrDefault(stage => stage.Title == commitPrefix + layer)
            ?? referenceStages.Single(stage => stage.Title == commitPrefix + layer) with { Id = Guid.NewGuid() };
        var route = checkpoint.Workflow!.Transitions.Single(item => item.Id == "next");
        Check(route.TargetStageId == successor.Id || route.TargetStageId == commit.Id, "Custom checkpoint route; refusing to overwrite it.");
        Check(implementation.Workflow is null && implementation.BackwardLink is null, "Custom implementation routing; refusing to bypass it.");
        Check(stages.IndexOf(checkpoint) == stages.IndexOf(implementation) + 1, "Checkpoint must follow its implementation.");
        if (!stages.Any(stage => stage.Id == commit.Id)) stages.Insert(stages.IndexOf(checkpoint) + 1, commit);
        Check(stages.IndexOf(commit) == stages.IndexOf(checkpoint) + 1 && stages.IndexOf(successor) == stages.IndexOf(commit) + 1,
            "Commit must be between its checkpoint and the next layer.");
        stages[stages.IndexOf(checkpoint)] = checkpoint with { Workflow = new(
            checkpoint.Workflow.Transitions.Select(item => item.Id == "next" ? item with { TargetStageId = commit.Id,
                Label = "База проверена, закоммитить " + layer } : item).ToArray(),
            checkpoint.Workflow.Fields, checkpoint.Workflow.Actions, checkpoint.Workflow.RequiresApproval) };
        if (!implementation.Instructions.EndsWith(policy, StringComparison.Ordinal))
            stages[stages.IndexOf(implementation)] = implementation with { Instructions = implementation.Instructions + " " + policy };
    }
    var corrected = original with { Blocks = original.Blocks.Select(item => item.Id == block.Id ? item with { Stages = stages } : item).ToArray() };
    corrected.ValidateBudget();
    VerifyPreserved(original, corrected);
    return corrected;
}

async Task<ProcessDto> Apply(HttpClient http, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await http.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Отдельный локальный коммит каждого слоя реализации только после проверки rebase; выполненный rebase по-прежнему возвращает к Domain",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved process differs from the proposed source.");
    return saved;
}

if (args.Contains("--apply"))
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
    var before = (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!.Single(process => process.IsBuiltInDefault);
    var saved = await Apply(http, before);
    Check((await Apply(http, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated live apply changed the revision.");
    VerifyRoutes(ProcessTextCodec.Read(saved.SourceText));
    Console.WriteLine(JsonSerializer.Serialize(new { saved.Id, before = before.DefinitionRevision, after = saved.DefinitionRevision,
        stageCount = saved.Blocks.Sum(block => block.Stages.Count), commits = saved.Blocks.SelectMany(block => block.Stages)
            .Where(stage => stage.Title.StartsWith(commitPrefix)).Select(stage => new { stage.Id, stage.Title }) }));
    return;
}

var root = Directory.CreateDirectory(Path.Combine(args[0], $"post-layer-commit-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "process.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var old = reference with { Blocks = reference.Blocks.Select(block => block with { Stages = block.Stages
        .Where(stage => !stage.Title.StartsWith(commitPrefix)).Select(stage =>
        {
            var layer = layers.SingleOrDefault(item => stage.Title == checkpointPrefix + item);
            var result = stage with { Instructions = stage.Instructions.Replace(" " + policy, "") };
            if (layer is null) return result;
            var successorTitle = layer == "UI" ? "Тестирование UI: Playwright-сценарии" : "Реализация: " + layers[Array.IndexOf(layers, layer) + 1];
            return result with { Workflow = new(stage.Workflow!.Transitions.Select(route => route.Id == "next" ? route with
                { TargetStageId = block.Stages.Single(item => item.Title == successorTitle).Id, Label = "Old next" } : route).ToArray(), [], [], false) };
        }).ToArray() }).ToArray() };
    var process = Definition.Create("Existing catalog", "Initial"); process.ApplyDefinition(old);
    process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    old = ProcessDefinition.From(process);
    var project = Project.Create("Post-layer commit routes", root);
    var historical = project.CreateTask("Historical snapshot", []); historical.StartProcess(process);
    var snapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    }
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected one new version.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Apply is not idempotent.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "stale" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale version was accepted.");
    var definition = ProcessTextCodec.Read(saved.SourceText);
    VerifyPreserved(old, definition); VerifyRoutes(definition); VerifyRoutes(reference);
    process.ApplyDefinition(definition);
    Check(JsonSerializer.Serialize(historical.CurrentProcessRun.Snapshot) == snapshot, "Historical snapshot changed.");
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    foreach (var layer in layers)
    {
        var task = project.CreateTask("Commit after " + layer, []); task.StartProcess(process);
        var run = task.CurrentProcessRun!;
        ProcessStageDefinition Current() => stages.Single(stage => stage.Id == run.CurrentStageId);
        void Move(string? route = null) => task.CompleteCurrentProcessStage(new(null, null, null, "Verified scenario", null)
            { Decision = new(true, "Verified criterion", route) });
        void WaitAndReply(string question)
        {
            var id = run.CurrentStageId;
            task.CompleteCurrentProcessStage(new(null, null, question, "Waiting", null) { Decision = new(false, question, null) });
            Check(run.CurrentStageId == id && run.Status == ProcessRunStatus.WaitingForUser, "Wait advanced the process.");
            if (Current().Workflow is { RequiresApproval: true })
                run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
            else task.SubmitProcessUserResponse("Resolved and checked.");
        }
        for (var count = 0; Current().Title != "Реализация: " + layer && count < stages.Length; count++)
        {
            if (Current().Workflow is { RequiresApproval: true }) WaitAndReply("Approve documents");
            Move(Current().Title.StartsWith(checkpointPrefix) ? "next" : Current().Workflow?.Transitions.First().Id);
        }
        Check(Current().Title == "Реализация: " + layer, "Layer not reached.");
        Move(); Check(Current().Title == checkpointPrefix + layer, "Implementation bypassed rebase check.");
        WaitAndReply("Resolve unfinished rebase");
        Move("restart-domain"); Check(Current().Title == "Реализация: Domain", "Rebase bypassed restart from Domain.");
        foreach (var expected in layers)
        {
            Check(Current().Title == "Реализация: " + expected, "Restart skipped a layer.");
            Move(); Check(Current().Title == checkpointPrefix + expected, "Layer skipped checkpoint.");
            Move("next"); Check(Current().Title == commitPrefix + expected, "Checkpoint skipped local commit.");
            WaitAndReply("Resolve failed commit/check");
            Move(Current().Workflow?.Transitions.First().Id);
        }
        Check(Current().Title == "Тестирование UI: Playwright-сценарии", "UI commit bypassed UI testing.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: all five implementation -> rebase -> commit -> next routes; rebase wait/restart from Domain; commit failure wait/resume; full repeat to UI tests; HTTP/SQLite versioning, stale rejection, idempotence, preserved settings and historical snapshot.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

void VerifyRoutes(ProcessDefinition definition)
{
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    Check(stages.Count(stage => stage.Title.StartsWith(commitPrefix)) == 5, "Expected five commit stages.");
    foreach (var layer in layers)
    {
        var checkpoint = stages.Single(stage => stage.Title == checkpointPrefix + layer);
        var commit = stages.Single(stage => stage.Title == commitPrefix + layer);
        Check(checkpoint.Workflow!.Transitions.Single(route => route.Id == "next").TargetStageId == commit.Id, "Missing commit route.");
        Check(checkpoint.Workflow.Transitions.Single(route => route.Id == "restart-domain").TargetStageId == stages.Single(stage => stage.Title == "Реализация: Domain").Id,
            "Rebase no longer restarts Domain.");
        Check(stages.Single(stage => stage.Title == "Реализация: " + layer).Instructions.EndsWith(policy, StringComparison.Ordinal), "Missing pre-rebase commit prohibition.");
    }
}

void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
{
    Check(before with { Blocks = after.Blocks } == after, "Process settings changed.");
    foreach (var oldBlock in before.Blocks)
    {
        var block = after.Blocks.Single(item => item.Id == oldBlock.Id);
        foreach (var stage in oldBlock.Stages)
        {
            var current = block.Stages.Single(item => item.Id == stage.Id);
            var expected = stage;
            if (layers.Any(layer => stage.Title == "Реализация: " + layer))
                expected = stage with { Instructions = stage.Instructions.EndsWith(policy, StringComparison.Ordinal) ? stage.Instructions : stage.Instructions + " " + policy };
            if (stage.Title.StartsWith(checkpointPrefix))
            {
                Check(JsonSerializer.Serialize(stage.Workflow!.Transitions.Where(route => route.Id != "next")) ==
                    JsonSerializer.Serialize(current.Workflow!.Transitions.Where(route => route.Id != "next")), "Non-next route changed.");
                expected = stage with { Workflow = current.Workflow };
            }
            Check(JsonSerializer.Serialize(current) == JsonSerializer.Serialize(expected), "Unrelated stage settings changed: " + stage.Title);
        }
    }
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
