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
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var repositoryDirectory = new DirectoryInfo(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(repositoryDirectory.FullName, "BoyScout.sln")))
    repositoryDirectory = repositoryDirectory.Parent ?? throw new InvalidOperationException("Repository root not found.");
Directory.SetCurrentDirectory(repositoryDirectory.FullName);
const string uiTitle = "Тестирование UI: Playwright-сценарии";
const string postReviewTitle = "Повторные Playwright и локальные API-тесты после review";
const string policyMarker = " Playwright запускай только в видимом Google Chrome:";
const string criterionMarker = " При применимости Playwright прогон выполнен только";
const string oldBrowserRule = "Playwright запускай в видимом Google Chrome, start-maximized и viewport:null, если согласованный сценарий не задаёт иной размер. Сохрани скрипт и точную команду повторного запуска. ";
const string oldViewports = "окружением/worktree, применимыми viewport, путём скрипта и командой";
const string newViewports = "окружением/worktree, полнооконным режимом без изменения размеров, путём скрипта и командой";
const string oldNarrow = "ожидание/сохранение ввода, desktop/narrow и длинные русские подписи";
const string newNarrow = "ожидание/сохранение ввода и длинные русские подписи в полном окне";
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
var referenceStages = reference.Blocks.SelectMany(block => block.Stages).Where(IsTarget).ToArray();
Check(referenceStages.Length == 2, "Expected two Playwright stages.");
var policy = referenceStages[0].Instructions[referenceStages[0].Instructions.IndexOf(policyMarker, StringComparison.Ordinal)..];
var criterion = referenceStages[0].CompletionCriteria![referenceStages[0].CompletionCriteria!.IndexOf(criterionMarker, StringComparison.Ordinal)..];
VerifyPolicy(reference);

ProcessDefinition Correct(ProcessDefinition before)
{
    Check(before.Blocks.SelectMany(block => block.Stages).Count(IsTarget) == 2, "Expected exactly two known Playwright stages.");
    var after = before with { Blocks = before.Blocks.Select(block => block with
    {
        Stages = block.Stages.Select(stage => !IsTarget(stage) ? stage : stage with
        {
            Instructions = Append(stage.Instructions.Replace(oldViewports, newViewports, StringComparison.Ordinal)
                .Replace(oldNarrow, newNarrow, StringComparison.Ordinal).Replace(oldBrowserRule, "", StringComparison.Ordinal), policy),
            CompletionCriteria = Append(stage.CompletionCriteria ?? "", criterion),
        }).ToArray(),
    }).ToArray() };
    VerifyPolicy(after);
    // Preserve stage identity, ordering, model, transitions and unrelated custom instructions.
    Check(JsonSerializer.Serialize(before with { Blocks = after.Blocks }) == JsonSerializer.Serialize(after), "Global settings changed.");
    foreach (var old in before.Blocks.SelectMany(block => block.Stages))
    {
        var current = after.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Id == old.Id);
        Check(JsonSerializer.Serialize(IsTarget(old) ? old with { Instructions = current.Instructions, CompletionCriteria = current.CompletionCriteria } : old)
            == JsonSerializer.Serialize(current), "Unrelated stage data changed: " + old.Title);
    }
    after.ValidateBudget();
    return after;
}

async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Оба Playwright-этапа: только видимый развёрнутый Google Chrome, viewport: null; без resize и эмуляции устройств",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs from candidate.");
    VerifyPolicy(ProcessTextCodec.Read(saved.SourceText));
    return saved;
}

if (args is ["--apply", var snapshotPath])
{
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(snapshotPath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{captured.Id}"))!;
    Check(before.IsBuiltInDefault && before.DefinitionRevision == captured.DefinitionRevision && before.SourceText == captured.SourceText,
        "Live catalog changed since discovery; inspect the new revision before applying.");
    var saved = await Apply(client, before);
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated live application created a revision.");
    File.WriteAllText("artifacts/playwright-full-window-after.json", JsonSerializer.Serialize(saved));
    Console.WriteLine($"PASS installed HTTP PUT/GET: {saved.Id}, revision {before.DefinitionRevision} -> {saved.DefinitionRevision}; both stages verified, IDs/profiles/routes/custom policies preserved; no run refresh.");
    return;
}
Check(args.Length == 0 || args is ["--catalog-snapshot", _], "Usage: [--apply path | --catalog-snapshot path]");
// With no external files this reproduces the old conflicting policy and an unrelated custom rule.
var original = args.Length == 2
    ? ProcessTextCodec.Read(JsonDocument.Parse(File.ReadAllText(args[1])).RootElement.GetProperty("sourceText").GetString()!)
    : reference with { Blocks = reference.Blocks.Select(block => block with
    {
        Stages = block.Stages.Select(stage => !IsTarget(stage) ? stage : stage with
        {
            Instructions = stage.Instructions.Replace(policy, "", StringComparison.Ordinal)
                .Replace(newViewports, oldViewports, StringComparison.Ordinal).Replace(newNarrow, oldNarrow, StringComparison.Ordinal)
                + (stage.Title == postReviewTitle ? " " + oldBrowserRule.TrimEnd() : "") + " Пользовательское правило: не останавливать чужие процессы.",
            CompletionCriteria = stage.CompletionCriteria!.Replace(criterion, "", StringComparison.Ordinal),
        }).ToArray(),
    }).ToArray() };
var corrected = Correct(original);
Check(ProcessTextCodec.Write(Correct(corrected)) == ProcessTextCodec.Write(corrected), "Correction is not idempotent.");
Check(original.Blocks.SelectMany(block => block.Stages).All(old => !IsTarget(old) || corrected.Blocks.SelectMany(block => block.Stages)
    .Single(stage => stage.Id == old.Id).Instructions.StartsWith(old.Instructions.Replace(oldViewports, newViewports, StringComparison.Ordinal)
        .Replace(oldNarrow, newNarrow, StringComparison.Ordinal).Replace(oldBrowserRule, "", StringComparison.Ordinal), StringComparison.Ordinal)), "Custom instruction lost.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "playwright-full-window-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "tests.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = TodoGraph.Domain.Processes.Process.Create("Catalog", "Initial"); process.ApplyDefinition(original);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var project = Project.Create("Historical run", root);
    var task = project.CreateTask("Do not refresh existing runs", []); task.StartProcess(process);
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
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected exactly one new revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated application created a revision.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = before.SourceText, summary = "Stale overwrite" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale overwrite was accepted.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        Check(ProcessTextCodec.Write(ProcessDefinition.From((await repository.GetByIdAsync(process.Id, default))!)) == saved.SourceText, "SQLite lost policy.");
        Check((await repository.ListVersionsAsync(process.Id, default)).Count == 2, "Unexpected version history.");
        var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
        Check(JsonSerializer.Serialize(run.Snapshot) == historical, "Existing run snapshot changed.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: both template stages, no conflicting narrow/resize exception, HTTP/SQLite versioning/reload, stale 409, idempotence, stage IDs/profiles/routes/custom rules and historical snapshot preserved. Future agent/browser execution not exercised.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

void VerifyPolicy(ProcessDefinition definition)
{
    foreach (var stage in definition.Blocks.SelectMany(block => block.Stages).Where(IsTarget))
    {
        Check(stage.Instructions.EndsWith(policy, StringComparison.Ordinal), "Browser policy differs: " + stage.Title);
        foreach (var required in new[] { "channel: 'chrome'", "headless: false", "--start-maximized", "viewport: null", "запрещены setViewportSize",
            "--window-size", "CDP/ОС", "эмуляция устройств", "не запускай", "согласуй изменение списка", "фактический размер", "команду повторного запуска" })
            Check(stage.Instructions.Contains(required, StringComparison.Ordinal), "Missing browser requirement: " + required);
        Check(!stage.Instructions.Contains(oldViewports, StringComparison.Ordinal) && !stage.Instructions.Contains("desktop/narrow", StringComparison.Ordinal)
            && !stage.Instructions.Contains("если согласованный сценарий не задаёт иной размер", StringComparison.Ordinal), "Conflicting size instruction remains.");
        Check(stage.CompletionCriteria!.EndsWith(criterion, StringComparison.Ordinal), "Completion criterion does not require full window.");
    }
}
static bool IsTarget(ProcessStageDefinition stage) => stage.Title is uiTitle or postReviewTitle;
static string Append(string text, string suffix) => text.EndsWith(suffix, StringComparison.Ordinal) ? text : text + suffix;
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
