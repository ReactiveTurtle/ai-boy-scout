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
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
var referenceStages = reference.Blocks.SelectMany(block => block.Stages).ToArray();
string[] affectedTitles = ["Критика обсуждения: понимание и границы", "Критика обсуждения: читаемость и решение",
    "Fetch и влияние изменений базовой цепочки", "Артефакт изменений по слоям на базовой ветке",
    "Критика плана слоёв: контракты", "Критика плана слоёв: читаемость и проверка", "Актуальность базовой цепочки после ожидания"];
const string concisePolicy = "Краткость результатов: conclusion — 3–5 коротких строк; вопрос — одна проблема с короткими вариантами без внутренних UUID. " +
    "Ориентир Discussion.md — 5–8 тыс. символов, LayerChanges.md — 8–12 тыс.; сохраняй необходимые сценарии и решения, сокращай повторы. " +
    "Историю критики и подробные свидетельства не накапливай в документе для согласования. Без содержательных изменений верни artifacts:[]; одобрение само по себе не требует новой редакции.";

ProcessDefinition Correct(ProcessDefinition original)
{
    var stages = original.Blocks.SelectMany(block => block.Stages).ToArray();
    var map = referenceStages.ToDictionary(stage => stage.Id, stage => stages.Single(item => item.Title == stage.Title).Id);
    var result = original with
    {
        Prompt = original.Prompt!.Contains(concisePolicy, StringComparison.Ordinal) ? original.Prompt : original.Prompt + "\n\n" + concisePolicy,
        Blocks = original.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
        {
            if (!affectedTitles.Contains(stage.Title)) return stage;
            var target = referenceStages.Single(item => item.Title == stage.Title);
            return stage with { Instructions = target.Instructions, CompletionCriteria = target.CompletionCriteria,
                Workflow = target.Workflow is { } workflow ? new(workflow.Transitions.Select(route => route with
                { TargetStageId = route.TargetStageId is { } id ? map[id] : null }).ToArray(), workflow.Fields, workflow.Actions, workflow.RequiresApproval) : null };
        }).ToArray() }).ToArray(),
    };
    result.ValidateBudget();
    Check(original.Name == result.Name && original.Model == result.Model && original.Variant == result.Variant, "Process identity/profile changed.");
    foreach (var old in stages)
    {
        var current = result.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Id == old.Id);
        Check(JsonSerializer.Serialize(current) == JsonSerializer.Serialize(affectedTitles.Contains(old.Title)
            ? old with { Instructions = current.Instructions, CompletionCriteria = current.CompletionCriteria, Workflow = current.Workflow } : old),
            "Unrelated settings changed: " + old.Title);
    }
    return result;
}

async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Один основной проход критики, дополнительный только после существенных исправлений; локальное влияние базы возвращается к плану; краткие документы и ответы",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs from the intended definition.");
    return saved;
}

if (args.Length == 2 && args[0] == "--apply")
{
    var id = Guid.Parse(args[1]);
    using var live = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var before = (await live.GetFromJsonAsync<ProcessDto>($"/api/processes/{id}"))!;
    var after = await Apply(live, before);
    Check((await Apply(live, after)).DefinitionRevision == after.DefinitionRevision, "Applying twice creates another revision.");
    Console.WriteLine(JsonSerializer.Serialize(new { after.Id, before = before.DefinitionRevision, after = after.DefinitionRevision,
        stages = after.Blocks.Sum(block => block.Stages.Count), note = "Catalog updated atomically; existing task snapshots were not migrated." }));
    return;
}

var root = Directory.CreateDirectory(Path.Combine(args[0], $"stage-speed-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "routes.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var old = reference with { Blocks = reference.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
        affectedTitles.Contains(stage.Title) ? stage with { Instructions = "Previous instructions", Workflow = null } : stage).ToArray() }).ToArray() };
    var process = Definition.Create("Existing process", "Initial"); process.ApplyDefinition(old);
    process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var project = Project.Create("Speed routes", root);
    var historical = project.CreateTask("Keep history", []); historical.StartProcess(process);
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
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected exactly one catalog revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Catalog correction is not idempotent.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "Stale update" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "A stale revision overwrote the process.");
    process.ApplyDefinition(ProcessTextCodec.Read(saved.SourceText));
    Check(JsonSerializer.Serialize(historical.CurrentProcessRun.Snapshot) == historicalSnapshot, "Updating the catalog rewrote historical task state.");

    foreach (var (target, route, expected, passed) in new[]
    {
        (affectedTitles[0], "review", "Fetch и влияние изменений базовой цепочки", true),
        (affectedTitles[0], "second-pass", affectedTitles[1], true),
        (affectedTitles[4], "review", "Согласование изменений по слоям", true),
        (affectedTitles[4], "second-pass", affectedTitles[5], true),
        (affectedTitles[6], "worktree", "Создание worktree после согласования", true),
        (affectedTitles[6], "revise-plan", affectedTitles[3], false),
        (affectedTitles[6], "discuss", "Обсуждение требований и решения на базовой ветке", false),
    })
    {
        var task = project.CreateTask(route, []); task.StartProcess(process);
        var run = task.CurrentProcessRun!;
        for (var count = 0; run.CurrentStageSnapshot!.Title != target && count < referenceStages.Length; count++)
        {
            var current = run.CurrentStageSnapshot;
            if (current.Workflow is { RequiresApproval: true })
            {
                task.CompleteCurrentProcessStage(new(null, null, "Review current versions", "Await approval", null) { Decision = new(false, "Approval missing", null) });
                run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
            }
            task.CompleteCurrentProcessStage(new(null, null, null, "Scenario progress", null) { Decision = new(true, "Criterion satisfied", current.Workflow?.Transitions.First().Id) });
        }
        Check(run.CurrentStageSnapshot!.Title == target, "Did not reach target Stage.");
        var stageId = run.CurrentStageId;
        task.CompleteCurrentProcessStage(new(null, null, "Confirm the concrete unresolved fact", "Waiting for evidence", null) { Decision = new(false, "Evidence missing", null) });
        Check(run.Status == ProcessRunStatus.WaitingForUser && run.CurrentStageId == stageId, "An unresolved question skipped the gate.");
        task.SubmitProcessUserResponse("Resolved; evidence checked.");
        task.CompleteCurrentProcessStage(new(null, null, null, "Verified route", null) { Decision = new(passed, "Scenario evidence", route) });
        Check(run.CurrentStageSnapshot!.Title == expected, "Wrong target for " + route);
    }
    await app.StopAsync();
    Console.WriteLine("PASS: primary/conditional second critiques, unchanged-base/worktree, targeted plan revision, requirements rediscovery and unresolved-question wait; HTTP/SQLite atomic revision, stale guard, idempotence and preserved task snapshots.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
