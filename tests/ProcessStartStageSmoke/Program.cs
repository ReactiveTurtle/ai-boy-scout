using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
var output = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "process-start-stage", Guid.NewGuid().ToString("N")))).FullName;
if (args.Contains("--preflight-live")) { await MigrationChecks.LiveCopy(output); return; }
DomainChecks.Run();
var database = Path.Combine(output, "test.db");
var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite($"Data Source={database}").Options;
await using (var db = new TodoGraphDbContext(options))
{
    await db.GetService<IMigrator>().MigrateAsync("20261119165729_SoftDeleteCatalogProcesses");
    var legacyRunId = Guid.NewGuid();
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_runs (Id, ProjectTaskId, ProcessId, ProcessName, Status) VALUES ({legacyRunId}, {Guid.NewGuid()}, {Guid.NewGuid()}, {"Legacy start row"}, {"Stopped"})");
    await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "Model/snapshot drift");
    var row = await db.ProcessRuns.AsNoTracking().SingleAsync(run => run.Id == legacyRunId);
    Check(row.StartStageId is null && row.ProcessName == "Legacy start row" && row.Status.ToString() == "Stopped", "Upgrade changed existing run");
    await db.GetService<IMigrator>().MigrateAsync("20261119165729_SoftDeleteCatalogProcesses");
    await db.Database.MigrateAsync();
    Check((await db.ProcessRuns.AsNoTracking().SingleAsync(run => run.Id == legacyRunId)).StartStageId is null, "Own down/up changed legacy run");
}
Console.WriteLine("PASS: additive migration and own down/up preserve legacy run; model matches snapshot.");

var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders().AddSimpleConsole().SetMinimumLevel(LogLevel.Error);
builder.Services.AddDbContext<TodoGraphDbContext>(configure => configure.UseSqlite($"Data Source={database}"));
builder.Services.AddScoped<IProcessRepository, EfProcessRepository>();
builder.Services.AddScoped<IProcessRunRepository, EfProcessRunRepository>();
builder.Services.AddScoped<IProjectRepository, EfProjectRepository>();
builder.Services.AddScoped<ProcessCatalogHandler>();
await using var app = builder.Build();
Guid processId, projectId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var process = Definition.Create("Выбор старта без перестановки этапов", "Первый этап по умолчанию.");
    process.SetOpenCodeProfile("fixture/model", "Проверяйте результат.", null);
    process.Blocks[0].UpdateStageTitle(process.Blocks[0].Stages[0].Id, "Прежний старт");
    process.Blocks[0].AddStage("Новый старт в том же блоке", "Независимая точка входа.");
    var other = process.AddBlock("Старт из другого блока.");
    other.UpdateStageTitle(other.Stages[0].Id, "Другой блок");
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    processId = process.Id;
    var project = Project.Create("Start fixture", output);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    projectId = project.Id;
}
app.MapProcessEndpoints();
app.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/model", providerId = "fixture", name = "Fixture", variants = Array.Empty<string>() } });
app.MapGet("/api/{**rest}", () => Array.Empty<object>());
app.MapPost("/fixture/start", async (IProjectRepository projects, IProcessRepository processes, IProcessRunRepository runs) =>
{
    var project = (await projects.GetByIdAsync(projectId, default))!;
    var process = (await processes.GetByIdAsync(processId, default))!;
    var task = project.CreateTask("Проверка фактического начала запуска", []);
    await projects.SaveChangesAsync(default);
    task.StartProcess(process);
    await runs.SaveAsync(task.Id, task.CurrentProcessRun!, default);
    return Results.Ok(new { taskId = task.Id, currentStageId = task.CurrentProcessRun!.CurrentStageId, currentBlockId = task.CurrentProcessRun.CurrentBlockId, startStageId = task.CurrentProcessRun.Snapshot.StartStageId });
});
app.MapGet("/fixture/run/{taskId:guid}", async (Guid taskId, IProcessRunRepository runs) =>
{
    var run = (await runs.GetForProjectTaskAsync(taskId, default))!;
    return Results.Ok(new { currentStageId = run.CurrentStageId, currentBlockId = run.CurrentBlockId, startStageId = run.Snapshot.StartStageId, revision = run.Snapshot.DefinitionRevision });
});
app.MapPost("/fixture/change-model/{taskId:guid}", async (Guid taskId, IProcessRunRepository runs) =>
{
    var run = (await runs.GetForProjectTaskAsync(taskId, default))!;
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_start_model_fixture", "http://127.0.0.1/session/ses_start_model_fixture");
    run.BlockCurrentStage(TodoGraph.Domain.Processes.ProcessRun.OpenCodeStageModelUnavailableError);
    run.ChangeStageModel(run.CurrentStageExecutionId.Value, run.CurrentStageResumeLogSequence, "fixture/replacement", null);
    await runs.SaveAsync(taskId, run, default);
    return Results.Ok(new { startStageId = run.Snapshot.StartStageId });
});
var webRoot = Path.GetFullPath("src/TodoGraph.Api/wwwroot");
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(webRoot) });
app.MapFallback(() => Results.File(Path.Combine(webRoot, "index.html"), "text/html"));
await app.StartAsync();
try
{
    var start = new ProcessStartInfo("node") { UseShellExecute = false };
    start.ArgumentList.Add("tests/ProcessStartStageSmoke/browser.cjs");
    start.ArgumentList.Add(app.Urls.Single()); start.ArgumentList.Add(processId.ToString()); start.ArgumentList.Add(output);
    var ui = args.FirstOrDefault(argument => argument.StartsWith("http://"));
    if (ui is not null) start.ArgumentList.Add(ui);
    using var browser = System.Diagnostics.Process.Start(start)!;
    await browser.WaitForExitAsync(); Check(browser.ExitCode == 0, "Start stage browser scenario failed");
    Console.WriteLine($"PASS: actual new runs, reloaded snapshots and independent start. Evidence: {output}");
}
finally { await app.StopAsync(); }

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
