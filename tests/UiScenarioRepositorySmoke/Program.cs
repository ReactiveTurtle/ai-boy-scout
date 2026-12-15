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
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var directory = new DirectoryInfo(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(directory.FullName, "BoyScout.sln")))
    directory = directory.Parent ?? throw new InvalidOperationException("Repository root not found.");
Directory.SetCurrentDirectory(directory.FullName);
const string marker = " Хранение UI-сценариев:";
const string browserMarker = " Playwright запускай только в видимом Google Chrome:";
const string criterionMarker = " При применимости Playwright сценарии";
const string browserCriterion = " При применимости Playwright прогон";
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
var targets = reference.Blocks.SelectMany(block => block.Stages).Where(IsTarget).ToArray();
Check(targets.Length == 2, "Expected initial and post-review Playwright stages.");
var policy = targets[0].Instructions[targets[0].Instructions.IndexOf(marker, StringComparison.Ordinal)..targets[0].Instructions.IndexOf(browserMarker, StringComparison.Ordinal)];
var criterion = targets[0].CompletionCriteria![targets[0].CompletionCriteria!.IndexOf(criterionMarker, StringComparison.Ordinal)..targets[0].CompletionCriteria!.IndexOf(browserCriterion, StringComparison.Ordinal)];
foreach (var stage in targets)
{
    Check(stage.Instructions.Contains(policy, StringComparison.Ordinal) && stage.CompletionCriteria!.Contains(criterion, StringComparison.Ordinal), "Policies differ.");
    foreach (var phrase in new[] { "основном репозитории проверяемого проекта", "tests/ui/<task>.spec.ts", "ветки задачи", "Temp", "материалах задачи", "относительно корня", "команду повторного запуска", "внешний скрипт перенеси", "секреты" })
        Check(stage.Instructions.Contains(phrase, StringComparison.Ordinal), "Missing rule: " + phrase);
}

ProcessDefinition Correct(ProcessDefinition before)
{
    Check(before.Blocks.SelectMany(block => block.Stages).Count(IsTarget) == 2, "Unexpected target stages.");
    var after = before with { Blocks = before.Blocks.Select(block => block with
    {
        Stages = block.Stages.Select(stage => !IsTarget(stage) ? stage : stage with
        {
            Instructions = Insert(stage.Instructions, policy, marker, browserMarker),
            CompletionCriteria = Insert(stage.CompletionCriteria!, criterion, criterionMarker, browserCriterion),
        }).ToArray(),
    }).ToArray() };
    after.ValidateBudget();
    foreach (var old in before.Blocks.SelectMany(block => block.Stages))
    {
        var current = after.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Id == old.Id);
        Check(JsonSerializer.Serialize(IsTarget(old) ? old with { Instructions = current.Instructions, CompletionCriteria = current.CompletionCriteria } : old)
            == JsonSerializer.Serialize(current), "Unrelated stage data changed: " + old.Title);
    }
    Check(ProcessTextCodec.Write(ProcessTextCodec.Read(ProcessTextCodec.Write(after))) == ProcessTextCodec.Write(after), "Text round-trip failed.");
    return after;
}

async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "UI-сценарии и файлы повторного запуска хранятся в основном репозитории проекта, не в Temp/материалах задачи",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs.");
    return saved;
}

if (args is ["--apply", var snapshotPath])
{
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(snapshotPath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{captured.Id}"))!;
    Check(before.IsBuiltInDefault && before.DefinitionRevision == captured.DefinitionRevision && before.SourceText == captured.SourceText, "Live catalog changed; inspect before applying.");
    var saved = await Apply(client, before);
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Not idempotent.");
    File.WriteAllText("artifacts/ui-scenarios-repo-after.json", JsonSerializer.Serialize(saved));
    Console.WriteLine($"PASS installed HTTP PUT/GET: revision {before.DefinitionRevision} -> {saved.DefinitionRevision}; both stages updated; no run refresh.");
    return;
}
Check(args.Length == 0, "Usage: [--apply snapshotPath]");
var original = reference with { Blocks = reference.Blocks.Select(block => block with
{
    Stages = block.Stages.Select(stage => !IsTarget(stage) ? stage : stage with
    {
        Instructions = stage.Instructions.Replace(policy, "", StringComparison.Ordinal) + " Пользовательское правило: не останавливать чужие процессы.",
        CompletionCriteria = stage.CompletionCriteria!.Replace(criterion, "", StringComparison.Ordinal),
    }).ToArray(),
}).ToArray() };
var corrected = Correct(original);
Check(ProcessTextCodec.Write(Correct(corrected)) == ProcessTextCodec.Write(corrected), "Correction is not idempotent.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "ui-scenarios-repo-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = TodoGraph.Domain.Processes.Process.Create("Catalog", "Initial"); process.ApplyDefinition(original);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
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
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated update created a version.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new { expectedRevision = before.DefinitionRevision, sourceText = before.SourceText, summary = "Stale" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale update accepted.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        Check(ProcessTextCodec.Write(ProcessDefinition.From((await repository.GetByIdAsync(process.Id, default))!)) == saved.SourceText, "SQLite lost policy.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: both template stages, text round-trip, HTTP/SQLite persistence, stale 409, idempotence, IDs/profiles/routes/custom rules preserved. Future agent/browser execution not exercised.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static bool IsTarget(ProcessStageDefinition stage) => stage.Title is "Тестирование UI: Playwright-сценарии" or "Повторные Playwright и локальные API-тесты после review";
static string Insert(string text, string policy, string marker, string anchor)
{
    if (text.Contains(policy, StringComparison.Ordinal)) return text;
    Check(!text.Contains(marker, StringComparison.Ordinal), "Different repository policy exists; inspect it first.");
    var index = text.IndexOf(anchor, StringComparison.Ordinal);
    Check(index >= 0, "Expected browser policy anchor missing.");
    return text.Insert(index, policy);
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
