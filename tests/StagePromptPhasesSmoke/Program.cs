using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.StageAutomation;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;
using static ContractChecks;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
if (args.Contains("--live-readonly"))
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var list = (await http.GetFromJsonAsync<ProcessDto[]>("/api/processes", json))!;
    var before = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{list.First().Id}", json))!;
    var definition = ProcessTextCodec.Read(before.SourceText); var id = definition.Blocks[0].Stages[0].Id;
    var candidate = definition with { Blocks = definition.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage.Id == id
        ? stage with { BackwardLink = null, Workflow = Workflow([Route("finish") with { AfterSourceInstructions = "Live read-only validation only; do not execute" }]),
            BeforeInstructions = "Prompt contract validation only", AfterInstructions = "Common After contract validation only" } : stage).ToArray() }).ToArray() };
    var source = ProcessTextCodec.Write(candidate);
    using (var valid = await http.PostAsJsonAsync($"/api/processes/{before.Id}/source/validate", new ValidateProcessTextRequest(before.DefinitionRevision, source), json))
        Check(valid.StatusCode == HttpStatusCode.NoContent, "Installed prompt source validation failed: " + await valid.Content.ReadAsStringAsync());
    using (var invalid = await http.PostAsJsonAsync($"/api/processes/{before.Id}/source/validate", new ValidateProcessTextRequest(before.DefinitionRevision,
        source.Replace("\"routing\":\"OutgoingCount\"", "\"routing\":\"Conditions\"", StringComparison.Ordinal)), json))
        Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Installed source accepted prompt fields in an unconverted workflow.");
    Check((await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}", json))!.SourceText == before.SourceText, "Read-only probe changed working source.");
    Console.WriteLine("PASS installed prompt API: before/after/route prompt source validate204, invalid legacy-format400, working source unchanged. No save/start/LLM/AInbox calls."); return;
}
var output = Directory.CreateDirectory(Path.GetFullPath("artifacts/stage-prompt-phases/" + Guid.NewGuid().ToString("N"))).FullName;
PromptDomainChecks.Run(output);
if (args.Contains("--domain")) return;
await MigrationCheck();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "fixture.db"));
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddScoped<StageAutomationStore>().AddSingleton<StageAutomationRunner>();
var owner = new ChoiceFixture(); string api = "";
builder.Services.AddSingleton<IInboxChoiceRequests>(_ => new AInboxChoiceRequests(() => new HttpClient { BaseAddress = new Uri(api) }));
await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles(); app.MapProcessEndpoints(); app.MapManualRouteEndpoints(); owner.Map(app);
app.MapGet("/api/projects", async (IProjectRepository projects) => (await projects.ListAsync(default)).Select(ProjectDto.From));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async (Guid projectId, Guid taskId, IProjectRepository projects) =>
    ProjectTaskDto.From(projectId, (await projects.GetByIdAsync(projectId, default))!.Tasks.Single(task => task.Id == taskId)));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run", (Guid projectId, Guid taskId, ProcessRunHandler handler) => handler.GetAsync(projectId, taskId, default));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/timeline", (Guid projectId, Guid taskId, ITaskTimelineReader reader) => reader.ReadPageAsync(projectId, taskId, null, 10, default));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-runs/{runId:guid}/artifact-comments", () => Array.Empty<object>());
app.MapGet("/api/opencode/models", () => Array.Empty<object>());
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
app.MapFallbackToFile("index.html");
await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
await app.StartAsync(); api = app.Urls.Single();
try
{
    await PromptWorkerChecks.RunAsync(app, output, owner);
    using var http = new HttpClient { BaseAddress = new Uri(api) };
    Guid processId, firstId, secondId, projectId, taskId; string oldSnapshot;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var definition = Definition.Create("Сохраняемые промпты этапа", "Исходная основная работа"); definition.SetOpenCodeProfile("fixture/model", "No fabricated approval", null);
        var block = definition.Blocks[0]; firstId = block.Stages[0].Id; secondId = block.AddStage("Второй этап", "Основная работа второго этапа").Id;
        var thirdId = block.AddStage("Прежний сосед", "Обычная работа").Id;
        block.ConfigureStageBehavior(firstId, null, Workflow([Route("next", secondId)]));
        block.ConfigureStageBehavior(secondId, null, Workflow([Route("next", thirdId, "Результат готов к следующему этапу"), Route("back", firstId, "Нужна конкретная доработка")]));
        processId = definition.Id; await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        var project = Project.Create("Source and browser prompt fixture", output); projectId = project.Id;
        var task = project.CreateTask("Historical snapshot before prompt configuration", []); taskId = task.Id; task.StartProcess(definition);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
        oldSnapshot = JsonSerializer.Serialize(task.CurrentProcessRun!.Snapshot, json);
    }
    var before = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!;
    var definitionSource = ProcessTextCodec.Read(before.SourceText);
    var changed = definitionSource with { Blocks = definitionSource.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage.Id == firstId
        ? stage with { BeforeInstructions = "Общие инструкции до основной работы", AfterInstructions = "Общие инструкции после выбранного выхода",
            Workflow = Workflow([Route("next", secondId) with { BeforeTargetInstructions = "Подготовка второго этапа по фактическому входу", AfterSourceInstructions = "Завершение работы первого этапа по выбранному выходу" }]) } : stage).ToArray() }).ToArray() };
    var source = ProcessTextCodec.Write(changed);
    using (var valid = await http.PostAsJsonAsync($"/api/processes/{processId}/source/validate", new ValidateProcessTextRequest(before.DefinitionRevision, source), json)) valid.EnsureSuccessStatusCode();
    using (var save = await http.PutAsJsonAsync($"/api/processes/{processId}/source", new ApplyProcessTextRequest(before.DefinitionRevision, source, "Explicit prompt-phase configuration"), json)) save.EnsureSuccessStatusCode();
    var after = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!;
    Check(after.DefinitionRevision == before.DefinitionRevision + 1 && after.Blocks[0].Stages[0].BeforeInstructions == changed.Blocks[0].Stages[0].BeforeInstructions &&
        after.Blocks[0].Stages[0].AfterInstructions == changed.Blocks[0].Stages[0].AfterInstructions, "Prompt source save lost fields/revision.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var old = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
        Check(JsonSerializer.Serialize(old.Snapshot, json) == oldSnapshot && old.CurrentStageSnapshot!.BeforeInstructions is null, "New prompt settings rewrote historical execution.");
    }
    Guid phaseTaskId;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(projectId, default))!;
        var task = project.CreateTask("После работы — отдельная сохраняемая фаза", []); phaseTaskId = task.Id; await projects.SaveChangesAsync(default);
        var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>(); await handler.StartAsync(projectId, phaseTaskId, processId, default);
        await handler.SubmitStageResultAsync(projectId, phaseTaskId, Result("next"), default);
        var persisted = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(phaseTaskId, default))!;
        Check(persisted.PendingAfterTransition?.Id == "next" && persisted.CurrentStageId == firstId && persisted.CurrentStageSnapshot!.AfterInstructions is not null, "SQLite lost pending phase or snapshot prompt fields.");
    }
    var dto = (await http.GetFromJsonAsync<ProcessRunDto>($"/api/projects/{projectId}/tasks/{phaseTaskId}/process-run", json))!;
    Check(dto.CurrentStagePhase == "After" && dto.Status == ProcessRunStatus.Running, "Consumer DTO hides running After phase.");
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/StagePromptPhasesSmoke/browser.cjs", api, processId.ToString(), firstId.ToString(), secondId.ToString(),
            projectId.ToString(), phaseTaskId.ToString(), output, args.FirstOrDefault(arg => arg.StartsWith("http://")) ?? api }) start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(); Check(browser.ExitCode == 0, "Prompt Chrome checks failed.");
        var reread = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!;
        Check(reread.Blocks[0].Stages[0].BeforeInstructions == after.Blocks[0].Stages[0].BeforeInstructions && reread.Blocks[0].Stages[0].AfterInstructions == after.Blocks[0].Stages[0].AfterInstructions,
            "Graph save lost before/after source sections.");
    }
    Console.WriteLine("PASS source HTTP/SQLite: additive prompt fields, atomic revision, lossless before/after markers and route prompts, unchanged old run, durable pending phase/consumer DTO.");
    Console.WriteLine("Evidence: " + output);
}
finally { await app.StopAsync(); }

async Task MigrationCheck()
{
    await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite($"Data Source={Path.Combine(output, "upgrade.db")}").Options);
    var migrations = db.Database.GetMigrations().ToArray(); Check(migrations[^1].EndsWith("AddStagePromptPhases", StringComparison.Ordinal), "New migration is not the current model snapshot.");
    await db.GetService<IMigrator>().MigrateAsync(migrations[^2]);
    var legacy = Definition.Create("Pre-prompt snapshot", "Historical main instructions"); legacy.SetOpenCodeProfile("fixture/model", "Old base", null);
    var stage = legacy.CaptureSnapshot().StageSnapshots.Single();
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_stage_snapshots (Hash,Model,Variant,Title,BasePrompt,Instructions,Role) VALUES ({stage.Hash},{stage.Model},{stage.Variant},{stage.Title},{stage.BasePrompt},{stage.Instructions},{stage.Role.ToString()})");
    await db.Database.MigrateAsync(); Check(!db.Database.HasPendingModelChanges(), "Prompt migration model drift.");
    var row = await db.ProcessStageSnapshots.AsNoTracking().SingleAsync();
    Check(row.BeforeInstructions is null && row.AfterInstructions is null && ProcessStageSnapshot.Rehydrate(row.Hash, row.Model, row.BasePrompt, row.Instructions,
        null, row.Role, row.Variant, row.Title).Hash == stage.Hash, "Additive migration changed legacy hash or invented prompts.");
    await db.GetService<IMigrator>().MigrateAsync(migrations[^2]);
    await db.Database.MigrateAsync();
    Check(await db.ProcessStageSnapshots.AsNoTracking().AnyAsync(snapshot => snapshot.Hash == stage.Hash), "Own migration down/up lost old snapshot.");
    Console.WriteLine("PASS normal SQLite upgrade: nullable prompt columns preserve a pre-migration snapshot/hash; current model matches migration snapshot.");
}
