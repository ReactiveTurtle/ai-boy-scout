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
const string analysisTitle = "Разбор замечаний и работа над ошибками";
const string reviewTitle = "Внутреннее ревью результата";
const string integrationTitle = "Ожидание интеграции каскада";
const string developTitle = "Реализация: Domain";
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());

ProcessDefinition Correct(ProcessDefinition original)
{
    var referenceStages = reference.Blocks.SelectMany(block => block.Stages).ToArray();
    var stages = original.Blocks.SelectMany(block => block.Stages).ToArray();
    var analysis = stages.Single(stage => stage.Title == analysisTitle);
    var block = original.Blocks.Single(candidate => candidate.Stages.Any(stage => stage.Id == analysis.Id));
    ProcessStageDefinition Stage(string title) => block.Stages.Single(stage => stage.Title == title);
    var develop = Stage(developTitle);
    var changes = new Dictionary<Guid, ProcessStageDefinition>();
    foreach (var title in new[] { reviewTitle, integrationTitle, analysisTitle })
    {
        var current = Stage(title);
        var expected = referenceStages.Single(stage => stage.Title == title);
        var transitions = title == analysisTitle ? expected.Workflow!.Transitions : current.Workflow!.Transitions.Select(route =>
            title == reviewTitle && route.Id == "revise" ? route with { TargetStageId = develop.Id, Label = "Исправить код по замечаниям" } :
            title == integrationTitle && route.Id == "finish" ? route with { TargetStageId = analysis.Id, Label = "Изменения в main, улучшить процесс" } : route).ToArray();
        changes[current.Id] = current with
        {
            Instructions = expected.Instructions, CompletionCriteria = expected.CompletionCriteria,
            BackwardLink = title == analysisTitle ? null : current.BackwardLink,
            Workflow = new(transitions, current.Workflow!.Fields, current.Workflow.Actions, current.Workflow.RequiresApproval),
        };
    }
    var prompt = original.Prompt ?? throw new InvalidOperationException("Expected the standard process prompt.");
    foreach (var prefix in new[] { "Документы задачи:", "Переданные замечания и их обработка" })
    {
        var paragraphs = prompt.Split("\n\n");
        var index = Array.FindIndex(paragraphs, paragraph => paragraph.StartsWith(prefix, StringComparison.Ordinal));
        if (index < 0) throw new InvalidOperationException($"Cannot locate standard prompt section: {prefix}");
        paragraphs[index] = reference.Prompt!.Split("\n\n").Single(paragraph => paragraph.StartsWith(prefix, StringComparison.Ordinal));
        prompt = string.Join("\n\n", paragraphs);
    }
    var result = original with { Prompt = prompt, Blocks = original.Blocks.Select(candidate => candidate with
        { Stages = candidate.Stages.Select(stage => changes.GetValueOrDefault(stage.Id) ?? stage).ToArray() }).ToArray() };
    result.ValidateBudget();
    return result;
}

async Task<ProcessDto> Apply(HttpClient http, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await http.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Работа над ошибками улучшает процесс после интеграции; исправления кода из внутреннего ревью направляются в разработку",
    });
    if (!response.IsSuccessStatusCode) throw new InvalidOperationException(await response.Content.ReadAsStringAsync());
    var saved = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved process differs from the applied source.");
    return saved;
}

if (args.Contains("--apply"))
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
    var catalog = (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!;
    var before = catalog.Single(process => process.IsBuiltInDefault);
    var after = await Apply(http, before);
    Console.WriteLine(JsonSerializer.Serialize(new { processId = after.Id, revisionBefore = before.DefinitionRevision, revisionAfter = after.DefinitionRevision,
        stages = after.Blocks.SelectMany(block => block.Stages).Where(stage => stage.Title is analysisTitle or reviewTitle or integrationTitle)
            .Select(stage => new { stage.Id, stage.Title, stage.Workflow }) }));
    return;
}

var root = Directory.CreateDirectory(Path.Combine(args[0], $"process-improvement-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "process.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    // Model an existing catalog with the former review -> analysis -> development loop and integration -> end.
    var old = reference with { Blocks = reference.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
    {
        var analysis = block.Stages.Single(item => item.Title == analysisTitle);
        var develop = block.Stages.Single(item => item.Title == developTitle);
        var review = block.Stages.Single(item => item.Title == reviewTitle);
        return stage.Title switch
        {
            analysisTitle => stage with { Instructions = "Analyze before returning to development", Workflow = new([
                new("develop", "Fix code", develop.Id, true), new("review", "Show analysis", review.Id, true)], [], [], false) },
            reviewTitle => stage with { Workflow = new(stage.Workflow!.Transitions.Select(route => route.Id == "revise" ? route with { TargetStageId = analysis.Id } : route).ToArray(), stage.Workflow.Fields, stage.Workflow.Actions, true) },
            integrationTitle => stage with { Workflow = new(stage.Workflow!.Transitions.Select(route => route.Id == "finish" ? route with { TargetStageId = null } : route).ToArray(), stage.Workflow.Fields, stage.Workflow.Actions, false) },
            _ => stage,
        };
    }).ToArray() }).ToArray() };
    var process = Definition.Create("Existing standard", "Initial"); process.ApplyDefinition(old);
    process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var project = Project.Create("Routing checks", root);
    var historical = project.CreateTask("Historical snapshot", []); historical.StartProcess(process);
    var historicalSnapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    }
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected one new persisted process version.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated application created an empty revision.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "stale" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale revision was accepted.");
    var persisted = ProcessTextCodec.Read(saved.SourceText);
    foreach (var stage in old.Blocks.SelectMany(block => block.Stages))
    {
        var current = persisted.Blocks.SelectMany(block => block.Stages).Single(candidate => candidate.Id == stage.Id);
        Check(current.Model == stage.Model && current.Variant == stage.Variant, "An existing model/profile changed.");
        if (stage.Title is not (analysisTitle or reviewTitle or integrationTitle))
            Check(JsonSerializer.Serialize(current) == JsonSerializer.Serialize(stage), "An unrelated Stage changed.");
    }
    process.ApplyDefinition(persisted);
    Check(JsonSerializer.Serialize(historical.CurrentProcessRun.Snapshot) == historicalSnapshot, "Historical snapshot changed.");
    var task = project.CreateTask("Code review and final improvement routes", []); task.StartProcess(process);
    var run = task.CurrentProcessRun!;
    var stages = persisted.Blocks.SelectMany(block => block.Stages).ToArray();
    ProcessStageDefinition Current() => stages.Single(stage => stage.Id == run.CurrentStageId);
    void Move(string? route = null) => task.CompleteCurrentProcessStage(new(null, null, null, "Scenario verified", null) { Decision = new(true, "Verified criterion", route) });
    void WaitAndReply()
    {
        task.CompleteCurrentProcessStage(new(null, null, "Confirm the current result", "Needs human decision", null) { Decision = new(false, "Waiting for confirmation", null) });
        if (Current().Workflow is { RequiresApproval: true })
            run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
        else task.SubmitProcessUserResponse("Confirmed the cause and the process improvement");
    }
    void Advance()
    {
        if (Current().Workflow is { RequiresApproval: true }) WaitAndReply();
        Move(Current().Title == "Исправления по GitLab review" ? "integrate" : Current().Workflow?.Transitions.First().Id);
    }
    void Reach(string title)
    {
        for (var count = 0; Current().Title != title && count < stages.Length * 2; count++) Advance();
        Check(Current().Title == title, $"Did not reach {title}; stopped at {Current().Title}.");
    }
    Reach(reviewTitle);
    var domain = stages.Single(stage => stage.Title == developTitle);
    task.CompleteCurrentProcessStage(new(null, null, null, "Code correction required", null) { Decision = new(false, "Code remark", "revise") });
    Check(run.CurrentStageId == domain.Id, "Code review entered process improvement instead of development.");
    Reach(integrationTitle);
    Reject(() => task.CompleteCurrentProcessStage(new(null, null, null, "Not integrated", null) { Decision = new(false, "Still waiting for main", "finish") }));
    Move("finish");
    Check(Current().Title == analysisTitle && run.Status != ProcessRunStatus.Completed, "Integration skipped process improvement.");
    Reject(() => Move("develop"));
    WaitAndReply();
    Check(Current().Title == analysisTitle, "Human confirmation left the improvement Stage.");
    Move("finish");
    Check(run.Status == ProcessRunStatus.Completed, "Verified process improvement did not finish the run.");
    await app.StopAsync();
    Console.WriteLine("PASS: HTTP/SQLite versioned save, stale conflict, idempotence, IDs/profiles/history; actual review -> development -> review -> integration -> improvement -> human response -> end, rejected code return and premature integration.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static void Reject(Action action)
{
    try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; }
    throw new Exception("Invalid transition was accepted.");
}
