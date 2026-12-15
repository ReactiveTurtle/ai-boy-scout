using System.Diagnostics;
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
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var output = Directory.CreateDirectory(Path.GetFullPath("artifacts/process-prompt-editor/" + Guid.NewGuid().ToString("N"))).FullName;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "editor.db"));
await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles(); app.MapProcessEndpoints();
app.MapGet("/api/opencode/models", () => Array.Empty<object>());
app.MapGet("/api/projects", () => Array.Empty<object>());
app.MapFallbackToFile("index.html");
var fixture = new List<object>(); var histories = new Dictionary<Guid, string>();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
    var project = Project.Create("Isolated editor history", output);
    foreach (var kind in new[] { "count", "legacy", "conditions", "conditionalSingle" })
    {
        var process = Definition.Create("Редактор — " + kind, "MAIN_ORIGINAL"); process.SetOpenCodeProfile("fixture/model", "Existing permissions remain", null);
        var block = process.Blocks[0]; var source = block.Stages[0]; var target = block.AddStage("Целевой этап с длинной русской подписью", "TARGET_ORIGINAL");
        var neighbor = block.AddStage("Непреобразованный сосед", "NEIGHBOR_ORIGINAL");
        StageInputField[] fields = [new("evidence", "Свидетельство", StageInputKind.Text, false)];
        StageUserAction[] actions = [new("comment", "Передать замечание", false), new("approve", "Особое адресное одобрение", true) { ApprovalTransitionId = kind == "legacy" ? null : "next" }];
        if (kind == "legacy")
            block.ConfigureStageBehavior(source.Id, "OLD_GATE", new([
                new("next", "Старый успех", target.Id, true), new("repair", "Старая доработка", neighbor.Id, false)], fields, actions, true));
        else
        {
            var single = kind is "count" or "conditionalSingle";
            StageTransition[] routes = [new("next", kind == "count" ? null : "Прежнее название", target.Id)
                { Condition = kind == "count" ? null : "OLD_CONDITION", RequiresApproval = true }];
            if (!single) routes = [..routes, new("repair", "Другая старая связь", neighbor.Id) { Condition = "OLD_REPAIR_CONDITION", RequiresApproval = false }];
            block.ConfigureStageBehavior(source.Id, null, new(routes, fields, actions, null,
                kind == "count" ? StageRouting.OutgoingCount : StageRouting.Conditions, StageRouteSelection.Manual));
        }
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        var task = project.CreateTask("Historical " + kind, []); task.StartProcess(process);
        histories[task.Id] = JsonSerializer.Serialize(task.CurrentProcessRun!.Snapshot);
        fixture.Add(new { kind, processId = process.Id, sourceId = source.Id, targetId = target.Id, neighborId = neighbor.Id });
    }
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    foreach (var task in project.Tasks) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
}
await app.StartAsync();
try
{
    var fixturePath = Path.Combine(output, "fixture.json"); await File.WriteAllTextAsync(fixturePath, JsonSerializer.Serialize(fixture));
    var command = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var arg in new[] { "tests/ProcessPromptEditorSmoke/browser.cjs", app.Urls.Single(), fixturePath, output, args.FirstOrDefault(arg => arg.StartsWith("http://")) ?? app.Urls.Single() }) command.ArgumentList.Add(arg);
    using var child = System.Diagnostics.Process.Start(command)!; await child.WaitForExitAsync();
    if (child.ExitCode != 0) throw new Exception("Visible Chrome editor scenario failed.");
    await using var scope = app.Services.CreateAsyncScope();
    foreach (var (taskId, snapshot) in histories)
    {
        var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
        if (JsonSerializer.Serialize(run.Snapshot) != snapshot) throw new Exception("Visual editor rewrote a historical run.");
    }
    Console.WriteLine("PASS editor source HTTP/SQLite and immutable historical executions; no LLM/AInbox requests or working-data migration.");
    Console.WriteLine("Evidence: " + output);
}
finally { await app.StopAsync(); }
