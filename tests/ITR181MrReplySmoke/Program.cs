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
const string commitTitle = "Локальный коммит по GitLab review";
const string replyTitle = "Отправка исправления и ответ разработчика в MR";
const string reviewTitle = "Исправления по GitLab review";
const string oldSuffix = "Не делай push: пользователь отправит commit, ответит и разрешит обсуждение. Выбери review; повторную проверку/ожидание выполняет следующий этап.";
const string marker = "После коммита выбери reply:";
const string evidence = "Для следующего этапа сохранены собственный MR, discussion/note ID и SHA исправления.";
// Historical review/reply policy: local layer cycles are exercised by LocalLayerCycleSmoke.
var reference = ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-15.md")));
var referenceStages = reference.Blocks.SelectMany(block => block.Stages).ToArray();
var replyTemplate = referenceStages.Single(stage => stage.Title == replyTitle);
var commitTemplate = referenceStages.Single(stage => stage.Title == commitTitle);
var suffix = commitTemplate.Instructions[commitTemplate.Instructions.IndexOf(marker, StringComparison.Ordinal)..];

ProcessDefinition Correct(ProcessDefinition original)
{
    var block = original.Blocks.Single(item => item.Stages.Any(stage => stage.Title == commitTitle));
    var stages = block.Stages.ToList();
    var commit = stages.Single(stage => stage.Title == commitTitle);
    var review = stages.Single(stage => stage.Title == reviewTitle);
    var reply = stages.SingleOrDefault(stage => stage.Title == replyTitle) ?? replyTemplate with
    {
        Id = Guid.NewGuid(), Model = commit.Model, Variant = commit.Variant,
        Workflow = new(replyTemplate.Workflow!.Transitions.Select(route => route with { TargetStageId = review.Id }).ToArray(),
            replyTemplate.Workflow.Fields, replyTemplate.Workflow.Actions, replyTemplate.Workflow.RequiresApproval),
    };
    Check(commit.BackwardLink is null && commit.Workflow is not null, "Custom/legacy commit routing requires reconciliation.");
    var route = commit.Workflow!.Transitions.Single(item => item.Id is "review" or "reply");
    Check(route.TargetStageId == (route.Id == "review" ? review.Id : reply.Id) && route.RequiresCompletion == true, "Unexpected commit target.");
    Check(reply.BackwardLink is null && reply.Workflow!.Transitions is [{ Id: "review", RequiresCompletion: true } target] && target.TargetStageId == review.Id,
        "Custom reply routing requires reconciliation.");
    if (!stages.Any(stage => stage.Id == reply.Id)) stages.Insert(stages.IndexOf(commit) + 1, reply);
    Check(stages.IndexOf(reply) == stages.IndexOf(commit) + 1, "Reply must follow commit.");
    var instructions = commit.Instructions;
    if (!instructions.Contains(marker, StringComparison.Ordinal))
    {
        Check(instructions.EndsWith(oldSuffix, StringComparison.Ordinal), "Custom commit instructions require reconciliation.");
        instructions = instructions[..^oldSuffix.Length] + suffix;
    }
    else Check(instructions.EndsWith(suffix, StringComparison.Ordinal), "Existing reply policy differs.");
    stages[stages.IndexOf(commit)] = commit with
    {
        Instructions = instructions,
        CompletionCriteria = commit.CompletionCriteria!.Contains(evidence, StringComparison.Ordinal)
            ? commit.CompletionCriteria : commit.CompletionCriteria + " " + evidence,
        Workflow = new(commit.Workflow.Transitions.Select(item => item == route
            ? item with { Id = "reply", Label = "Дождаться отправки и ответа в MR", TargetStageId = reply.Id } : item).ToArray(),
            commit.Workflow.Fields, commit.Workflow.Actions, commit.Workflow.RequiresApproval),
    };
    var corrected = original with { Blocks = original.Blocks.Select(item => item.Id == block.Id ? item with { Stages = stages } : item).ToArray() };
    corrected.ValidateBudget(); VerifyPreserved(original, corrected);
    return corrected;
}

async Task<ProcessDto> Apply(HttpClient http, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await http.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "После review-коммита дождаться отправки исправления и ответа разработчика в связанном обсуждении MR; затем перепроверить review",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs.");
    return saved;
}

if (args.Contains("--apply"))
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
    var before = (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!.Single(process => process.IsBuiltInDefault);
    var saved = await Apply(http, before);
    VerifyRoutes(ProcessTextCodec.Read(saved.SourceText));
    Check((await Apply(http, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated live apply changed revision.");
    Console.WriteLine(JsonSerializer.Serialize(new { saved.Id, before = before.DefinitionRevision, after = saved.DefinitionRevision,
        stages = saved.Blocks.Sum(block => block.Stages.Count), reply = replyTitle }));
    return;
}

var root = Directory.CreateDirectory(Path.Combine(args[0], $"mr-reply-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "process.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var old = reference with { Blocks = reference.Blocks.Select(block => block with { Stages = block.Stages.Where(stage => stage.Title != replyTitle)
        .Select(stage => stage.Title != commitTitle ? stage : stage with
        {
            Instructions = "Custom fetch rule. " + stage.Instructions[..stage.Instructions.IndexOf(marker, StringComparison.Ordinal)] + oldSuffix,
            CompletionCriteria = stage.CompletionCriteria!.Replace(" " + evidence, ""),
            Workflow = new(stage.Workflow!.Transitions.Select(route => route.Id != "reply" ? route : route with
                { Id = "review", Label = "Обновить GitLab review", TargetStageId = block.Stages.Single(item => item.Title == reviewTitle).Id }).ToArray(),
                stage.Workflow.Fields, stage.Workflow.Actions, stage.Workflow.RequiresApproval),
        }).ToArray() }).ToArray() };
    var process = Definition.Create("Existing catalog", "Initial"); process.ApplyDefinition(old);
    process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    old = ProcessDefinition.From(process);
    var project = Project.Create("MR reply", root);
    var historical = project.CreateTask("Historical", []); historical.StartProcess(process);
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
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Apply is not idempotent.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "stale" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale revision accepted.");
    var definition = ProcessTextCodec.Read(saved.SourceText);
    VerifyPreserved(old, definition); VerifyRoutes(definition); VerifyRoutes(reference);
    process.ApplyDefinition(definition);
    Check(JsonSerializer.Serialize(historical.CurrentProcessRun.Snapshot) == snapshot, "Historical snapshot changed.");
    var task = project.CreateTask("Review cycle", []); task.StartProcess(process);
    var run = task.CurrentProcessRun!;
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    ProcessStageDefinition Current() => stages.Single(stage => stage.Id == run.CurrentStageId);
    void Move(string? route = null) => task.CompleteCurrentProcessStage(new(null, null, null, "Verified scenario", null)
        { Decision = new(true, "Verified criterion", route) });
    void Wait(string question) => task.CompleteCurrentProcessStage(new(null, null, question, "Waiting", null)
        { Decision = new(false, question, null) });
    for (var count = 0; Current().Title != reviewTitle && count < stages.Length; count++)
    {
        if (Current().Workflow is { RequiresApproval: true })
        {
            Wait("Approve current documents");
            run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
        }
        Move(Current().Title.StartsWith("Проверка rebase после ", StringComparison.Ordinal) ? "next" : Current().Workflow?.Transitions.First().Id);
    }
    Check(Current().Title == reviewTitle, "Review not reached.");
    for (var cycle = 0; cycle < 2; cycle++)
    {
        Move("commit"); Check(Current().Title == commitTitle, "Missing commit.");
        Move("reply"); Check(Current().Title == replyTitle, "Commit bypassed reply.");
        foreach (var missing in new[] { "Push and reply missing", "Reply missing", "Push missing", "Old/wrong-author reply", "No access to discussion" })
        {
            Wait(missing);
            Check(Current().Title == replyTitle && run.Status == ProcessRunStatus.WaitingForUser, "Incomplete evidence advanced.");
            run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "recheck", new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
            Check(Current().Title == replyTitle && run.Status == ProcessRunStatus.Running && run.LastUserAction?.IsApproval == false, "Recheck advanced/approved.");
            try { task.CompleteCurrentProcessStage(new(null, null, null, "Not verified", null) { Decision = new(false, "No reply", "review") });
                throw new InvalidOperationException("Unmet criterion advanced."); }
            catch (ArgumentException) { }
            Check(Current().Title == replyTitle, "Rejected result advanced.");
        }
        Move("review"); Check(Current().Title == reviewTitle, "Verified reply did not return to review.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: review -> commit -> reply -> review twice; missing evidence waits; recheck does not approve/advance; unmet criterion rejected; HTTP/SQLite versioning, stale conflict, idempotence, custom rules/profiles/routes and historical snapshot preserved. GitLab/LLM not exercised.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

void VerifyRoutes(ProcessDefinition definition)
{
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    var commit = stages.Single(stage => stage.Title == commitTitle); var reply = stages.Single(stage => stage.Title == replyTitle);
    Check(commit.Workflow!.Transitions.Single(route => route.Id == "reply").TargetStageId == reply.Id, "Missing reply route.");
    Check(commit.Workflow.Transitions.All(route => route.Id != "review"), "Commit still bypasses reply.");
    Check(reply.Workflow!.Transitions is [{ Id: "review", RequiresCompletion: true } route] && route.TargetStageId == stages.Single(stage => stage.Title == reviewTitle).Id,
        "Reply does not return to review.");
    Check(reply.Workflow.Actions is [{ Id: "recheck", IsApproval: false }] && reply.Workflow.RequiresApproval == false, "Recheck incorrectly approves.");
    Check(commit.Instructions.EndsWith(suffix, StringComparison.Ordinal) && commit.CompletionCriteria!.Contains(evidence, StringComparison.Ordinal), "Missing handoff policy.");
}

void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
{
    Check(before with { Blocks = after.Blocks } == after, "Process settings changed.");
    foreach (var block in before.Blocks)
    foreach (var stage in block.Stages)
    {
        var current = after.Blocks.Single(item => item.Id == block.Id).Stages.Single(item => item.Id == stage.Id);
        if (stage.Title == commitTitle)
        {
            Check(JsonSerializer.Serialize(current with { Instructions = stage.Instructions, CompletionCriteria = stage.CompletionCriteria, Workflow = stage.Workflow }) ==
                JsonSerializer.Serialize(stage), "Commit identity/profile changed.");
            Check(JsonSerializer.Serialize(stage.Workflow!.Transitions.Where(route => route.Id is not ("review" or "reply"))) ==
                JsonSerializer.Serialize(current.Workflow!.Transitions.Where(route => route.Id != "reply")), "Unrelated commit route changed.");
            Check(new ProcessStageWorkflow(current.Workflow.Transitions, stage.Workflow.Fields, stage.Workflow.Actions, stage.Workflow.RequiresApproval).ToJson() ==
                current.Workflow.ToJson(), "Commit fields/actions changed.");
            Check(current.Instructions.StartsWith(stage.Instructions.Contains(marker, StringComparison.Ordinal) ? stage.Instructions[..stage.Instructions.IndexOf(marker, StringComparison.Ordinal)] : stage.Instructions[..^oldSuffix.Length], StringComparison.Ordinal), "Custom commit rule lost.");
        }
        else Check(JsonSerializer.Serialize(stage) == JsonSerializer.Serialize(current), "Unrelated stage changed: " + stage.Title);
    }
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
