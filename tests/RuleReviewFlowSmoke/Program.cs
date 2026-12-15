using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Projects.Commands;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "rule-review-flow", Guid.NewGuid().ToString("N"))).FullName;
var code = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
string Git(params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = code, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in args) start.ArgumentList.Add(arg);
    using var process = System.Diagnostics.Process.Start(start)!; var output = process.StandardOutput.ReadToEnd(); var error = process.StandardError.ReadToEnd(); process.WaitForExit();
    if (process.ExitCode != 0) throw new Exception(output + error);
    return output;
}
Git("init", "-b", "main"); Git("config", "user.name", "Fixture"); Git("config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(code, "AGENTS.md"), "Rule A. Rule B."); await File.WriteAllTextAsync(Path.Combine(code, "code.cs"), "base");
Git("add", "."); Git("commit", "-m", "Fixture base"); Git("switch", "--no-track", "-c", "task");
Check(string.IsNullOrWhiteSpace(Git("for-each-ref", "--format=%(upstream)", "refs/heads/task")), "Fixture branch must not have upstream/tracking.");
await File.WriteAllTextAsync(Path.Combine(code, "code.cs"), "changed");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") }); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
var chats = new Chats(); var agent = new Checker();
builder.Services.AddScoped<RuleReviewService>().AddSingleton<IChatSessions>(chats).AddSingleton<IRuleReviewAgent>(agent).AddSingleton<RuleReviewRunner>();
builder.Services.AddScoped<RuleCollectionService>();
await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles(); app.MapRuleReviewEndpoints();
app.MapRuleCollectionEndpoints();
app.MapGet("/api/processes", (ProcessCatalogHandler handler, CancellationToken token) => handler.ListAsync(token));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run", (Guid projectId, Guid taskId, ProcessRunHandler handler, CancellationToken token) => handler.GetAsync(projectId, taskId, token));
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (int?)null });
app.MapFallbackToFile("index.html");
Guid projectId, processId, workId, entryId, releaseId, oldTask;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "Model snapshot mismatch.");
    var process = TodoGraph.Domain.Processes.Process.Create("Rule review fixture", "Develop");
    process.SetOpenCodeProfile("fixture/checker", "Fixture stage", null); processId = process.Id;
    workId = process.Blocks[0].Stages[0].Id;
    entryId = process.Blocks[0].AddStage("Review", "Accept exact current result").Id;
    releaseId = process.Blocks[0].AddStage("Release", "Finish only after checks").Id;
    process.Blocks[0].ConfigureStageBehavior(entryId, "Review accepted", new ProcessStageWorkflow(
        [new("accept", "Accept reviewed result", releaseId, true), new("fix", "Revise implementation", workId, false)], [], [], false));
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    var project = Project.Create("Правила — изолированный проект с длинным русским названием", code); projectId = project.Id;
    oldTask = project.CreateTask("Existing task must not be enrolled", []).Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
}
await app.StartAsync(); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
var json = RuleReviewJson.Options;
var prefix = $"/api/projects/{projectId}/rule-review";
var sources = (await http.PostAsJsonAsync(prefix + "/sources", new PreviewRuleSources(["AGENTS.md"], null), json)).EnsureSuccessStatusCode();
var previews = (await sources.Content.ReadFromJsonAsync<RuleSource[]>(json))!;
var rules = new[] { new ProjectReviewRule("A", "Check rule A", "AGENTS.md", "Rule A.", RuleVerificationKind.Source), new ProjectReviewRule("B", "Check rule B", "AGENTS.md", "Rule B.", RuleVerificationKind.Source) };
var approved = await http.PostAsJsonAsync(prefix + "/rule-sets", new ApproveProjectRules(0, rules, previews.Select(x => new ExpectedRuleSource(x.Path, x.Sha256)).ToArray(), false, null), json);
approved.EnsureSuccessStatusCode(); var set = (await approved.Content.ReadFromJsonAsync<ProjectRuleSetView>(json))!;
(await http.PutAsJsonAsync(prefix + "/policy", new SetProjectReviewPolicy(0, true, set.Id, processId, entryId, "fixture/checker", null, ["."]), json)).EnsureSuccessStatusCode();
Check(!(await http.GetFromJsonAsync<TaskRuleReviewView>($"/api/projects/{projectId}/tasks/{oldTask}/rule-review", json))!.Required, "R22: Existing task was enrolled.");
Guid taskId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var created = await scope.ServiceProvider.GetRequiredService<CreateProjectTaskCommandHandler>().Handle(new(projectId, "Review these changes", []), default);
    taskId = created!.Id;
    var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>(); await handler.StartAsync(projectId, taskId, processId, default);
    await handler.SubmitStageResultAsync(projectId, taskId, new(null, null, null, "Implementation complete", null, null, "main"), default);
}
string TaskPath() => $"/api/projects/{projectId}/tasks/{taskId}/rule-review";
async Task<TaskRuleReviewView> View() => (await http.GetFromJsonAsync<TaskRuleReviewView>(TaskPath(), json))!;
async Task Submit(bool expected)
{
    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default);
        var result = new ProcessStageResult(null, null, null, "Claim of completion", null) { Decision = run!.CurrentStageId == entryId ? new(true, "Claim of accepted review", "accept") : null };
        await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, taskId, result, default);
        Check(expected, "R02/R16: incomplete review advanced.");
    }
    catch (RuleReviewPendingException) when (!expected) { }
}
await Submit(false);
(await http.PostAsync(TaskPath() + "/refresh", null)).EnsureSuccessStatusCode();
var view = await View(); Check(view.Required && view.Generations.Count == 1 && view.Generations[0].Attempts.Count == 2 && view.Gate?.Allowed == false, "R01: Full durable plan missing: " + RuleReviewJson.Write(view));
if (args.Contains("--browser")) await Browser.RunAsync(app, projectId, taskId, root, "pending");
var runner = app.Services.GetRequiredService<RuleReviewRunner>();
await runner.ProcessAsync(view.Generations[0].Attempts[0].Id, default);
await Submit(false);
await runner.ProcessAsync(view.Generations[0].Attempts[1].Id, default);
Check((await View()).Gate!.Allowed, "R20: Full check results did not open gate.");
Check(chats.Created == 2 && agent.Calls == 2, "Separate checks did not get separate sessions.");
await Submit(true);
await File.AppendAllTextAsync(Path.Combine(code, "code.cs"), " altered after review");
await Submit(false); // Final sequential completion must also check fresh inputs, not only protected target IDs.
(await http.PostAsync(TaskPath() + "/refresh", null)).EnsureSuccessStatusCode();
view = await View(); Check(view.Generations.Count == 2 && view.CurrentGenerationId != view.Generations[1].Id, "R11: No new generation after edit.");
agent.Outcome = RuleCheckOutcome.NotApplicable;
foreach (var attempt in view.Generations[0].Attempts) await runner.ProcessAsync(attempt.Id, default);
view = await View(); Check(!view.Gate!.Allowed && view.Gate.Blockers.All(x => x.Code == "UnconfirmedApplicability"), "R07: AI applicability claim bypassed confirmation.");
if (args.Contains("--browser")) await Browser.RunAsync(app, projectId, taskId, root, "decisions");
else foreach (var report in view.Generations[0].Reports)
{
    var current = (await View()).Generations[0];
    (await http.PostAsJsonAsync(TaskPath() + $"/generations/{current.Id}/decisions", new RuleReviewDecisionRequest(current.Revision,
        new(report.RuleId, null, RuleReviewDecisionKind.NotApplicableConfirmed, "Fixture human: exact scope checked.")), json)).EnsureSuccessStatusCode();
}
Check((await View()).Gate!.Allowed, "Confirmed applicability did not open gate.");
await Submit(true);
await using (var scope = app.Services.CreateAsyncScope())
    Check((await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!.Status == ProcessRunStatus.Completed, "Final completion failed.");
using (var wrong = await http.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/rule-review")) Check(wrong.StatusCode == HttpStatusCode.NotFound, "Project ownership bypass.");
await MoreFlowChecks.RunAsync(app.Services, http, projectId, processId, entryId, workId, set.Id, code, agent, chats);
await ExplicitBoundaryChecks.RunAsync(app.Services, http, code, agent);
if (args.Contains("--boundaries-browser"))
{
    Guid uiTaskId;
    await using (var uiScope = app.Services.CreateAsyncScope())
    {
        uiTaskId = (await uiScope.ServiceProvider.GetRequiredService<CreateProjectTaskCommandHandler>().Handle(new(projectId, "Browser boundary settings", []), default))!.Id;
        var handler = uiScope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
        await handler.StartAsync(projectId, uiTaskId, processId, default);
        await handler.SubmitStageResultAsync(projectId, uiTaskId, new(null, null, null, "Browser fixture ready", null, null, "main"), default);
    }
    var browserStart = new ProcessStartInfo("node") { UseShellExecute = false };
    browserStart.ArgumentList.Add("tests/RuleReviewFlowSmoke/explicit-boundaries.cjs");
    foreach (var value in new[] { app.Urls.Single(), projectId.ToString(), processId.ToString(), entryId.ToString(), releaseId.ToString(), uiTaskId.ToString(), root })
        browserStart.ArgumentList.Add(value);
    var ui = args.FirstOrDefault(arg => arg.StartsWith("http://", StringComparison.Ordinal));
    if (ui is not null) browserStart.ArgumentList.Add(ui);
    using var browser = System.Diagnostics.Process.Start(browserStart)!;
    await browser.WaitForExitAsync(); Check(browser.ExitCode == 0, "Explicit boundary Chrome regression failed.");
}
await app.StopAsync();
Console.WriteLine("PASS: production HTTP approval/policy; new-only enrollment; exact plan; handler and terminal gates; per-rule chats; stale inputs/new generation; explicit applicability decisions; ownership. Evidence: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class Chats : IChatSessions
{
    public int Created; public bool ThrowAfterCreate; public readonly Dictionary<Guid, ChatInfo> Items = [];
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) {
        Created++; var chat = new ChatInfo(Guid.NewGuid(), request.Title, request.Directory); Items.Add(chat.ChatId, chat);
        if (ThrowAfterCreate) throw new HttpRequestException("Fixture: chat registered but creation acknowledgement lost.");
        return Task.FromResult(chat);
    }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult(Items.GetValueOrDefault(id));
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => Task.FromResult<ChatMessages?>(null);
}
sealed class Checker : IRuleReviewAgent
{
    public int Calls; public RuleCheckOutcome Outcome = RuleCheckOutcome.NoViolation;
    public TaskCompletionSource? Hold; public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<RuleCheckReport> CheckAsync(Guid chat, Guid attempt, ProjectReviewRule rule, ReviewInputSnapshot input, ProcessDto profile, Func<CancellationToken, Task> demand, CancellationToken token)
    {
        Calls++; await demand(token);
        if (Hold is { } hold) { Started.TrySetResult(); await hold.Task.WaitAsync(token); }
        var file = input.Files.First(x => x.Path == "after/code.cs");
        var outcome = Outcome == RuleCheckOutcome.Violation && rule.Id != "A" ? RuleCheckOutcome.NoViolation : Outcome;
        var location = new RuleReviewEvidence(file.Path, 0, file.Content.Length);
        return new(rule.Id, attempt, outcome, "Fixture read assigned rule and pinned code.", [location],
            outcome == RuleCheckOutcome.Violation ? [new(Guid.NewGuid(), "Fixture invariant violation requiring a real decision.", location)] : []);
    }
}
