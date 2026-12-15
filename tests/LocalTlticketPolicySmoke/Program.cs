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
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1.");
const string marker = " Локальная авторизация Service Management:";
const string anchor = " Playwright запускай только в видимом Google Chrome:";
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
var targets = reference.Blocks.SelectMany(block => block.Stages).Where(IsTarget).ToArray();
Check(targets.Length == 2, "Expected two UI testing stages.");
var policy = targets[0].Instructions[targets[0].Instructions.IndexOf(marker, StringComparison.Ordinal)..targets[0].Instructions.IndexOf(anchor, StringComparison.Ordinal)];
foreach (var stage in targets)
{
    Check(stage.Instructions.Contains(policy, StringComparison.Ordinal), "Auth policies differ.");
    foreach (var phrase in new[] { "denis.aktuganov", "%LOCALAPPDATA%/opencode/service-management/tlticket.json", "вне Git/TodoGraph",
        "service-management-ui/references/local-tlticket.md", "перечитывай внутри скрипта", "URL/порт — из manifest", "локальный travelline", "userPrompt",
        "пользователь прислал новую — агент сам атомарно обновляет файл", "один раз повторяет вход", "Не отправляй в настройки TodoGraph", "cleanup" })
        Check(stage.Instructions.Contains(phrase, StringComparison.Ordinal), "Missing policy phrase: " + phrase);
}

ProcessDefinition Correct(ProcessDefinition before)
{
    Check(before.Blocks.SelectMany(block => block.Stages).Count(IsTarget) == 2, "Unexpected target stages.");
    var after = before with { Blocks = before.Blocks.Select(block => block with
    {
        Stages = block.Stages.Select(stage => !IsTarget(stage) ? stage : stage with { Instructions = Insert(stage.Instructions) }).ToArray(),
    }).ToArray() };
    after.ValidateBudget();
    foreach (var old in before.Blocks.SelectMany(block => block.Stages))
    {
        var current = after.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Id == old.Id);
        Check(JsonSerializer.Serialize(IsTarget(old) ? old with { Instructions = current.Instructions } : old) == JsonSerializer.Serialize(current),
            "Unrelated stage data changed: " + old.Title);
    }
    Check(ProcessTextCodec.Write(ProcessTextCodec.Read(ProcessTextCodec.Write(after))) == ProcessTextCodec.Write(after), "Text round-trip failed.");
    return after;
}
string Insert(string text)
{
    if (text.Contains(policy, StringComparison.Ordinal)) return text;
    Check(!text.Contains(marker, StringComparison.Ordinal), "A different auth policy already exists; inspect first.");
    var at = text.IndexOf(anchor, StringComparison.Ordinal);
    Check(at >= 0, "Browser anchor missing.");
    return text.Insert(at, policy);
}
async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Локальный файл _TLTICKET Service Management: агенты перечитывают его и сохраняют новое значение от пользователя, без раздела настроек",
    });
    Check(response.IsSuccessStatusCode, "Policy PUT failed: " + response.StatusCode);
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs.");
    return saved;
}
if (args is ["--capture", var capturePath])
{
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var all = (await client.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!;
    var process = all.Single(item => item.IsBuiltInDefault);
    var full = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var correctedLive = Correct(ProcessTextCodec.Read(full.SourceText));
    var maxBytes = correctedLive.Blocks.SelectMany(block => block.Stages).Max(stage => ProcessDefinition.InstructionBytes(correctedLive.Prompt, stage));
    File.WriteAllText(capturePath, JsonSerializer.Serialize(full));
    Console.WriteLine($"Captured catalog {full.Id}, revision {full.DefinitionRevision}; projected max stage {maxBytes}/{ProcessDefinition.InstructionBudgetBytes} bytes; no changes.");
    return;
}
if (args is ["--apply", var snapshotPath])
{
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(snapshotPath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{captured.Id}"))!;
    Check(before.IsBuiltInDefault && before.DefinitionRevision == captured.DefinitionRevision && before.SourceText == captured.SourceText,
        "Live catalog changed; recapture and inspect first.");
    var saved = await Apply(client, before);
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Not idempotent.");
    File.WriteAllText("artifacts/local-tlticket-policy-after.json", JsonSerializer.Serialize(saved));
    Console.WriteLine($"PASS installed HTTP PUT/GET: revision {before.DefinitionRevision} -> {saved.DefinitionRevision}; two auth instructions updated; no run refresh.");
    return;
}
Check(args.Length == 0, "Usage: [--capture path | --apply path]");
var original = reference with { Blocks = reference.Blocks.Select(block => block with
{
    Stages = block.Stages.Select(stage => !IsTarget(stage) ? stage : stage with
    { Instructions = stage.Instructions.Replace(policy, "", StringComparison.Ordinal) + " Пользовательское правило: не менять чужие процессы." }).ToArray(),
}).ToArray() };
var corrected = Correct(original);
Check(ProcessTextCodec.Write(Correct(corrected)) == ProcessTextCodec.Write(corrected), "Not idempotent.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "local-tlticket-policy-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = TodoGraph.Domain.Processes.Process.Create("Auth policy", "Initial"); process.ApplyDefinition(original);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("fixture/model", process.OpenCodePrompt!, null);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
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
        Check(ProcessTextCodec.Write(ProcessDefinition.From((await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(process.Id, default))!)) == saved.SourceText,
            "SQLite lost policy.");
    await app.StopAsync();
    Console.WriteLine("PASS: initial/post-review policies, text round-trip, real HTTP/SQLite, revision/409/idempotence and unrelated models/routes/custom rules preserved. No live LLM or Service Management.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
static bool IsTarget(ProcessStageDefinition stage) => stage.Title is "Тестирование UI: Playwright-сценарии" or "Повторные Playwright и локальные API-тесты после review";
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
