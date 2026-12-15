using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Api.ToolWork;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "process-deletion", Guid.NewGuid().ToString("N"))).FullName;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
builder.Services.AddSignalR();
builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
builder.Services.Configure<OpenCodeServerOptions>(_ => { });
builder.Services.AddHttpClient<IOpenCodeSessionClient, OpenCodeSessionClient>();
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddSingleton<OpenCodeInboxState>();
builder.Services.AddScoped<ProcessRunStopper>();
builder.Services.AddScoped<ToolWorkService>();
await using var app = builder.Build();
app.UseDefaultFiles(); app.UseStaticFiles();
app.MapProcessEndpoints(); app.MapProcessRunEndpoints(); app.MapProjectEndpoints(); app.MapToolWorkEndpoints();
app.MapGet("/api/opencode/models", () => new[] { new OpenCodeModelOption("fixture/model", "fixture", "Fixture", []) });
app.MapGet("/api/inbox", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>() });
app.MapFallbackToFile("index.html");

var legacyId = Guid.NewGuid();
var ordinary = Definition.Create("Процесс с историей", "Сохрани требования и запроси подтверждение.");
ordinary.SetOpenCodeProfile("fixture/model", "Работай только в рамках задачи.", null);
var builtIn = Definition.Create("Встроенный процесс", "Согласуй результат.");
builtIn.SetOpenCodeProfile("fixture/model", "Не выполняй внешние действия.", null);
builtIn.MarkAsDefault();
var project = Project.Create("Удаление процесса: тест", root);
var task = project.CreateTask("История задачи должна сохраниться", []);
var unstarted = project.CreateTask("Новая задача", []);
var switchTask = project.CreateTask("Другая задача", []);
task.StartProcess(ordinary);
var run = task.CurrentProcessRun!;
run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_preserved", "http://localhost/session/ses_preserved");
task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "Согласовать результат?", "Ожидание пользователя", null)
{ Artifacts = [new ProcessArtifactResult("Requirements.md", "# Требования\n\nНе удалять историю.")] });
switchTask.StartProcess(builtIn);
Dictionary<string, string> before;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.GetService<IMigrator>().MigrateAsync("20261119152713_AddHistoryNavigationAnalysis");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO processes (Id, Name, IsBuiltInDefault, DefinitionRevision) VALUES ({legacyId}, {"До миграции"}, {false}, {0})");
    var legacyBlockId = Guid.NewGuid();
    var legacyStageId = Guid.NewGuid();
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_blocks (Id, ProcessId, Position) VALUES ({legacyBlockId}, {legacyId}, {0})");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_stages (Id, ProcessBlockId, Position, Title, Instructions) VALUES ({legacyStageId}, {legacyBlockId}, {0}, {"Исходный этап"}, {"Сохрани исходные инструкции."})");
    await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "EF model drift");
    var legacy = await db.Processes.AsNoTracking().SingleAsync(item => item.Id == legacyId);
    Check(!legacy.IsDeleted && legacy.Name == "До миграции", "Migration hid/changed existing definition");
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    await definitions.AddAsync(ordinary, default); await definitions.AddAsync(builtIn, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    await runs.SaveAsync(task.Id, run, default);
    await runs.SaveAsync(switchTask.Id, switchTask.CurrentProcessRun!, default);
    await scope.ServiceProvider.GetRequiredService<ArtifactReviewHandler>().AddAsync(project.Id, task.Id, run.Id,
        run.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Markdown).Id, "Сохрани комментарий", null, default);
    before = await Fingerprint(db);
}
await app.StartAsync();
try
{
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var runUrl = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";
    var original = (await http.GetFromJsonAsync<ProcessRunDto>(runUrl))!;
    var source = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{ordinary.Id}"))!;
    Check((await http.DeleteAsync($"/api/processes/{builtIn.Id}")).StatusCode == HttpStatusCode.Conflict, "Deleted built-in default");
    Check((await http.DeleteAsync($"/api/processes/{Guid.NewGuid()}")).StatusCode == HttpStatusCode.NotFound, "Missing ID accepted");
    Check((await http.DeleteAsync($"/api/processes/{ordinary.Id}")).StatusCode == HttpStatusCode.NoContent, "Deletion failed");
    Check((await http.DeleteAsync($"/api/processes/{ordinary.Id}")).StatusCode == HttpStatusCode.NotFound, "Repeated deletion accepted");
    var catalog = (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!;
    Check(catalog.All(item => item.Id != ordinary.Id) && catalog.Any(item => item.Id == builtIn.Id), "Catalog visibility is wrong");
    Check(JsonSerializer.Serialize(source) == JsonSerializer.Serialize(await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{ordinary.Id}")), "Historical definition changed");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check((await db.Processes.AsNoTracking().SingleAsync(item => item.Id == ordinary.Id)).IsDeleted, "No durable deletion marker");
        Check(JsonSerializer.Serialize(before) == JsonSerializer.Serialize(await Fingerprint(db)), "Deletion changed dependent data");
        await BuiltInDefaultProcessSeeder.SeedAsync(db);
        Check(await db.Processes.CountAsync() == 3, "Startup seeding recreated removed process");
    }
    // Adding the new deletion marker cannot invalidate a stale editor's update or resurrect the catalog entry.
    var rename = await http.PutAsJsonAsync($"/api/processes/{ordinary.Id}", new RenameProcessRequest("Исторический процесс"));
    Check(rename.IsSuccessStatusCode && (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!.All(item => item.Id != ordinary.Id), "Historical update resurrected process");
    var preserved = (await http.GetFromJsonAsync<ProcessRunDto>(runUrl))!;
    Check(original.Id == preserved.Id && preserved.Status == ProcessRunStatus.WaitingForUser &&
        JsonSerializer.Serialize(original.StageExecutions) == JsonSerializer.Serialize(preserved.StageExecutions) &&
        JsonSerializer.Serialize(original.Artifacts) == JsonSerializer.Serialize(preserved.Artifacts) &&
        JsonSerializer.Serialize(original.TaskLog) == JsonSerializer.Serialize(preserved.TaskLog), "Existing run/chat/history changed");
    var startUrl = $"/api/projects/{project.Id}/tasks/{unstarted.Id}/process-run";
    Check((await http.PostAsJsonAsync(startUrl, new StartProcessRunRequest(ordinary.Id))).StatusCode == HttpStatusCode.Conflict, "Deleted process started through old ID");
    Check((await http.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{unstarted.Id}/tool-work/start", new StartToolWork(Guid.NewGuid(), ordinary.Id))).StatusCode == HttpStatusCode.Conflict, "Tool-driven start accepted deleted process");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
        await Reject(async () => await handler.GetSwitchSnapshotAsync(project.Id, switchTask.Id, switchTask.CurrentProcessRun!.Id, ordinary.Id, default));
        await Reject(async () => await handler.SwitchAsync(project.Id, switchTask.Id, switchTask.CurrentProcessRun!.Id, ordinary.CaptureSnapshot(), default));
        var resumed = await handler.SubmitUserResponseAsync(project.Id, task.Id, "Продолжить", default);
        Check(resumed?.Id == run.Id && resumed.Status == ProcessRunStatus.Running, "Existing run cannot continue after deletion");
    }
    Console.WriteLine($"PASS: migration, 204/404/409, hidden catalog, rejected legacy/tool-driven start and switch, unchanged dependent tables ({before.Count}), existing run continuation. Evidence: {root}");
    if (args.Length > 0)
    {
        var start = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ProcessDeletionSmoke/browser.cjs", args[0], app.Urls.Single(), root }) start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!;
        await browser.WaitForExitAsync();
        Check(browser.ExitCode == 0, "Browser scenario failed");
    }
}
finally { await app.StopAsync(); }

static async Task Reject(Func<Task> action)
{
    try { await action(); } catch (InvalidOperationException error) when (error.Message.Contains("удалён из каталога")) { return; }
    throw new InvalidOperationException("Deleted process switch was accepted");
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task<Dictionary<string, string>> Fingerprint(TodoGraphDbContext db)
{
    await db.Database.OpenConnectionAsync();
    var connection = db.Database.GetDbConnection();
    var tables = new List<string>();
    await using (var command = connection.CreateCommand())
    {
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name <> 'processes' ORDER BY name";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
    }
    var hashes = new Dictionary<string, string>();
    foreach (var table in tables)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM \"" + table.Replace("\"", "\"\"") + "\"";
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            var values = new object[reader.FieldCount]; reader.GetValues(values);
            rows.Add(JsonSerializer.Serialize(values.Select(value => value is DBNull ? null : value)));
        }
        rows.Sort(StringComparer.Ordinal);
        hashes[table] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rows))));
    }
    return hashes;
}
