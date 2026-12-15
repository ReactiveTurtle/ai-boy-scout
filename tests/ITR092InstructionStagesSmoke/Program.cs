using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Path.Combine(args[0], $"instruction-stages-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
var selectedDirectory = Directory.CreateDirectory(Path.Combine(root, "skill-selected-directory")).FullName;
try
{
    // Exercise the project skill's documented Git command independently of the universal host.
    var skillRepository = Directory.CreateDirectory(Path.Combine(root, "skill-command-repository")).FullName;
    var skillWorktree = Path.Combine(root, "skill-created-worktree");
    Check((await Git(skillRepository, "init", "-b", "feature/confirmed-parent")).ExitCode == 0, "Skill fixture Git init failed.");
    Check((await Git(skillRepository, "-c", "user.name=Skill smoke", "-c", "user.email=skill-smoke@example.invalid", "commit", "--allow-empty", "-m", "Fixture parent")).ExitCode == 0,
        "Skill fixture parent commit failed.");
    Check((await Git(skillRepository, "-c", "branch.autoSetupMerge=false", "-c", "core.longpaths=true", "worktree", "add", "-b", "task/SKILL-001", skillWorktree, "feature/confirmed-parent")).ExitCode == 0,
        "The skill's worktree command failed.");
    Check((await Git(skillWorktree, "branch", "--show-current")).Output.Trim() == "task/SKILL-001" &&
          (await Git(skillWorktree, "rev-parse", "HEAD")).Output.Trim() == (await Git(skillRepository, "rev-parse", "feature/confirmed-parent")).Output.Trim() &&
          (await Git(skillWorktree, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}")).ExitCode != 0,
        "The skill's command used the wrong branch/parent or assigned an upstream.");
    Check((await Git(skillRepository, "worktree", "remove", skillWorktree)).ExitCode == 0, "Skill fixture worktree cleanup failed.");
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    // Intentionally no Git manager, executor registry, or GitLab polling worker.
    var transport = new StageTransport(selectedDirectory);
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapProcessEndpoints();
    app.MapProcessRunEndpoints();
    app.MapProjectEndpoints();
    app.MapGet("/api/opencode/models", () => new[] { new { id = "test/model", providerId = "test", name = "Fixture model", variants = Array.Empty<string>() } });
    app.MapGet("/api/inbox", () => Array.Empty<object>());
    app.MapFallbackToFile("index.html");
    var project = Project.Create("Instruction smoke", root);
    Guid defaultId;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync();
        await BuiltInDefaultProcessSeeder.SeedAsync(db);
        var defaultProcess = await db.Processes.Include(item => item.Blocks).ThenInclude(item => item.Stages).SingleAsync();
        defaultId = defaultProcess.Id;
        Check(defaultProcess.Blocks[0].Stages.Count > 0 && defaultProcess.Blocks[0].Stages.All(stage => stage.Role == ProcessStageRole.Standard),
            "Template contains host-specific stage roles.");
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

    var handoff = Definition.Create("A process without Git", "handoff");
    handoff.SetOpenCodeProfile("test/model", "Follow the current instruction and available project skills.", null);
    var block = handoff.Blocks[0];
    block.UpdateStageTitle(block.Stages[0].Id, "Arbitrary preparation");
    // A formerly special role must no longer trigger a host action or require Git task metadata.
    block.AddStage("Same role is only old metadata", "ask", ProcessStageRole.WorktreeSetup);
    block.AddStage("Finish without changing the task", "finish", ProcessStageRole.GitLabReviewCommit);
    var taskId = await Seed(handoff);
    await RunUntil(taskId, ProcessRunStatus.WaitingForUser);
    var waiting = await Load(taskId);
    Check(waiting.Title is null && waiting.TaskNumber is null && waiting.ParentBranch is null,
        "Generic instruction execution invented required Git/task metadata.");
    var waitingRun = waiting.CurrentProcessRun!;
    Check(waitingRun.WorkingDirectory == selectedDirectory && waitingRun.StageExecutions.Count == 2 && waitingRun.CurrentStageExecution!.OpenCodeChat is not null,
        "A legacy Worktree role bypassed the LLM or the handoff was not persisted.");
    var snapshotHashes = waitingRun.Snapshot.StageSnapshots.Select(item => item.Hash).ToArray();
    var questionSession = waitingRun.CurrentStageExecution!.OpenCodeChat!.SessionId;
    Check(transport.SessionDirectories[questionSession] == selectedDirectory, "The next Stage was not created in the skill-selected directory.");
    Check(transport.Contexts.Any(context => context.Contains("Working directory for this Stage: " + selectedDirectory)), "The LLM did not receive its actual working directory.");
    Check(transport.Systems.All(system => system.Contains("project's available skills") && system.Contains("workingDirectory")), "Missing instruction/skill result contract.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var paths = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken.None);
        Check(paths.Contains(selectedDirectory), "The selected directory is invisible to Inbox discovery.");
    }
    var response = await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{taskId}/process-run/user-response", new { response = "Continue with the agreed plan" });
    Check(response.IsSuccessStatusCode, "HTTP user response failed.");
    // Recreate the worker and repository scope to exercise durable chat/directory recovery.
    await RunUntil(taskId, ProcessRunStatus.Completed);
    var completed = (await Load(taskId)).CurrentProcessRun!;
    Check(completed.StageExecutions.Count == 3 && completed.StageExecutions[1].OpenCodeChat!.SessionId == questionSession &&
          completed.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserComment) == 1 &&
          completed.Snapshot.StageSnapshots.Select(item => item.Hash).SequenceEqual(snapshotHashes),
        "Resume changed the immutable snapshot, replaced the Stage chat, or lost the human response.");
    Check(transport.Renames.All(rename => transport.SessionDirectories[rename.Session] == rename.Directory), "An earlier Stage chat was renamed in the wrong directory.");

    var loop = Definition.Create("Plain instruction repeat", "loop-review");
    loop.SetOpenCodeProfile("test/model", "Follow instructions; no implicit GitLab behavior.", null);
    var loopBlock = loop.Blocks[0];
    var repeatStage = loopBlock.AddStage("Review is just an instruction", "loop-commit", ProcessStageRole.GitLabReviewFix);
    loopBlock.SetBackwardLink(repeatStage.Id, loopBlock.Stages[0].Id, 2);
    var loopTask = await Seed(loop);
    await RunUntil(loopTask, ProcessRunStatus.Completed);
    var repeated = (await Load(loopTask)).CurrentProcessRun!;
    Check(repeated.StageExecutions.Count == 4 && repeated.BackwardLinkRepeatCounts[repeatStage.Id] == 1,
        "LLM repeatReason did not control the configured generic repeat.");

    foreach (var instruction in new[] { "relative-directory", "missing-directory", "question-with-directory" })
    {
        var invalid = Definition.Create("Reject invalid handoff", instruction);
        invalid.SetOpenCodeProfile("test/model", "Follow instructions.", null);
        var id = await Seed(invalid);
        await RunUntil(id, ProcessRunStatus.Blocked);
        var blocked = (await Load(id)).CurrentProcessRun!;
        Check(blocked.WorkingDirectory is null && blocked.Artifacts.Count == 0 && blocked.StageExecutions.Count == 1,
            "Invalid directory mutated the run or advanced to another Stage.");
    }

    var stoppingTask = await Seed(handoff);
    await RunUntil(stoppingTask, ProcessRunStatus.WaitingForUser);
    var stopping = (await Load(stoppingTask)).CurrentProcessRun!;
    var stopSession = stopping.CurrentStageExecution!.OpenCodeChat!.SessionId;
    var stoppedResponse = await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{stoppingTask}/process-run/stop", new { });
    Check(stoppedResponse.IsSuccessStatusCode && transport.Aborts.Any(item => item.Session == stopSession && item.Directory == selectedDirectory),
        "Stop did not abort the persisted chat in its selected directory.");

    // Edit the formerly fixed template over HTTP and run seeding again to check restart persistence.
    var defaultDto = (await caller.GetFromJsonAsync<ProcessDto>($"/api/processes/{defaultId}"))!;
    var defaultBlock = defaultDto.Blocks[0];
    var first = defaultBlock.Stages[0];
    var edit = await caller.PutAsJsonAsync($"/api/processes/{defaultId}/blocks/{defaultBlock.Id}/stages/{first.Id}",
        new { title = "Editable standard Stage", instructions = "Use only project skills selected by these instructions." });
    Check(edit.IsSuccessStatusCode, "The standard template is still protected from editing.");
    await using (var scope = app.Services.CreateAsyncScope())
        await BuiltInDefaultProcessSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>());
    var reread = (await caller.GetFromJsonAsync<ProcessDto>($"/api/processes/{defaultId}"))!;
    Check(reread.Blocks[0].Stages[0].Title == "Editable standard Stage" && reread.Blocks[0].Stages[0].Instructions.StartsWith("Use only"),
        "Startup overwrote the edited standard template.");

    // Reconstruct an actual persisted pre-instruction default run; upgrade only its editable definition.
    await using (var legacyServices = new ServiceCollection().AddLogging().AddTodoGraphApplication()
        .AddTodoGraphInfrastructure(Path.Combine(root, "legacy.db")).BuildServiceProvider())
    {
        Guid legacyTaskId;
        Guid legacyProjectId;
        string[] oldHashes;
        await using (var scope = legacyServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.Database.MigrateAsync();
            var legacy = Definition.Create("Preserve customized standard name", "Original first instruction");
            legacy.MarkAsDefault();
            legacy.SetOpenCodeProfile("test/model", "Preserve the custom common prompt", "high");
            var legacyBlock = legacy.Blocks[0];
            legacyBlock.AddStage("Preserve worktree title", "TodoGraph creates the worktree", ProcessStageRole.WorktreeSetup);
            var reviewStage = legacyBlock.AddStage("Preserve review title", "Old review instruction", ProcessStageRole.GitLabReviewFix);
            var commitStage = legacyBlock.AddStage("Preserve commit title", "Old commit instruction", ProcessStageRole.GitLabReviewCommit);
            legacyBlock.SetStageOpenCodeProfileOverride(commitStage.Id, "test/override", "low");
            var legacyProject = Project.Create("Old persisted project", root);
            var legacyTask = legacyProject.CreateTask("Original request", []);
            legacyTask.StartProcess(legacy);
            var initial = legacyTask.CurrentProcessRun!;
            oldHashes = initial.Snapshot.StageSnapshots.Select(item => item.Hash).ToArray();
            var legacyRun = ProcessRun.Rehydrate(initial.Id, initial.Snapshot, ProcessRunStatus.WaitingForGitLabReview,
                legacyBlock.Id, reviewStage.Id, null, null, null, new Dictionary<Guid, int>(), [], initial.StageExecutions, null);
            legacyTask.RestoreProcessRun(legacyRun);
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(legacy, CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(legacyProject, CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(legacyTask.Id, legacyRun, CancellationToken.None);
            legacyTaskId = legacyTask.Id;
            legacyProjectId = legacyProject.Id;
            await BuiltInDefaultProcessSeeder.SeedAsync(db);
            Check(legacy.Blocks[0].Stages.Count == 4 && legacy.Name == "Preserve customized standard name" &&
                  legacy.OpenCodePrompt == "Preserve the custom common prompt" && legacy.OpenCodeVariant == "high" &&
                  legacyBlock.Stages[1].Title == "Preserve worktree title" && legacyBlock.Stages.All(stage => stage.Role == ProcessStageRole.Standard) &&
                  commitStage.OpenCodeModelOverride == "test/override" && commitStage.BackwardLink?.TargetStageId == reviewStage.Id,
                "Legacy upgrade normalized the definition or lost its identities/profile/custom titles.");
        }
        await using (var scope = legacyServices.CreateAsyncScope())
        {
            var old = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(legacyTaskId, CancellationToken.None))!;
            Check(old.Status == ProcessRunStatus.WaitingForGitLabReview && old.Snapshot.StageSnapshots.Select(item => item.Hash).SequenceEqual(oldHashes),
                "The legacy run's immutable content hashes or saved wait became unreadable after upgrade.");
            var dto = (await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().GetAsync(legacyProjectId, legacyTaskId, CancellationToken.None))!;
            Check(dto.HasProcessChanges, "Legacy task does not expose explicit Process refresh after the definition upgrade.");
        }
    }

    if (args.Length > 1)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ITR092InstructionStagesSmoke/browser.cjs", args[1], app.Urls.Single(), defaultId.ToString(), first.Id.ToString(), project.Id.ToString(), taskId.ToString(), selectedDirectory })
            start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!;
        await browser.WaitForExitAsync();
        Check(browser.ExitCode == 0, "Browser editor/handoff check failed.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: skill Git command creates a temporary worktree from the confirmed slash-named parent without upstream; HTTP/SQLite/real worker executes instruction-only stages without a Git manager or role dispatch; conclusion-only completion, human wait/resume, durable directory handoff, chat directory ownership, Inbox discovery, stop, repeats, invalid handoffs, legacy snapshots and editable seed persistence verified.");

    async Task<Guid> Seed(Definition process)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        if (await definitions.GetByIdAsync(process.Id, CancellationToken.None) is null) await definitions.AddAsync(process, CancellationToken.None);
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var saved = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
        var task = saved.CreateTask("Write an ordinary research summary", []);
        task.StartProcess(process);
        await projects.SaveChangesAsync(CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
        return task.Id;
    }
    async Task<ProjectTask> Load(Guid id)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var saved = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!;
        var task = saved.Tasks.Single(item => item.Id == id);
        task.RestoreProcessRun((await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id, CancellationToken.None))!);
        return task;
    }
    async Task RunUntil(Guid id, ProcessRunStatus status)
    {
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
            app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while ((await Load(id)).CurrentProcessRun!.Status != status)
            {
                var state = (await Load(id)).CurrentProcessRun!;
                if (status != ProcessRunStatus.Blocked) Check(state.Status != ProcessRunStatus.Blocked, $"Unexpected blocked Stage: {state.Error}");
                await Task.Delay(30, timeout.Token);
            }
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
    Directory.Delete(root, recursive: true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

static async Task<(int ExitCode, string Output)> Git(string directory, params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, await output + await error);
}

sealed class StageTransport(string selectedDirectory) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly ConcurrentDictionary<string, string> instructions = new();
    private readonly ConcurrentDictionary<string, int> prompts = new();
    public ConcurrentDictionary<string, string> SessionDirectories { get; } = new();
    public List<string> Contexts { get; } = [];
    public List<string> Systems { get; } = [];
    public List<(string Session, string Directory)> Renames { get; } = [];
    public List<(string Session, string Directory)> Aborts { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        var directory = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)["directory"].ToString();
        if (request.Method == HttpMethod.Get && path == "/session") return Json(Array.Empty<object>());
        if (request.Method == HttpMethod.Post && path == "/session")
        {
            var id = "ses_" + Guid.NewGuid().ToString("N");
            SessionDirectories[id] = directory;
            messages[id] = [];
            return Json(new { id, directory });
        }
        var session = path.Split('/')[2];
        if (path.EndsWith("/abort")) { Aborts.Add((session, directory)); return Json(true); }
        if (request.Method == HttpMethod.Patch) { Renames.Add((session, directory)); return Json(new { }); }
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) return Json(messages[session]);
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            var text = payload.GetProperty("parts")[0].GetProperty("text").GetString()!;
            messages[session].Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (!path.EndsWith("/prompt_async")) Contexts.Add(text);
            else
            {
                Systems.Add(payload.GetProperty("system").GetString()!);
                var instruction = instructions.GetOrAdd(session, text);
                var count = prompts.AddOrUpdate(session, 1, (_, value) => value + 1);
                var asking = instruction == "ask" && count == 1 || instruction == "question-with-directory";
                var result = new
                {
                    title = (string?)null, description = (string?)null, userPrompt = asking ? "Confirm the proposed plan?" : null,
                    conclusion = "Completed instruction: " + instruction,
                    repeatReason = instruction == "loop-commit" && instructions.Count(item => item.Value == "loop-commit") == 1 ? "Inspect the next item" : null,
                    taskNumber = (string?)null, parentBranch = (string?)null,
                    workingDirectory = instruction switch
                    {
                        "handoff" or "question-with-directory" => selectedDirectory,
                        "relative-directory" => "relative/path",
                        "missing-directory" => Path.Combine(selectedDirectory, "does-not-exist"),
                        _ => null,
                    },
                };
                messages[session].Add(new { info = new { id = "answer_" + count, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected OpenCode call: {request.Method} {uri}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
