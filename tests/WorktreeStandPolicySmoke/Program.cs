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
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1.");
const string marker = "Стенд Service Management обязателен до runtime/API/UI-проверок:";
const string criterionMarker = " Стенд Service Management:";
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
var start = reference.Prompt!.IndexOf(marker, StringComparison.Ordinal);
Check(start >= 0, "Shared stand policy missing.");
var end = reference.Prompt.IndexOf("\n\n", start, StringComparison.Ordinal);
var policy = reference.Prompt[start..(end < 0 ? reference.Prompt.Length : end)];
var titles = new[] { "Готовность worktree к реализации", "Реализация: API", "Реализация: UI",
    "Тестирование UI: Playwright-сценарии", "Проверка результата по сценариям", "Повторные Playwright и локальные API-тесты после review" };
var criteria = titles.ToDictionary(title => title, title =>
{
    var text = reference.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Title == title).CompletionCriteria!;
    var at = text.IndexOf(criterionMarker, StringComparison.Ordinal);
    Check(at >= 0, "Stage criterion missing: " + title);
    return text[at..(text.IndexOf('.', at) + 1)];
});
foreach (var phrase in new[] { ".opencode/skills/p-local-manual-testing/SKILL.md", "nginx Docker + Windows UI/API",
    "свободные порты", "В этапе TodoGraph — task API, вне — standalone", "ready manifest/appUrl до теста", "cleanup своих ресурсов после" })
    Check(policy.Contains(phrase, StringComparison.Ordinal), "Policy phrase missing: " + phrase);
reference.ValidateBudget();

ProcessDefinition Correct(ProcessDefinition before)
{
    Check(before.Blocks.SelectMany(block => block.Stages).Count(stage => titles.Contains(stage.Title)) == titles.Length, "Unexpected stage mapping.");
    Check(!before.Prompt!.Contains(marker, StringComparison.Ordinal) || before.Prompt.Contains(policy, StringComparison.Ordinal), "Different stand policy; inspect first.");
    var after = before with
    {
        Prompt = before.Prompt.Contains(policy, StringComparison.Ordinal) ? before.Prompt : before.Prompt + "\n\n" + policy,
        Blocks = before.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
        {
            if (!criteria.TryGetValue(stage.Title, out var addition)) return stage;
            var text = stage.CompletionCriteria ?? "";
            Check(!text.Contains(criterionMarker, StringComparison.Ordinal) || text.Contains(addition, StringComparison.Ordinal), "Different criterion; inspect first.");
            if (text.Contains(addition, StringComparison.Ordinal)) return stage;
            var at = text.IndexOf(" При применимости Playwright", StringComparison.Ordinal);
            return stage with { CompletionCriteria = at < 0 ? text + addition : text.Insert(at, addition) };
        }).ToArray() }).ToArray(),
    };
    after.ValidateBudget();
    Check(JsonSerializer.Serialize(before with { Prompt = after.Prompt, Blocks = after.Blocks }) == JsonSerializer.Serialize(after), "Other process data changed.");
    foreach (var oldBlock in before.Blocks)
    {
        var newBlock = after.Blocks.Single(block => block.Id == oldBlock.Id);
        Check(oldBlock.Stages.Select(stage => stage.Id).SequenceEqual(newBlock.Stages.Select(stage => stage.Id)), "Stage ordering changed.");
        foreach (var old in oldBlock.Stages)
        {
            var current = newBlock.Stages.Single(stage => stage.Id == old.Id);
            Check(JsonSerializer.Serialize(old with { CompletionCriteria = current.CompletionCriteria }) == JsonSerializer.Serialize(current), "Model, instructions or routes changed.");
            Check(!criteria.ContainsKey(old.Title) || current.CompletionCriteria!.Contains(criteria[old.Title], StringComparison.Ordinal), "Criterion missing.");
            Check(criteria.ContainsKey(old.Title) || old.CompletionCriteria == current.CompletionCriteria, "Unrelated criterion changed.");
        }
    }
    var source = ProcessTextCodec.Write(after);
    Check(ProcessTextCodec.Write(ProcessTextCodec.Read(source)) == source, "Lossless round-trip failed.");
    return after;
}
async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Service Management: обязательный стенд worktree, nginx Docker + Windows UI/API на свободных портах, ready manifest/appUrl и cleanup; task API только внутри управляемого этапа",
    });
    Check(response.IsSuccessStatusCode, "Stand policy PUT failed: " + response.StatusCode);
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs.");
    return saved;
}
if (args is ["--capture", var capturePath])
{
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var all = (await client.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!;
    var full = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{all.Single(item => item.IsBuiltInDefault).Id}"))!;
    var existing = ProcessTextCodec.Read(full.SourceText);
    Console.WriteLine($"Current revision {full.DefinitionRevision}; budget {existing.Blocks.SelectMany(block => block.Stages).Max(stage => ProcessDefinition.InstructionBytes(existing.Prompt, stage))}/{ProcessDefinition.InstructionBudgetBytes}.");
    var projected = Correct(ProcessTextCodec.Read(full.SourceText));
    File.WriteAllText(capturePath, JsonSerializer.Serialize(full));
    Console.WriteLine($"Captured {full.Id}, revision {full.DefinitionRevision}; projected budget {projected.Blocks.SelectMany(block => block.Stages).Max(stage => ProcessDefinition.InstructionBytes(projected.Prompt, stage))}/{ProcessDefinition.InstructionBudgetBytes}; no changes.");
    return;
}
if (args is ["--apply", var snapshotPath])
{
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(snapshotPath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{captured.Id}"))!;
    Check(before.IsBuiltInDefault && before.DefinitionRevision == captured.DefinitionRevision && before.SourceText == captured.SourceText, "Catalog changed; recapture and inspect first.");
    var saved = await Apply(client, before);
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Not idempotent.");
    File.WriteAllText("artifacts/worktree-stand-policy-after.json", JsonSerializer.Serialize(saved));
    Console.WriteLine($"PASS installed catalog HTTP PUT/GET: revision {before.DefinitionRevision} -> {saved.DefinitionRevision}; shared rule and six criteria saved; no task refresh or runtime launch.");
    return;
}
Check(args.Length == 0, "Usage: [--capture path | --apply path]");
var original = reference with
{
    Prompt = reference.Prompt.Replace("\n\n" + policy, "", StringComparison.Ordinal) + "\nCustom process rule.",
    Blocks = reference.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => !criteria.TryGetValue(stage.Title, out var addition) ? stage : stage with
    { CompletionCriteria = stage.CompletionCriteria!.Replace(addition, "", StringComparison.Ordinal), Instructions = stage.Instructions + " Custom stage rule." }).ToArray() }).ToArray(),
};
var corrected = Correct(original);
Check(ProcessTextCodec.Write(Correct(corrected)) == ProcessTextCodec.Write(corrected), "Not idempotent.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "worktree-stand-policy-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = TodoGraph.Domain.Processes.Process.Create("Stand policy", "Initial"); process.ApplyDefinition(original);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("fixture/model", process.OpenCodePrompt!, null);
    var project = Project.Create("Historical stand policy", root);
    var task = project.CreateTask("Do not refresh", []); task.StartProcess(process);
    var historical = JsonSerializer.Serialize(task.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun, default);
    }
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected one revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated update created a version.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new { expectedRevision = before.DefinitionRevision, sourceText = before.SourceText, summary = "Stale" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale update accepted.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        Check(ProcessTextCodec.Write(ProcessDefinition.From((await repository.GetByIdAsync(process.Id, default))!)) == saved.SourceText, "SQLite lost policy.");
        Check((await repository.ListVersionsAsync(process.Id, default)).Count == 2, "Unexpected revision history.");
        var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
        Check(JsonSerializer.Serialize(run.Snapshot) == historical, "Existing run snapshot changed.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: template/shared rule, six stage criteria, budget, text round-trip, HTTP/SQLite, revision/409/idempotence; models/routes/custom rules and historical snapshot preserved. No live agent or Service Management runtime.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
