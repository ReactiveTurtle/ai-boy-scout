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
const string prefix = "Проверка rebase после ";
const string domainTitle = "Реализация: Domain";
string[] layers = ["Domain", "Application", "Infrastructure", "API", "UI"];
// Historical migration: its per-layer rebase policy was superseded by ITR-182.
if (args.Contains("--apply")) throw new InvalidOperationException("Historical migration; use ITR182PostImplementationBaselineSmoke for the current catalog.");
var reference = ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-13.md")));
var referenceStages = reference.Blocks.SelectMany(block => block.Stages).ToArray();

ProcessDefinition Correct(ProcessDefinition original)
{
    var block = original.Blocks.Single(candidate => candidate.Stages.Any(stage => stage.Title == domainTitle));
    var mappedIds = referenceStages.ToDictionary(stage => stage.Id, stage =>
        block.Stages.SingleOrDefault(current => current.Title == stage.Title)?.Id ?? Guid.NewGuid());
    var stages = new List<ProcessStageDefinition>();
    foreach (var stage in block.Stages.Where(stage => !stage.Title.StartsWith(prefix, StringComparison.Ordinal)))
    {
        stages.Add(stage.Title == domainTitle ? stage with { Instructions = referenceStages.Single(item => item.Title == domainTitle).Instructions } : stage);
        if (!layers.Any(layer => stage.Title == "Реализация: " + layer)) continue;
        Check(stage.Workflow is null && stage.BackwardLink is null, "A layer has explicit routing; refusing to bypass its custom workflow.");
        var check = referenceStages.Single(item => item.Title == prefix + stage.Title["Реализация: ".Length..]);
        stages.Add(check with { Id = mappedIds[check.Id], Workflow = new(
            check.Workflow!.Transitions.Select(route => route with { TargetStageId = mappedIds[route.TargetStageId!.Value] }).ToArray(), [], [], false) });
    }
    var result = original with { Blocks = original.Blocks.Select(candidate => candidate.Id == block.Id ? candidate with { Stages = stages } : candidate).ToArray() };
    result.ValidateBudget();
    return result;
}

async Task<ProcessDto> Apply(HttpClient http, ProcessDto before)
{
    var original = ProcessTextCodec.Read(before.SourceText);
    var corrected = Correct(original);
    VerifyPreserved(original, corrected);
    var source = ProcessTextCodec.Write(corrected);
    if (source == before.SourceText) return before;
    using var response = await http.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Проверка rebase после каждого слоя реализации; любой выполненный rebase возвращает к Domain",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved process differs from the proposed source.");
    return saved;
}

if (args.Contains("--apply"))
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var before = (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!.Single(process => process.IsBuiltInDefault);
    var saved = await Apply(http, before);
    var previous = ProcessTextCodec.Read(before.SourceText);
    var current = ProcessTextCodec.Read(saved.SourceText);
    VerifyPreserved(previous, current);
    Console.WriteLine(JsonSerializer.Serialize(new { saved.Id, before = before.DefinitionRevision, after = saved.DefinitionRevision,
        stages = saved.Blocks.SelectMany(block => block.Stages).Where(stage => stage.Title.StartsWith(prefix)).Select(stage => new { stage.Id, stage.Title, stage.Workflow }) }));
    return;
}

var root = Directory.CreateDirectory(Path.Combine(args[0], $"post-layer-rebase-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "process.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var old = reference with { Blocks = reference.Blocks.Select(block => block with
        { Stages = block.Stages.Where(stage => !stage.Title.StartsWith(prefix)).Select(stage => stage.Title == domainTitle ? stage with { Instructions = "Original Domain instructions" } : stage).ToArray() }).ToArray() };
    var process = Definition.Create("Existing standard", "Initial"); process.ApplyDefinition(old);
    process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    old = ProcessDefinition.From(process);
    var project = Project.Create("Rebase routes", root);
    var historical = project.CreateTask("Old run", []); historical.StartProcess(process);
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
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected one new revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated apply is not idempotent.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "stale" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale source revision was accepted.");
    var definition = ProcessTextCodec.Read(saved.SourceText);
    VerifyPreserved(old, definition);
    process.ApplyDefinition(definition);
    Check(JsonSerializer.Serialize(historical.CurrentProcessRun.Snapshot) == snapshot, "Historical run snapshot changed.");
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    foreach (var layer in layers)
    {
        var task = project.CreateTask("Rebase after " + layer, []); task.StartProcess(process);
        var run = task.CurrentProcessRun!;
        ProcessStageDefinition Current() => stages.Single(stage => stage.Id == run.CurrentStageId);
        void Move(string? route = null) => task.CompleteCurrentProcessStage(new(null, null, null, "Scenario result", null)
            { Decision = new(true, "Verified result", route) });
        void Advance()
        {
            if (Current().Workflow is { RequiresApproval: true })
            {
                task.CompleteCurrentProcessStage(new(null, null, "Approve current documents", "Waiting", null) { Decision = new(false, "Needs approval", null) });
                run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
            }
            Move(Current().Title.StartsWith(prefix) ? "next" : Current().Workflow?.Transitions.First().Id);
        }
        for (var count = 0; Current().Title != "Реализация: " + layer && count < stages.Length; count++) Advance();
        Check(Current().Title == "Реализация: " + layer, "Did not reach layer.");
        Move();
        Check(Current().Title == prefix + layer, "Implementation skipped its rebase checkpoint.");
        var checkpoint = run.CurrentStageId;
        task.CompleteCurrentProcessStage(new(null, null, "Resolve unfinished rebase", "Conflict", null) { Decision = new(false, "Rebase incomplete", null) });
        Check(run.Status == ProcessRunStatus.WaitingForUser && run.CurrentStageId == checkpoint, "Conflict advanced the process.");
        task.SubmitProcessUserResponse("Conflict resolved; rebase completed and checked.");
        Move("restart-domain");
        Check(Current().Title == domainTitle, "Successful rebase did not return to Domain.");
        // A new full implementation pass must visit every checkpoint and reach UI testing without another rebase.
        foreach (var expectedLayer in layers)
        {
            Check(Current().Title == "Реализация: " + expectedLayer, "Restart skipped an implementation layer.");
            Move();
            Check(Current().Title == prefix + expectedLayer, "Restart skipped a rebase checkpoint.");
            Move("next");
            Check(Current().Title == "Локальный коммит после " + expectedLayer, "Rebase checkpoint skipped local commit.");
            Move(Current().Workflow?.Transitions.First().Id);
        }
        Check(Current().Title == "Тестирование UI: Playwright-сценарии", "No-rebase pass bypassed UI testing.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: five post-layer checkpoints, wait/resume, every rebase -> Domain, full no-rebase pass -> UI testing; HTTP/SQLite version save, stale conflict, idempotence, preserved IDs/profiles/unrelated stages and historical snapshot.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
{
    Check(before with { Blocks = after.Blocks } == after, "Process-level settings changed.");
    var stages = after.Blocks.SelectMany(block => block.Stages).ToArray();
    Check(stages.Count(stage => stage.Title.StartsWith(prefix)) == 5, "Expected exactly five checkpoints.");
    foreach (var stage in before.Blocks.SelectMany(block => block.Stages).Where(stage => !stage.Title.StartsWith(prefix)))
    {
        var current = stages.Single(item => item.Id == stage.Id);
        var expected = stage.Title == domainTitle ? stage with { Instructions = current.Instructions } : stage;
        Check(JsonSerializer.Serialize(current) == JsonSerializer.Serialize(expected), "Unrelated stage settings changed.");
    }
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
