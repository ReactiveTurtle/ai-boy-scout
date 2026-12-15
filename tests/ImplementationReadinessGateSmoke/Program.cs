using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web); json.Converters.Add(new JsonStringEnumConverter());
void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
var output = Path.GetFullPath(args.Length == 2 ? args[1] : Path.Combine("artifacts", "implementation-readiness", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
Check(args.Length == 0, "This test now runs only on its isolated fixture.");

var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "fixture.db"));
builder.Services.AddSingleton<ProcessRunCancellation>().AddSingleton<OpenCodeInboxState>().AddScoped<ProcessRunStopper>()
    .AddScoped<ProcessRunRefresher>().AddHostedService<ProcessRefreshWorker>().AddSingleton<IProcessRefreshClient, NoAssessor>();
using var wire = new StopOnlyTransport(); using var nativeHttp = new HttpClient(wire);
builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(nativeHttp, Options.Create(new OpenCodeServerOptions())));
await using var app = builder.Build(); app.MapProcessRunEndpoints();
var process = Definition.Create("Implementation boundary fixture", "Preserve all approvals and runtime guards"); process.SetOpenCodeProfile("fixture/model", "Preserve actual work; never launch", null);
foreach (var title in ReadinessPolicy.RuntimeTitles) process.AddBlock(title);
var basic = ProcessDefinition.From(process);
var fixtureDefinition = basic with { Blocks = basic.Blocks.Select((block, index) => block with { Stages = block.Stages.Select(stage => stage with
    { Title = index == 0 ? ReadinessPolicy.Title : ReadinessPolicy.RuntimeTitles[index - 1], CompletionCriteria = index == 0 ? ReadinessPolicy.OldCriterion : index == 3 ? ReadinessPolicy.OldPostReviewCriterion : "Actual authorized runtime required", Instructions = "Preserve existing work; no runtime approval. Stage " + index }).ToArray() }).ToArray() };
process.ApplyDefinition(fixtureDefinition);
var project = Project.Create("Readiness fixture", output); var task = project.CreateTask("Original approved scope", []); task.StartProcess(process); var original = task.CurrentProcessRun!;
var stageId = original.CurrentStageId; original.SetOpenCodeChat(original.CurrentStageExecutionId!.Value, "ses_original", "http://fixture/original");
task.CompleteCurrentProcessStage(new(null, null, "Prior plan question", "Existing work", null) { Decision = new(false, "Prior plan decision required", null), Artifacts = [new("OpenSpecContext.md", "# Exact original task binding") { DocumentType = ArtifactDocumentType.Supporting }] });
task.SubmitProcessUserResponse("Previously recorded actual user decision");
task.CompleteCurrentProcessStage(new(null, null, "Internal runtime result required", "Worktree ready; runtime not checked", null) { Decision = new(false, "Runtime evidence missing under the previous criterion", null) });
var originalLog = JsonSerializer.Serialize(original.TaskLog, json);
await using (var scope = app.Services.CreateAsyncScope())
{
    var services = scope.ServiceProvider; var db = services.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync();
    await services.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    await services.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await services.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, original, default);
    var corrected = ReadinessPolicy.Apply(fixtureDefinition);
    Check(ProcessTextCodec.Write(ReadinessPolicy.Apply(corrected)) == ProcessTextCodec.Write(corrected), "Policy replay changed the definition.");
    await services.GetRequiredService<ProcessCatalogHandler>().ApplyTextAsync(process.Id, process.DefinitionRevision,
        ProcessTextCodec.Write(corrected), "user", "Explicitly separate implementation/runtime gates", null, default);
}
await app.StartAsync(); using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
using (var response = await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{task.Id}/process-run/refresh", new { expectedRunId = original.Id, mode = ProcessRefreshMode.MatchingStage }, json))
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)); ProcessRun? replacement;
do
{
    await using var scope = app.Services.CreateAsyncScope(); replacement = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, deadline.Token);
    if (replacement!.Id != original.Id) break; await Task.Delay(50, deadline.Token);
} while (true);
Check(replacement.Status == ProcessRunStatus.Running && replacement.CurrentStageId == stageId &&
    replacement.CurrentStageSnapshot!.CompletionCriteria == ReadinessPolicy.Criterion && replacement.PendingUserResponse is null &&
    !replacement.TaskLog.Any(row => row.Kind == ProcessRunLogEntryKind.UserComment), "Matching refresh changed stage, forged a user answer or retained the old runtime wait.");
Check(replacement.Artifacts.Single().Content == original.Artifacts.Single().Content && replacement.Artifacts.Single().Id != original.Artifacts.Single().Id,
    "Refresh lost document contents or their new-run identity.");
await using (var scope = app.Services.CreateAsyncScope())
{
    var services = scope.ServiceProvider; var repository = services.GetRequiredService<IProcessRunRepository>();
    var historical = (await repository.ListSupersededAsync(task.Id, default)).Single();
    Check(historical.Status == ProcessRunStatus.Superseded && historical.CurrentStageSnapshot!.CompletionCriteria == ReadinessPolicy.OldCriterion &&
        JsonSerializer.Serialize(historical.TaskLog.Take(original.TaskLog.Count), json) == originalLog, "Original snapshot/user history/feedback wait was overwritten.");
}
Check(wire.Aborts == 1 && wire.OtherWrites == 0, "Refresh performed an unrelated native mutation or application action.");
await app.StopAsync();
Console.WriteLine("PASS: explicit policy change -> ordinary HTTP MatchingStage refresh from WaitingForUser -> same readiness stage Running; old snapshot/log/real user comments/documents retained, no fake response/AI assessment/application lifecycle.");
Console.WriteLine("Evidence: " + output);

sealed class StopOnlyTransport : HttpMessageHandler
{
    public int Aborts, OtherWrites;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        object result;
        if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/session") result = Array.Empty<object>();
        else if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/session/ses_original/abort") { Aborts++; result = true; }
        else { OtherWrites++; throw new Exception("Unexpected native/application operation: " + request.Method + " " + request.RequestUri); }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) });
    }
}
sealed class NoAssessor : IProcessRefreshClient
{
    public Task<SavedProcessRefreshInput?> ReadOriginalInputAsync(string sessionId, CancellationToken token) => throw new Exception("Matching refresh called AI.");
    public Task<ProcessRefreshDecision> EvaluateAsync(ProcessRefreshAssessment request, Func<OpenCodeChatReference, Task> sessionCreated,
        Func<string, Task> messageSelected, Func<ProcessRefreshProgressDto, Task> progressChanged, CancellationToken token) => throw new Exception("Matching refresh called AI.");
}
