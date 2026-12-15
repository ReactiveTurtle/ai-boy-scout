using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "process-version-" + Guid.NewGuid().ToString("N")))).FullName;
var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + Path.Combine(root, "test.db")).Options;
await using (var upgrade = new TodoGraphDbContext(options))
{
    await upgrade.GetService<IMigrator>().MigrateAsync("20261113130000_AddRecoveryScheduling");
    var id = Guid.NewGuid(); var task = Guid.NewGuid(); var process = Guid.NewGuid();
    await upgrade.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_runs (Id, ProjectTaskId, ProcessId, ProcessName, Status) VALUES ({id}, {task}, {process}, {"Legacy row"}, {"Stopped"})");
    await upgrade.Database.MigrateAsync();
    Check(!upgrade.Database.HasPendingModelChanges(), "Model/snapshot drift");
    var row = await upgrade.ProcessRuns.SingleAsync(item => item.Id == id);
    Check(row.DefinitionRevision is null && row.ProcessName == "Legacy row" && row.Status == ProcessRunStatus.Stopped,
        "Upgrade invented a revision or changed an existing run");
}
Console.WriteLine("PASS SQLite upgrade preserves existing run and NULL revision; model matches migration snapshot.");

var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders();
builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddSingleton<OpenCodeInboxState>();
builder.Services.AddScoped<ProcessRunStopper>();
builder.Services.AddHttpClient<IOpenCodeSessionClient, OpenCodeSessionClient>();
await using var app = builder.Build();
app.MapProcessRunEndpoints();
Console.WriteLine("Starting isolated HTTP fixture.");
await app.StartAsync().WaitAsync(TimeSpan.FromSeconds(20));
using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(20) };
Console.WriteLine("Creating recorded revision fixture.");
var recorded = await Create("Recorded");
await Rename(recorded.Process, 6);
var dto = await Get(recorded);
Check(dto.DefinitionRevision == 4 && dto.RefreshTargetVersion is { DefinitionRevision: 6 } targetAtSix && targetAtSix.ProcessId == recorded.Process,
    "HTTP GET did not retain v4 -> v6");
await using (var scope = app.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var run = (await runs.GetForProjectTaskAsync(recorded.Task, default))!;
    Check(run.Snapshot.DefinitionRevision == 4, "Stored origin did not reload");
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_version", "http://127.0.0.1/session/ses_version");
    run.BlockCurrentStage(ProcessRun.OpenCodeStageModelUnavailableError);
    run.ChangeStageModel(run.CurrentStageExecutionId.Value, run.CurrentStageResumeLogSequence, "fixture/replacement", null);
    Check(run.Snapshot.DefinitionRevision == 4, "Task model override lost captured origin");
    await runs.SaveAsync(recorded.Task, run, default);
}
Check((await Get(recorded)).DefinitionRevision == 4, "Task model override did not preserve persisted origin");
await ClearRevision(recorded);
Check((await Get(recorded)).DefinitionRevision is null, "Legacy task-local override invented a source revision");
Console.WriteLine("PASS HTTP v4 -> v6 and captured origin retained through reload/task-local model change; legacy overrides remain unknown.");

var legacy = await Create("Legacy");
await ClearRevision(legacy);
await Rename(legacy.Process, 6);
Check((await Get(legacy)).DefinitionRevision == 4, "Unique legacy snapshot failed to resolve");
await using (var check = new TodoGraphDbContext(options))
    Check((await check.ProcessRuns.AsNoTracking().SingleAsync(item => item.ProjectTaskId == legacy.Task)).DefinitionRevision is null,
        "A read backfilled a legacy run");
await Rename(legacy.Process, 60);
Check((await Get(legacy)).DefinitionRevision == 4, "Legacy origin outside latest 50 was missed");
await using (var scope = app.Services.CreateAsyncScope())
{
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    var original = (await definitions.GetVersionAsync(legacy.Process, 4, default))!;
    var process = (await definitions.GetByIdAsync(legacy.Process, default))!;
    process.ApplyDefinition(ProcessTextCodec.Read(original.SourceText));
    await definitions.SaveChangesAsync(default);
}
Check((await Get(legacy)).DefinitionRevision is null, "Duplicate equivalent revisions arbitrarily resolved to one number");
await using (var db = new TodoGraphDbContext(options))
    await db.ProcessVersions.Where(item => item.ProcessId == legacy.Process).ExecuteDeleteAsync();
Check((await Get(legacy)).DefinitionRevision is null, "Missing history invented a revision");
Console.WriteLine("PASS legacy unique exact matching is read-only and searches all history; duplicate/missing histories remain unknown.");

var unmatched = await Create("Unmatched");
await ClearRevision(unmatched);
await using (var db = new TodoGraphDbContext(options))
    await db.ProcessVersions.Where(item => item.ProcessId == unmatched.Process && item.Revision == 4).ExecuteDeleteAsync();
Check((await Get(unmatched)).DefinitionRevision is null, "No exact match invented a revision");
await using (var db = new TodoGraphDbContext(options))
{
    var version = await db.ProcessVersions.FirstAsync(item => item.ProcessId == unmatched.Process);
    version.SourceText = "invalid historical source";
    await db.SaveChangesAsync();
}
Check((await Get(unmatched)).DefinitionRevision is null, "Unreadable historical source crashed or invented a revision");

var refreshing = await Create("Refresh");
await Rename(refreshing.Process, 6);
await using (var scope = app.Services.CreateAsyncScope())
{
    var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var previous = (await runs.GetForProjectTaskAsync(refreshing.Task, default))!;
    previous.RequestStop(); previous.RecordStopResult(null);
    await runs.SaveAsync(refreshing.Task, previous, default);
    var target = (await handler.GetRefreshSnapshotAsync(refreshing.Project, refreshing.Task, previous.Id, default))!;
    Check(target.DefinitionRevision == 6, "Refresh target has no revision");
    // Equivalent content can acquire a new catalog revision while an assessment is running.
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    var process = (await definitions.GetByIdAsync(refreshing.Process, default))!;
    process.AdvanceDefinitionRevision();
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().SaveChangesAsync();
    var replacement = (await handler.RefreshAsync(refreshing.Project, refreshing.Task, previous.Id, previous.TaskLog.Count,
        target, target.Blocks[0].Stages[0].StageId, "Verified equivalent target", default))!;
    Check(replacement.DefinitionRevision == 7, "Refresh persisted stale assessment revision rather than current validated target");
}
Check((await Get(refreshing)).DefinitionRevision == 7, "Refreshed origin did not round-trip");

var switching = await Create("Switch");
var replacementProcess = Definition.Create("Replacement", "Replacement instructions");
replacementProcess.SetOpenCodeProfile("fixture/model", "Replacement prompt", null);
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(replacementProcess, default);
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var previous = (await runs.GetForProjectTaskAsync(switching.Task, default))!;
    previous.RequestStop(); previous.RecordStopResult(null);
    await runs.SaveAsync(switching.Task, previous, default);
    var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
    var target = (await handler.GetSwitchSnapshotAsync(switching.Project, switching.Task, previous.Id, replacementProcess.Id, default))!;
    var replacement = (await handler.SwitchAsync(switching.Project, switching.Task, previous.Id, target, default))!;
    Check(replacement.DefinitionRevision == 1 && replacement.ProcessId == replacementProcess.Id, "Switch did not capture selected process revision");
}

// Deleted origin uses the actual default identity/revision, not the old process's sequence.
var removed = await Create("Removed");
replacementProcess.MarkAsDefault();
await using (var db = new TodoGraphDbContext(options))
{
    await db.Processes.Where(item => item.Id == replacementProcess.Id).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsBuiltInDefault, true));
    await db.Processes.Where(item => item.Id == removed.Process).ExecuteDeleteAsync();
}
dto = await Get(removed);
Check(dto.DefinitionRevision == 4 && dto.RefreshTargetVersion?.ProcessId == replacementProcess.Id && dto.RefreshTargetVersion.DefinitionRevision == 1,
    "Deleted process did not identify default target's separate revision sequence");
await using (var db = new TodoGraphDbContext(options))
    await db.Processes.Where(item => item.Id == replacementProcess.Id).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsBuiltInDefault, false));
Check((await Get(removed)).RefreshTargetVersion is null, "Missing target was fabricated");

var zero = Definition.Create("Version zero", "Zero instructions");
zero.SetOpenCodeProfile("fixture/model", "Zero prompt", null);
Check(zero.CaptureSnapshot().DefinitionRevision == 0, "v0 treated as unknown");
Console.WriteLine("PASS actual refresh/switch capture target revision; equivalent-content assessment uses current revision; deleted/default/missing target identity; known v0.");
await app.StopAsync();
Console.WriteLine("PASS ProcessVersionTransitionSmoke. Fixture artifacts: " + root);

async Task<(Guid Project, Guid Task, Guid Process)> Create(string name)
{
    await using var scope = app.Services.CreateAsyncScope();
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    var process = Definition.Create(name, "First instructions");
    process.SetOpenCodeProfile("fixture/model", "Shared prompt", null);
    process.Blocks[0].UpdateStageTitle(process.Blocks[0].Stages[0].Id, "First stage");
    await definitions.AddAsync(process, default);
    process = (await definitions.GetByIdAsync(process.Id, default))!;
    for (var revision = 2; revision <= 4; revision++)
    {
        process.Rename(name + " v" + revision);
        await definitions.SaveChangesAsync(default);
        Check(process.DefinitionRevision == revision, "Fixture did not advance to revision " + revision);
    }
    var project = Project.Create(name, root);
    var task = project.CreateTask("Version test", []);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    var run = (await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().StartAsync(project.Id, task.Id, process.Id, default))!;
    Check(run.DefinitionRevision == 4, "New run did not capture source revision");
    return (project.Id, task.Id, process.Id);
}
async Task Rename(Guid id, int revision)
{
    await using var scope = app.Services.CreateAsyncScope();
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    var process = (await definitions.GetByIdAsync(id, default))!;
    for (var next = process.DefinitionRevision + 1; next <= revision; next++)
    {
        process.Rename("Revision " + next);
        await definitions.SaveChangesAsync(default);
        Check(process.DefinitionRevision == next, "Fixture did not advance to revision " + next);
    }
}
async Task ClearRevision((Guid Project, Guid Task, Guid Process) item)
{
    await using var db = new TodoGraphDbContext(options);
    await db.ProcessRuns.Where(row => row.ProjectTaskId == item.Task).ExecuteUpdateAsync(set => set.SetProperty(row => row.DefinitionRevision, (int?)null));
}
async Task<ProcessRunDto> Get((Guid Project, Guid Task, Guid Process) item) =>
    (await client.GetFromJsonAsync<ProcessRunDto>($"/api/projects/{item.Project}/tasks/{item.Task}/process-run"))!;
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
