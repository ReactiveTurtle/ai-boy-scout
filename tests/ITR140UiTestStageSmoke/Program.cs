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

const string uiTitle = "Реализация: UI";
const string apiTitle = "Реализация: API";
const string testTitle = "Тестирование UI: Playwright-сценарии";
var template = ProcessTemplateLoader.CreateEditable();
var templateDefinition = ProcessDefinition.From(template);
var referenceUi = templateDefinition.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Title == uiTitle);
var referenceTest = templateDefinition.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Title == testTitle);

ProcessDefinition AddUiTest(ProcessDefinition definition)
{
    var matches = definition.Blocks.SelectMany(block => block.Stages.Where(stage => stage.Title == uiTitle).Select(stage => (Block: block, Stage: stage))).ToArray();
    if (matches.Length != 1) throw new InvalidOperationException("Expected exactly one standard UI implementation Stage.");
    var (block, ui) = matches[0];
    var api = block.Stages.SingleOrDefault(stage => stage.Title == apiTitle)
        ?? throw new InvalidOperationException("The fix-api route requires an API implementation Stage in the same block.");
    var existing = block.Stages.SingleOrDefault(stage => stage.Title == testTitle);
    var stages = block.Stages.Where(stage => stage.Id != existing?.Id).ToList();
    var index = stages.FindIndex(stage => stage.Id == ui.Id);
    var next = stages.ElementAtOrDefault(index + 1)?.Id;
    var id = existing?.Id ?? Guid.NewGuid();
    var test = referenceTest with
    {
        Id = id, Model = existing?.Model ?? ui.Model ?? referenceTest.Model, Variant = existing?.Variant ?? ui.Variant ?? referenceTest.Variant,
        Workflow = new ProcessStageWorkflow(referenceTest.Workflow!.Transitions.Select(route => route with { TargetStageId = route.Id switch
        {
            "fix-ui" => ui.Id,
            "fix-api" => api.Id,
            "verified" => next,
            _ => throw new InvalidOperationException("Unrecognized UI-test route: " + route.Id),
        } }).ToArray(), [], [], false),
    };
    const string handoff = "Следующий отдельный этап UI-тестирования:";
    var instructions = ui.Instructions.Contains(handoff, StringComparison.Ordinal) ? ui.Instructions
        : ui.Instructions + "\n\n" + handoff + " после реализации агент сначала сохраняет исполняемый Playwright-скрипт по согласованным сценариям, затем запускает его и фиксирует наблюдаемые результаты. Исправления по сбоям возвращаются сюда и снова проходят UI-тестирование.";
    stages[index] = ui with
    {
        Instructions = instructions,
        CompletionCriteria = ui.CompletionCriteria == "Затронутые пользовательские сценарии реализованы и проверены в интерфейсе либо UI не затронут." ? referenceUi.CompletionCriteria : ui.CompletionCriteria,
        Workflow = ui.Workflow is not { } workflow ? null : new ProcessStageWorkflow(workflow.Transitions.Select(route =>
            route.RequiresCompletion == true && route.TargetStageId == next ? route with { TargetStageId = id } : route).ToArray(), workflow.Fields, workflow.Actions, workflow.RequiresApproval),
    };
    stages.Insert(index + 1, test);
    var result = definition with { Blocks = definition.Blocks.Select(candidate => candidate.Id == block.Id ? block with { Stages = stages } : candidate).ToArray() };
    result.ValidateBudget();
    return result;
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

async Task<ProcessDto> Apply(HttpClient http, ProcessDto before)
{
    var updated = AddUiTest(ProcessTextCodec.Read(before.SourceText));
    using var response = await http.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = ProcessTextCodec.Write(updated),
        summary = "После UI: сначала Playwright-скрипт сценария, затем UI-тестирование с результатами и возвратом к исправлениям",
    });
    response.EnsureSuccessStatusCode();
    var after = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    var definition = ProcessTextCodec.Read(after.SourceText);
    var all = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    var uiIndex = Array.FindIndex(all, stage => stage.Title == uiTitle);
    Check(all[uiIndex + 1].Title == testTitle, "UI test Stage is not immediately after implementation.");
    var original = ProcessTextCodec.Read(before.SourceText);
    Check(original.Prompt == definition.Prompt && original.Model == definition.Model && original.Variant == definition.Variant, "Base prompt/profile changed.");
    foreach (var stage in original.Blocks.SelectMany(block => block.Stages))
    {
        var current = all.Single(candidate => candidate.Id == stage.Id);
        Check(current.Model == stage.Model && current.Variant == stage.Variant, "An existing Stage profile changed.");
        if (stage.Title is not (uiTitle or testTitle))
            Check(JsonSerializer.Serialize(stage) == JsonSerializer.Serialize(current), "Unrelated Stage changed.");
    }
    return after;
}

if (args.Contains("--apply"))
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
    var catalog = (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!;
    var standard = catalog.Single(process => process.IsBuiltInDefault);
    var after = await Apply(http, standard);
    Console.WriteLine(JsonSerializer.Serialize(new { processId = after.Id, revisionBefore = standard.DefinitionRevision, revisionAfter = after.DefinitionRevision,
        stages = after.Blocks.SelectMany(block => block.Stages).Select(stage => stage.Title) }));
    return;
}

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "itr140", Guid.NewGuid().ToString("N")))).FullName;
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders();
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
await using var app = builder.Build();
app.MapProcessEndpoints();
// Reproduce an existing catalog that predates the new Stage.
var templateStages = templateDefinition.Blocks.SelectMany(block => block.Stages).ToArray();
var afterTest = templateStages[Array.IndexOf(templateStages, referenceTest) + 1].Id;
var old = templateDefinition with { Blocks = templateDefinition.Blocks.Select(block => block with
{
    Stages = block.Stages.Where(stage => stage.Id != referenceTest.Id).Select(stage => stage.Workflow is not { } workflow ? stage : stage with
    {
        Workflow = new ProcessStageWorkflow(workflow.Transitions.Select(route => route.TargetStageId == referenceTest.Id
            ? route with { TargetStageId = afterTest } : route).ToArray(), workflow.Fields, workflow.Actions, workflow.RequiresApproval),
    }).ToArray(),
}).ToArray() };
var process = Definition.Create("Existing standard", "Initial");
process.ApplyDefinition(old);
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
}
await app.StartAsync();
using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
var saved = await Apply(client, before);
Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Catalog update did not create exactly one new version.");
var persisted = ProcessTextCodec.Read(saved.SourceText);
var again = AddUiTest(persisted);
Check(ProcessTextCodec.Write(again) == saved.SourceText, "Applying the same configuration twice is not idempotent.");

// Execute actual domain transitions using a focused UI/test/verification fixture.
var stages = persisted.Blocks.SelectMany(block => block.Stages).ToArray();
var ui = stages.Single(stage => stage.Title == uiTitle);
var api = stages.Single(stage => stage.Title == apiTitle);
var testStage = stages.Single(stage => stage.Title == testTitle);
var successor = stages[Array.IndexOf(stages, testStage) + 1];
var fixture = Definition.Create("UI test routing", "Initial");
fixture.ApplyDefinition(new("UI test routing", "test/model", null, "Base", [new(Guid.NewGuid(), [
    ui with { Workflow = null }, testStage, successor with { Workflow = null }, api with { Workflow = null },
])]));
var project = Project.Create("Routing", root);
var task = project.CreateTask("Check UI verification routes", []);
task.StartProcess(fixture);
task.CompleteCurrentProcessStage(new(null, null, null, "UI implemented", null) { Decision = new(true, "Ready for scripted testing", null) });
Check(task.CurrentProcessRun!.CurrentStageId == testStage.Id, "UI did not advance to its test Stage.");
task.CompleteCurrentProcessStage(new(null, null, null, "Browser failure reproduced", null) { Decision = new(false, "Assertion failed", "fix-ui") });
Check(task.CurrentProcessRun.CurrentStageId == ui.Id, "Failed UI test did not return to UI implementation.");
task.CompleteCurrentProcessStage(new(null, null, null, "UI fixed", null) { Decision = new(true, "Ready for rerun", null) });
task.CompleteCurrentProcessStage(new(null, null, null, "Script passed", null) { Decision = new(true, "Assertions verified", "verified") });
Check(task.CurrentProcessRun.CurrentStageId == successor.Id, "Passed UI test did not reach the previous verification successor.");
await app.StopAsync();
Console.WriteLine("PASS: bundled template, versioned HTTP/SQLite persistence, idempotent insertion/profiles/budget, actual UI -> Playwright -> fix UI/rerun -> verification routes.");
