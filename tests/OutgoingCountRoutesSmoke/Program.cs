using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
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
    using var live = new HttpClient { BaseAddress = new Uri(args.FirstOrDefault(arg => arg.StartsWith("http://")) ?? "http://127.0.0.1:5207") };
    var processes = (await live.GetFromJsonAsync<ProcessDto[]>("/api/processes", json))!;
    var selected = processes.First(process => process.Blocks.Any(block => block.Stages.Count > 1));
    var before = (await live.GetFromJsonAsync<ProcessDto>($"/api/processes/{selected.Id}", json))!;
    var definition = ProcessTextCodec.Read(before.SourceText); var block = definition.Blocks.First(block => block.Stages.Count > 1);
    var candidate = definition with { Blocks = definition.Blocks.Select(item => item.Id == block.Id ? item with
        { Stages = item.Stages.Select((stage, i) => i == 0 ? stage with { BackwardLink = null, Workflow = Workflow([Route("next", item.Stages[1].Id)]) } : stage).ToArray() } : item).ToArray() };
    var source = ProcessTextCodec.Write(candidate);
    using (var valid = await live.PostAsJsonAsync($"/api/processes/{before.Id}/source/validate", new ValidateProcessTextRequest(before.DefinitionRevision, source), json))
        Check(valid.StatusCode == HttpStatusCode.NoContent, "Installed API does not validate a single unnamed/unconditional route: " + await valid.Content.ReadAsStringAsync());
    var invalidSource = source.Replace("\"routing\":\"OutgoingCount\"", "\"requiresApproval\":false,\"routing\":\"OutgoingCount\"", StringComparison.Ordinal);
    using (var invalid = await live.PostAsJsonAsync($"/api/processes/{before.Id}/source/validate", new ValidateProcessTextRequest(before.DefinitionRevision, invalidSource), json))
        Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Installed API accepted mixed legacy fields.");
    Check((await live.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}", json))!.SourceText == before.SourceText, "Read-only live validation changed working data.");
    Console.WriteLine("PASS installed API: GET current source + read-only validate 204 for OutgoingCount and 400 for mixed flags; source unchanged, no save/start/LLM/AInbox calls.");
    return;
}
var output = Directory.CreateDirectory(Path.GetFullPath("artifacts/outgoing-count-routes/" + Guid.NewGuid().ToString("N"))).FullName;
ContractChecks.Run(output);
if (args.Contains("--domain")) return;
await WorkerChecks.RunAsync(output);
var fixture = new ChoiceFixture(); string baseUrl = "";
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "http.db"));
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddSingleton<IInboxChoiceRequests>(_ => new AInboxChoiceRequests(() => new HttpClient { BaseAddress = new Uri(baseUrl) }));
await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles(); app.MapProcessEndpoints(); app.MapManualRouteEndpoints(); fixture.Map(app);
app.MapGet("/api/opencode/models", () => Array.Empty<object>());
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
app.MapFallbackToFile("index.html");
Guid projectId, processId, firstId, secondId, thirdId, oldTaskId; string oldSnapshot, oldSecond;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(); Check(!db.Database.HasPendingModelChanges(), "Model drift.");
    var definition = Definition.Create("Связи по числу выходов", "Выполнить работу первого этапа");
    definition.SetOpenCodeProfile("fixture/model", "Use evidence, not implicit permissions", null); processId = definition.Id;
    var block = definition.Blocks[0]; firstId = block.Stages[0].Id;
    secondId = block.AddStage("Выбор дальнейшей работы", "Оценить фактический результат").Id;
    thirdId = block.AddStage("Соседний прежний этап", "Завершить последовательную работу").Id;
    block.ConfigureStageBehavior(firstId, "Old completion gate", new([new("next", "Old success", secondId, true)], [], [], false));
    var conditional = new ProcessStageWorkflow([new StageTransition("next", "Old named conditional route", thirdId) { Condition = "Old condition must still be assessed", RequiresApproval = false }], [], [], null, StageRouting.Conditions);
    block.ConfigureStageBehavior(secondId, null, conditional); oldSecond = conditional.ToJson();
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    var project = Project.Create("Isolated count-based fixture", output); projectId = project.Id;
    var task = project.CreateTask("Historical execution", []); task.StartProcess(definition); oldTaskId = task.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
    oldSnapshot = JsonSerializer.Serialize(task.CurrentProcessRun!.Snapshot, json);
}
await app.StartAsync(); baseUrl = app.Urls.Single();
try
{
    using var http = new HttpClient { BaseAddress = new Uri(baseUrl) }; var path = $"/api/processes/{processId}";
    async Task<ProcessDto> Get() => (await http.GetFromJsonAsync<ProcessDto>(path, json))!;
    async Task<ProcessRun> Load(Guid taskId)
    {
        await using var scope = app.Services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
    }
    async Task Submit(Guid taskId, ProcessStageResult result)
    {
        await using var scope = app.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, taskId, result, default);
    }
    async Task<Guid> Start(Guid id)
    {
        await using var scope = app.Services.CreateAsyncScope(); var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var project = (await projects.GetByIdAsync(projectId, default))!; var task = project.CreateTask("New count-based run " + Guid.NewGuid().ToString("N")[..6], []);
        await projects.SaveChangesAsync(default); await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().StartAsync(projectId, task.Id, id, default); return task.Id;
    }
    ProcessDefinition Replace(ProcessDefinition definition, Guid stageId, ProcessStageWorkflow workflow) => definition with
        { Blocks = definition.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage.Id == stageId ? stage with { Workflow = workflow } : stage).ToArray() }).ToArray() };
    async Task<ProcessDto> Save(ProcessDto before, ProcessDefinition definition)
    {
        var source = ProcessTextCodec.Write(definition);
        using (var validation = await http.PostAsJsonAsync(path + "/source/validate", new ValidateProcessTextRequest(before.DefinitionRevision, source), json)) validation.EnsureSuccessStatusCode();
        Check((await Get()).SourceText == before.SourceText, "Read-only validate mutated definition.");
        using var response = await http.PutAsJsonAsync(path + "/source", new ApplyProcessTextRequest(before.DefinitionRevision, source, "Explicit per-stage opt-in"), json);
        response.EnsureSuccessStatusCode(); var after = await Get(); Check(after.DefinitionRevision == before.DefinitionRevision + 1, "Expected one source revision."); return after;
    }
    var original = await Get(); var single = Workflow([Route("next", secondId)]);
    var firstConverted = await Save(original, Replace(ProcessTextCodec.Read(original.SourceText), firstId, single));
    Check(firstConverted.Blocks[0].Stages[0].Workflow!.ToJson() == single.ToJson() && firstConverted.Blocks[0].Stages[1].Workflow!.ToJson() == oldSecond,
        "Per-stage opt-in changed an unselected conditional stage.");
    Check(JsonSerializer.Serialize((await Load(oldTaskId)).Snapshot, json) == oldSnapshot, "Existing execution snapshot changed.");
    using (var stale = await http.PutAsJsonAsync(path + "/source", new ApplyProcessTextRequest(original.DefinitionRevision, original.SourceText, "Stale overwrite"), json))
        Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale revision overwrote the opt-in.");
    var beforeInvalidVersions = (await http.GetFromJsonAsync<JsonElement[]>(path + "/versions", json))!.Length;
    async Task Invalid(ProcessDto before, ProcessStageWorkflow current, Action<JsonObject> mutate)
    {
        var node = JsonNode.Parse(current.ToJson())!.AsObject(); mutate(node);
        var invalidSource = before.SourceText.Replace(current.ToJson(), node.ToJsonString(json), StringComparison.Ordinal);
        Check(invalidSource != before.SourceText, "Invalid source fixture did not change.");
        using var response = await http.PutAsJsonAsync(path + "/source", new ApplyProcessTextRequest(before.DefinitionRevision, invalidSource, "Invalid route draft"), json);
        Check(response.StatusCode == HttpStatusCode.BadRequest, "Invalid route was saved: " + await response.Content.ReadAsStringAsync());
        Check((await Get()).SourceText == before.SourceText, "Invalid source partially changed definition.");
    }
    await Invalid(firstConverted, single, node => node["transitions"]![0]!["condition"] = "Unwanted single condition");
    await Invalid(firstConverted, single, node => node["transitions"]!.AsArray().Add(new JsonObject { ["id"] = "other", ["targetStageId"] = null, ["condition"] = "Other evidence", ["requiresApproval"] = false }));
    Check((await http.GetFromJsonAsync<JsonElement[]>(path + "/versions", json))!.Length == beforeInvalidVersions, "Invalid edits added versions.");
    var branches = Workflow([Route("continue", thirdId, "Результат готов к следующему этапу"), Route("revisit", firstId, "Нужна конкретная дополнительная работа")]);
    var after = await Save(firstConverted, Replace(ProcessTextCodec.Read(firstConverted.SourceText), secondId, branches));
    await Invalid(after, branches, node => node["transitions"]![0]!.AsObject().Remove("condition"));
    await Invalid(after, branches, node => node["transitions"]!.AsArray().RemoveAt(1));
    Check(after.Blocks[0].Stages[2].Workflow is null && JsonSerializer.Serialize((await Load(oldTaskId)).Snapshot, json) == oldSnapshot, "Neighbor or old run changed.");
    var taskId = await Start(processId); await Submit(taskId, Result("next"));
    Check((await Load(taskId)).CurrentStageId == secondId, "HTTP-persisted single route did not advance.");
    await Submit(taskId, Result("continue")); Check((await Load(taskId)).CurrentStageId == thirdId, "HTTP-persisted condition did not advance.");
    await Submit(taskId, new(null, null, null, "Legacy sequential neighbor completed", null)); Check((await Load(taskId)).Status == ProcessRunStatus.Completed, "Mixed process did not finish.");
    await Submit(oldTaskId, Result("next", true));
    Check((await Load(oldTaskId)).CurrentStageSnapshot!.Workflow!.Routing == StageRouting.Conditions && (await Load(oldTaskId)).CurrentStageSnapshot!.Workflow!.Transitions.Single().Condition is not null,
        "Historical single conditional route became unconditional.");

    Guid manualId;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var definition = Definition.Create("Manual unnamed route", "Save actual work"); definition.SetOpenCodeProfile("fixture/model", "Base", null); manualId = definition.Id;
        definition.Blocks[0].ConfigureStageBehavior(definition.Blocks[0].Stages[0].Id, null, Workflow([Route("finish", approval: true)],
            [new("approve-finish", "Approve this edition", true) { ApprovalTransitionId = "finish" }], StageRouteSelection.Manual));
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    }
    var manualTask = await Start(manualId); await Submit(manualTask, Result(null));
    await using (var scope = app.Services.CreateAsyncScope()) await ActivatorUtilities.CreateInstance<AInboxRouteBridge>(scope.ServiceProvider).SynchronizeAsync(default);
    var published = fixture.Drafts.Single().Value; Check(published.Options.Single().Label == "Вариант 1" && published.Options.Single().Description == "Безусловный переход", "Unnamed route broke AInbox choice payload.");
    var manualRun = await Load(manualTask);
    var choose = new ManualRouteEndpoints.ChooseRoute(manualRun.Id, manualRun.CurrentStageExecutionId!.Value, manualRun.PendingInteractionId!.Value,
        "finish", "approve-finish", new Dictionary<string, string>(), []);
    using (var rejected = await http.PostAsJsonAsync($"/api/projects/{projectId}/tasks/{manualTask}/process-run/route-choice", choose with { ActionId = null }))
        Check(!rejected.IsSuccessStatusCode, "Single manual direction bypassed route approval.");
    using (var selected = await http.PostAsJsonAsync($"/api/projects/{projectId}/tasks/{manualTask}/process-run/route-choice", choose)) selected.EnsureSuccessStatusCode();
    Check((await Load(manualTask)).Status == ProcessRunStatus.Completed && fixture.Requests.Single().Value.Status == "applied", "Addressed unnamed choice did not persist completion.");
    await File.WriteAllTextAsync(Path.Combine(output, "http-source.md"), (await Get()).SourceText);
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/OutgoingCountRoutesSmoke/browser.cjs", baseUrl, processId.ToString(), firstId.ToString(), secondId.ToString(), output,
            args.FirstOrDefault(arg => arg.StartsWith("http://")) ?? baseUrl }) start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(); Check(browser.ExitCode == 0, "Chrome compatibility failed.");
    }
    Console.WriteLine("PASS HTTP/SQLite: atomic per-stage opt-in, single and branching execution, first-condition-required-on-second, rejected edits retain source/versions, stale revision, immutable historical runs; real AInbox HTTP adapter with isolated owner fixture and exact manual approval.");
    Console.WriteLine("Evidence: " + output);
}
finally { await app.StopAsync(); }
