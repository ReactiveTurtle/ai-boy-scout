using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using GitWorkspaces;
using Inbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using SessionManagement;
using TodoGraph.Api;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;
using ProcessDefinition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var output = Path.GetFullPath(Path.Combine("artifacts", "workspace-process", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var repository = Path.Combine(output, "repository"); Directory.CreateDirectory(repository);
await Git(repository, "init", "--initial-branch=main"); await Git(repository, "config", "user.name", "Workspace fixture"); await Git(repository, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(repository, "file.txt"), "base\n"); await Git(repository, "add", "."); await Git(repository, "commit", "-m", "base");
var directory = Path.Combine(output, "worktree"); await Git(repository, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", "feature/workspace", directory, "main");
await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "working\n");
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = budget.Token;
var database = Path.Combine(output, "test.db"); var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
var errors = new ErrorLogCapture(); builder.Logging.AddProvider(errors);
await MigrationChecks.RunAsync(output, token);
builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
builder.Services.RemoveAll<IHostedService>();
builder.Services.AddSingleton<ModuleContracts.Inbox.IInboxChoiceRequests, ChoiceFixture>();
var fake = DispatchProxy.Create<IOpenCodeSessionClient, WorkspaceWire>(); ((WorkspaceWire)(object)fake).Directory = directory;
builder.Services.AddSingleton(fake);
PluginCatalog? plugins = null;
if (args.Contains("--browser"))
{
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var packageSource = Path.GetFullPath("artifacts/plugins-development/development-chat");
    var pluginsRoot = Path.Combine(output, "plugins");
    foreach (var file in Directory.EnumerateFiles(packageSource, "*", SearchOption.AllDirectories))
    {
        var destination = Path.Combine(pluginsRoot, "development-chat", Path.GetRelativePath(packageSource, file));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
    }
    plugins = PluginCatalog.Discover(builder.Services, pluginsRoot, logger.CreateLogger("Plugins"));
    builder.Services.RemoveAll<IHostedService>();
}
builder.Services.AddHostedService<OpenCodeProcessRunWorker>();
await using var app = builder.Build(); app.MapTodoGraphModule(); plugins?.Map(app);
var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) }); app.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html"));
await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token); await app.Services.InitializeInboxModuleAsync(token);
Guid projectId, processId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token); Check(!db.Database.HasPendingModelChanges(), "EF drift");
    var project = Project.Create("Worktree owns process", repository); projectId = project.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    var definition = ProcessDefinition.Create("Workspace fixture helper", "Ask the human one concrete question, then summarize the actual answer. Do not change Git.");
    definition.SetOpenCodeProfile("fixture/workspace", "Use the provided worktree context. Do not create tasks.", null); processId = definition.Id;
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, token);
}
await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web); json.Converters.Add(new JsonStringEnumConverter());
var path = $"/api/projects/{projectId}/git/workspace"; var query = "?directory=" + Uri.EscapeDataString(directory);
var before = await Read(); Check(before.Context is null && before.Run is null, "Opening does not create context/task/process");
var start = new StartWorkspaceProcess(Guid.NewGuid(), directory, processId);
var receipt = await Post<WorkspaceCommandReceipt>(path + "/process", start);
Check((await Post<WorkspaceCommandReceipt>(path + "/process", start)) == receipt, "Start replay");
var wait = await Until(view => view.Run?.Status == ProcessRunStatus.WaitingForUser);
Check(wait.Context?.Description == "" && wait.Run?.WorkspaceId == receipt.WorkspaceId && wait.Run.ProjectTaskId == Guid.Empty, "Optional description; workspace owner, no TaskId");
var processPath = $"/api/projects/{projectId}/workspaces/{receipt.WorkspaceId}/process-run";
using (var stale = await http.PostAsJsonAsync(processPath + "/user-response", new { response = "not addressed" }, token)) Check(stale.StatusCode == HttpStatusCode.Conflict, "No anonymous retargeted answer");
await Reply(wait);
await Until(view => view.Run?.Status == ProcessRunStatus.Completed);
var description = new SaveWorkspaceDescription(Guid.NewGuid(), directory, 0, "Необязательное описание работы без задачи");
await Post<WorkspaceCommandReceipt>(path + "/description", description);
var second = await Post<WorkspaceCommandReceipt>(path + "/process", start with { RequestId = Guid.NewGuid() });
wait = await Until(view => view.Run is { Status: ProcessRunStatus.WaitingForUser } current && current.Id == second.RunId);
await Post<object>(processPath + "/stop?expectedRunId=" + second.RunId, new { });
var stopped = await Until(view => view.Run?.Status == ProcessRunStatus.Stopped);
var stopSequence = stopped.Run!.TaskLog.Last().Sequence;
await Post<object>(processPath + "/resume", new { expectedRunId = second.RunId, expectedStopLogSequence = stopSequence });
wait = await Until(view => view.Run?.Status == ProcessRunStatus.WaitingForUser);
await Reply(wait); await Until(view => view.Run?.Status == ProcessRunStatus.Completed);
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(!(await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!.Tasks.Any(), "No fabricated ProjectTask");
    var rows = await db.ProcessRuns.AsNoTracking().ToArrayAsync(token);
    Check(rows.Length == 2 && rows.All(x => x.ProjectTaskId is null && x.WorkspaceId == receipt.WorkspaceId), "True nullable legacy ownership in storage");
    Check((await db.RepositoryWorkspaces.SingleAsync(token)).Description == description.Description, "Changing/resuming helper preserves context");
}
if (args.Contains("--browser"))
{
    var browser = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var arg in new[] { "tests/WorkspaceProcessSmoke/browser.mjs", app.Urls.Single(), projectId.ToString(), directory, processId.ToString(), output }) browser.ArgumentList.Add(arg);
    using var child = System.Diagnostics.Process.Start(browser)!; await child.WaitForExitAsync(token); Check(child.ExitCode == 0, "Workspace visible Chrome");
}
await app.Services.GetServices<IHostedService>().OfType<OpenCodeProcessRunWorker>().Single().StopAsync(token);
await InteractionChecks.RunAsync(app.Services, http, projectId, receipt.WorkspaceId, token);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, projectId, receipt.WorkspaceId, noTasks = true, calls = ((WorkspaceWire)(object)fake).Calls }), token);
Check((await Git(directory, "status", "--porcelain=v1")) == "M file.txt", "Process leaves Git/index/files unchanged");
Check(await File.ReadAllTextAsync(Path.Combine(directory, "file.txt"), token) == "working\n" && await Git(directory, "show", ":file.txt") == "base", "Worktree file and index preserved");
await app.StopAsync(token); Check(errors.Messages.IsEmpty, "Positive runtime logged errors: " + string.Join("\n", errors.Messages));
Console.WriteLine("PASS workspace-owned process: real Git/SQLite/production services/shared worker/HTTP, empty description, exact replay, addressed wait, stop/resume/restart, zero ProjectTasks, unchanged Git, zero error logs. Evidence: " + output);

async Task<WorkspaceView> Read() => (await http.GetFromJsonAsync<WorkspaceView>(path + query, json, token))!;
async Task<WorkspaceView> Until(Func<WorkspaceView, bool> predicate)
{ for (var i = 0; i < 200; i++) { var view = await Read(); if (predicate(view)) return view; if (view.Run?.Status == ProcessRunStatus.Blocked) throw new Exception(view.Run.Error); await Task.Delay(100, token); } throw new Exception("Workspace did not settle"); }
async Task<T> Post<T>(string url, object request)
{ using var response = await http.PostAsJsonAsync(url, request, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, url + ": " + response.StatusCode + " " + text); return JsonSerializer.Deserialize<T>(text, json)!; }
async Task Reply(WorkspaceView view) => await Post<object>(processPath + "/user-response", new { response = "Продолжить проверку", expectedRunId = view.Run!.Id, executionId = view.Run.CurrentStageExecutionId, interactionId = view.Run.PendingInteractionId });
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task<string> Git(string root, params string[] args)
{ var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in args) start.ArgumentList.Add(arg); using var process = System.Diagnostics.Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(await stderr); return (await stdout).Trim(); }

public class WorkspaceWire : DispatchProxy
{
    public string Directory = ""; public int Calls; private int chats;
    private readonly HashSet<string> answered = [];
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        args ??= [];
        switch (targetMethod!.Name)
        {
            case "ListAvailableModelsAsync": return Task.FromResult<IReadOnlyList<OpenCodeModelOption>>([new("fixture/workspace", "Workspace", "fixture", [])]);
            case "ListPendingInboxItemsAsync": return Task.FromResult<IReadOnlyList<OpenCodeInboxItem>>([]);
            case "CreateStageExecutionSessionAsync":
                if ((string)args[0]! != Directory) throw new Exception("Native chat created outside worktree");
                return Task.FromResult(OpenCodeChatReference.Create("ses_workspace_fixture_" + ++chats, "http://127.0.0.1/chat/fixture"));
            case "AddTaskLogContextAsync":
                var input = (OpenCodeStageInput)args[3]!;
                if (input.WorkspaceId is null || input.ProjectTaskId != Guid.Empty || input.WorkingDirectory != Directory) throw new Exception("Fake task or wrong workspace context");
                if (input.TaskLog.Any(x => x.Kind == ProcessRunLogEntryKind.UserComment && x.Text == "Продолжить проверку")) answered.Add((string)args[0]!);
                return Task.FromResult(true);
            case "PromptStageAsync":
                Calls++;
                if (!((string)args[6]!).Contains("WORKTREE-FIRST HOST CONTRACT", StringComparison.Ordinal)) throw new Exception("Missing pre-work workspace instructions");
                if (!((string)args[6]!).Contains("Stage lifecycle automation is host-owned", StringComparison.Ordinal)) throw new Exception("Workspace process is missing lifecycle restrictions before work");
                var access = (string)args[6]!;
                if (!access.Contains("/worktree/application?directory=", StringComparison.Ordinal) || !access.Contains("expectedBindingRevision=the returned INTEGER", StringComparison.Ordinal) ||
                    !access.Contains("expectedInstanceId=the exact freshly read instanceId", StringComparison.Ordinal) || !access.Contains("do not automatically replay POST", StringComparison.Ordinal) ||
                     !access.Contains("does not require a ProjectTask", StringComparison.Ordinal) || !access.Contains("Do not answer, reject, defer or cancel a human AInbox request", StringComparison.Ordinal)) throw new Exception("Actual initial/continuation workspace agent is missing bounded application instructions before work");
                foreach (var required in new[] { "status.independentComponents=true", "/components/start", "/components/stop", "/components/operations/{operationId}", "persist one UUID operationId BEFORE", "404 is not proof of non-execution", "Stop-all, NOT component cleanup", "A stale Stop must not target its replacement", "/recovery/preview", "never send agree on the human's behalf", "preserving history without callback replay", "/components/actions/run", "/components/actions/{operationId}", "/components/actions/cancel", "expectedContract=the offered contract", "Action-specific recovery is not supported yet", "Metadata and an authorized Start are NOT authorization for another action", "decision=confirm-stopped", "Only after an explicit human confirmation", "not evidence that external effects were verified" })
                    if (!access.Contains(required, StringComparison.Ordinal)) throw new Exception("Actual workspace prompt is missing independent component rule before initial/continued/restored work: " + required);
                return Task.FromResult(answered.Contains((string)args[0]!)
                    ? new ProcessStageResult(null, null, null, "Фактический ответ получен. Git не изменялся.", null) { Artifacts = [new("Результат worktree", "# Результат\n\nОтвет человека сохранён без создания задачи.") { DocumentType = ArtifactDocumentType.Requirements }] }
                    : new ProcessStageResult(null, null, "Можно продолжить проверку?", "Нужен конкретный ответ человека, не техническое ожидание.", null));
            case "IsSessionWaitingAsync": case "IsStageWorkCompletedAsync": case "HasStageResultRequestAsync": return Task.FromResult(false);
            case "TryReadCompletedStageResultAsync": return Task.FromResult<ProcessStageResult?>(null);
            case "UpdateSessionTitleAsync": case "AbortSessionAsync": case "AbortReviewSessionsAsync": return Task.CompletedTask;
            default: throw new NotSupportedException("Unexpected workspace wire call: " + targetMethod.Name);
        }
    }
}

public sealed class ErrorLogCapture : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);
    public void Dispose() { }
    private sealed class Capture(ErrorLogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Error;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { if (IsEnabled(level)) owner.Messages.Enqueue(category + ": " + formatter(state, exception) + " " + exception); }
    }
}
