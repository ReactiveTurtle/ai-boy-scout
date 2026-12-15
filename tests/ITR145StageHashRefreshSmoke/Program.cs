using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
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

var root = Path.Combine(args[0], $"stage-hash-refresh-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var selectedStages = new Dictionary<Guid, Guid>();
    var assessor = new SelectionAssessor(selectedStages);
    builder.Services.AddSingleton<IProcessRefreshClient>(assessor);
    builder.Services.AddScoped<ProcessRunRefresher>();
    builder.Services.AddHostedService<ProcessRefreshWorker>();
    using var openCodeHttp = new HttpClient(new StopTransport());
    builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions())));
    await using var app = builder.Build();
    app.MapProcessRunEndpoints();
    var project = Project.Create("Stage hash refresh", root);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

    await CheckStageSelection("unchanged current Stage", definition => definition with { Name = "Renamed process" },
        definition => (definition.Blocks[0].Id, definition.Blocks[0].Stages[1].Id), false);
    await CheckStageSelection("matching hash with new ID and block", definition =>
    {
        var stages = definition.Blocks[0].Stages;
        return definition with { Blocks = [
            new(definition.Blocks[0].Id, [stages[0], stages[1] with { Instructions = "Changed old Stage" }]),
            new(Guid.NewGuid(), [stages[0] with { Id = Guid.NewGuid() }, stages[1] with { Id = Guid.NewGuid() }])
        ] };
    }, definition => (definition.Blocks[1].Id, definition.Blocks[1].Stages[1].Id), false);
    await CheckStageSelection("same ID with changed hash", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[0], definition.Blocks[0].Stages[1] with { Instructions = "Changed current Stage" }])
    ] }, CurrentStage, false);
    await CheckStageSelection("removed current Stage", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[0]])
    ] }, FirstStage, false);
    await CheckStageSelection("changed effective model", definition => definition with { Model = "openai/new-model" }, CurrentStage, false);
    await CheckStageSelection("changed base prompt", definition => definition with { Prompt = "New base prompt" }, CurrentStage, false);
    await CheckStageSelection("duplicate hash prefers same ID", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid() }, .. definition.Blocks[0].Stages])
    ] }, definition => (definition.Blocks[0].Id, definition.Blocks[0].Stages[2].Id), false);
    await CheckStageSelection("duplicate hash without same ID uses process order", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[0], definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid() },
            definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid() }])
    ] }, definition => (definition.Blocks[0].Id, definition.Blocks[0].Stages[1].Id), false);
    await CheckStageSelection("description wins over title and same ID", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[0], definition.Blocks[0].Stages[1] with { Instructions = "Changed instructions" }]),
        new(Guid.NewGuid(), [definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid(), Title = "Renamed matching description" }])
    ] }, definition => (definition.Blocks[1].Id, definition.Blocks[1].Stages[0].Id), false);
    await CheckStageSelection("title match with new ID and block", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[0]]),
        new(Guid.NewGuid(), [definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid(), Instructions = "New instructions" }])
    ] }, definition => (definition.Blocks[1].Id, definition.Blocks[1].Stages[0].Id), false);
    await CheckStageSelection("duplicate title prefers same ID", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid(), Instructions = "Other instructions" },
            definition.Blocks[0].Stages[0], definition.Blocks[0].Stages[1] with { Instructions = "Changed instructions" }])
    ] }, definition => (definition.Blocks[0].Id, definition.Blocks[0].Stages[2].Id), false);
    await CheckStageSelection("duplicate title uses process order", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[0],
            definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid(), Instructions = "First changed instructions" },
            definition.Blocks[0].Stages[1] with { Id = Guid.NewGuid(), Instructions = "Second changed instructions" }])
    ] }, CurrentStage, false);
    await CheckStageSelection("no description or title match", definition => definition with { Blocks = [
        new(definition.Blocks[0].Id, [definition.Blocks[0].Stages[0],
            definition.Blocks[0].Stages[1] with { Title = "Different title", Instructions = "Different instructions" }])
    ] }, FirstStage, false);
    await CheckStageSelection("completed run restarts last matching Stage", definition => definition with { Name = "Updated completed process" }, CurrentStage, true);
    await CheckStageSelection("explicit AI ignores a matching Stage", definition => definition with { Name = "Force AI selection" }, FirstStage, false, usesAi: true);

    await CheckRemovedDefinition("removed definition without default", false, false, false);
    await CheckRemovedDefinition("removed 26-Stage definition with matching hash", true, true, false);
    await CheckRemovedDefinition("removed definition without matching hash", true, false, false);
    await CheckRemovedDefinition("removed completed definition", true, true, true);
    await CheckStageSelection("existing definition takes priority over default", definition => definition with { Name = "Own updated definition" },
        definition => (definition.Blocks[0].Id, definition.Blocks[0].Stages[1].Id), false);

    await CheckBacktracking("nearest previous description", 1, true, false);
    await CheckBacktracking("nearest previous title beats earlier description", 1, false, false);
    await CheckBacktracking("rollback across blocks", 0, true, false);
    await CheckBacktracking("current title beats previous description", 2, false, false);
    await CheckBacktracking("no matches leave the run unchanged", -1, false, false);
    await CheckBacktracking("do not search future old Stages", -1, false, true);
    await app.StopAsync();
    Console.WriteLine("PASS: 26 HTTP/SQLite refresh scenarios: current/previous description/title matching, explicit AI, no-match immutability, durable modes, preserved history and stale guards.");

    async Task CheckRemovedDefinition(string scenario, bool hasDefault, bool matchingHash, bool completed)
    {
        Guid taskId;
        Guid originalRunId;
        Guid? targetProcessId;
        ProcessDefinition? target = null;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
            var currentDefault = (await definitions.ListAsync(CancellationToken.None)).SingleOrDefault(process => process.IsBuiltInDefault);
            if (hasDefault && currentDefault is null)
            {
                currentDefault = TodoGraph.Domain.Processes.Process.Create("Current default", "First instructions");
                currentDefault.MarkAsDefault();
                currentDefault.SetOpenCodeProfile("openai/test-model", "Shared prompt", null);
                currentDefault.Blocks[0].UpdateStageTitle(currentDefault.Blocks[0].Stages[0].Id, "First Stage");
                currentDefault.Blocks[0].AddStage("Current Stage", "Current instructions");
                for (var index = 2; index < 31; index++)
                    currentDefault.Blocks[0].AddStage($"Stage {index + 1}", $"Instructions {index + 1}");
                await definitions.AddAsync(currentDefault, CancellationToken.None);
            }
            target = currentDefault is null ? null : ProcessDefinition.From(currentDefault);
            targetProcessId = currentDefault?.Id;

            // Only the immutable snapshot survives; the original Process is absent from the catalog.
            var removed = TodoGraph.Domain.Processes.Process.Create("Removed process", "First instructions");
            removed.SetOpenCodeProfile(matchingHash ? "openai/test-model" : "openai/old-model", "Shared prompt", null);
            removed.Blocks[0].UpdateStageTitle(removed.Blocks[0].Stages[0].Id, "First Stage");
            removed.Blocks[0].AddStage(matchingHash ? "Current Stage" : "Old current Stage", matchingHash ? "Current instructions" : "Old current instructions");
            for (var index = 2; index < 26; index++)
                removed.Blocks[0].AddStage($"Old Stage {index + 1}", $"Old instructions {index + 1}");
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var savedProject = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
            var task = savedProject.CreateTask(scenario, []);
            task.StartProcess(removed);
            task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "First completed", null));
            if (completed)
            {
                for (var index = 1; index < 26; index++)
                    task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, $"Stage {index + 1} completed", null));
            }
            else task.CurrentProcessRun!.BlockCurrentStage("Blocked old Stage");
            task.CurrentProcessRun!.AddGitLabReviewCommentArtifact("discussion", "note", 42, "Saved artifact", DateTimeOffset.UtcNow);
            taskId = task.Id;
            originalRunId = task.CurrentProcessRun.Id;
            await projects.SaveChangesAsync(CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, task.CurrentProcessRun, CancellationToken.None);
        }

        var endpoint = $"/api/projects/{project.Id}/tasks/{taskId}/process-run";
        if (target is not null) selectedStages[taskId] = target.Blocks[0].Stages[matchingHash ? 1 : 0].Id;
        var before = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
        Check(before.Stages.Count == 26 && before.HasProcessChanges == hasDefault, $"{scenario}: incorrect update availability.");
        using var response = await RefreshAndWait(endpoint, originalRunId);
        var after = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
        var history = (await caller.GetFromJsonAsync<ProcessRunDto[]>($"{endpoint}/history"))!;
        if (!hasDefault)
        {
            Check(response.StatusCode == HttpStatusCode.NotFound && after.Id == originalRunId && after.Status == before.Status && history.Length == 0,
                $"{scenario}: refresh changed the run without a default.");
        }
        else
        {
            Check(response.IsSuccessStatusCode, $"{scenario}: refresh failed: {await response.Content.ReadAsStringAsync()}");
            Check(!assessor.Assessed.Contains(taskId), $"{scenario}: ordinary refresh called AI.");
            var expectedStage = target!.Blocks[0].Stages[matchingHash ? 1 : 0];
            Check(after.Id != originalRunId && after.ProcessId == targetProcessId && after.Stages.Count == 31 && !after.HasProcessChanges &&
                  after.Status == ProcessRunStatus.Running && after.CurrentStageId == expectedStage.Id && after.StageExecutions.Count == 1 &&
                   after.StageExecutions[0].StageId == expectedStage.Id && after.TaskLog.Single().Kind == "ProcessRefreshed" && after.Artifacts.Single().Content == "Saved artifact",
                $"{scenario}: wrong replacement Process or Stage.");
            Check(history.Length == 1 && history[0].Id == originalRunId && history[0].Status == ProcessRunStatus.Superseded &&
                  history[0].ProcessId == before.ProcessId && history[0].Stages.Count == 26 && history[0].StageExecutions.Count == before.StageExecutions.Count &&
                  history[0].TaskLog.Any(entry => entry.Text == "First completed") && history[0].Artifacts.Single().Content == "Saved artifact",
                $"{scenario}: previous run history was not preserved.");
            using var stale = await caller.PostAsJsonAsync($"{endpoint}/refresh", new { expectedRunId = originalRunId });
            using var unchanged = await caller.PostAsJsonAsync($"{endpoint}/refresh", new { expectedRunId = after.Id });
            Check(stale.StatusCode == HttpStatusCode.Conflict && unchanged.StatusCode == HttpStatusCode.Conflict,
                $"{scenario}: stale or unchanged refresh was accepted.");
        }
        Console.WriteLine($"PASS: {scenario}");
    }

    async Task CheckStageSelection(string scenario, Func<ProcessDefinition, ProcessDefinition> update,
        Func<ProcessDefinition, (Guid BlockId, Guid StageId)> expected, bool completed, bool usesAi = false)
    {
        Guid taskId;
        Guid originalRunId;
        ProcessDefinition updated;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var projectRepository = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var savedProject = (await projectRepository.GetByIdAsync(project.Id, CancellationToken.None))!;
            var process = TodoGraph.Domain.Processes.Process.Create(scenario, "First instructions");
            process.SetOpenCodeProfile("openai/test-model", "Shared prompt", null);
            process.Blocks[0].UpdateStageTitle(process.Blocks[0].Stages[0].Id, "First Stage");
            process.Blocks[0].AddStage("Current Stage", "Current instructions");
            var task = savedProject.CreateTask(scenario, []);
            task.StartProcess(process);
            task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "First completed", null)
            {
                Artifacts = [new("Saved.md", "# Reusable work")], WorkingDirectory = root,
            });
            task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, completed ? null : "Waiting question", "Current conclusion", null));
            taskId = task.Id;
            originalRunId = task.CurrentProcessRun!.Id;
            var processRepository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
            await processRepository.AddAsync(process, CancellationToken.None);
            await projectRepository.SaveChangesAsync(CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, task.CurrentProcessRun, CancellationToken.None);
            updated = update(ProcessDefinition.From(process));
            process.ApplyDefinition(updated);
            await processRepository.SaveChangesAsync(CancellationToken.None);
        }

        var endpoint = $"/api/projects/{project.Id}/tasks/{taskId}/process-run";
        selectedStages[taskId] = expected(updated).StageId;
        using var response = await RefreshAndWait(endpoint, originalRunId, usesAi ? ProcessRefreshMode.Ai : ProcessRefreshMode.MatchingStage);
        Check(response.IsSuccessStatusCode, $"{scenario}: refresh failed: {await response.Content.ReadAsStringAsync()}");
        var refreshed = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
        Check(refreshed.Refresh?.Mode == (usesAi ? ProcessRefreshMode.Ai : ProcessRefreshMode.MatchingStage), $"{scenario}: selected mode was not persisted.");
        Check(assessor.Assessed.Contains(taskId) == usesAi, $"{scenario}: wrong AI assessment usage.");
        Check(usesAi || refreshed.Refresh is { SessionId: null, ChatUrl: null }, $"{scenario}: automatic refresh created an assessment chat.");
        Check(usesAi || refreshed.TaskLog.Single().Text.Contains("без ИИ"), $"{scenario}: automatic selection reason was not recorded.");
        Check(refreshed.Artifacts.Any(artifact => artifact.Content == "# Reusable work"), $"{scenario}: saved document was not imported.");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var stored = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
            Check(stored.DirectoryForExecution(stored.CurrentStageExecutionId!.Value, "unused") == Path.GetFullPath(root), $"{scenario}: working directory was not retained.");
            var assessment = await scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>().GetAssessmentAsync(refreshed.Refresh!.Id, default);
            Check(usesAi || assessment.InputJson is null && assessment.MessageId is null, $"{scenario}: fast path serialized an AI assessment.");
        }
        var target = expected(updated);
        Check(refreshed.Id != originalRunId && refreshed.Status == ProcessRunStatus.Running && !refreshed.HasProcessChanges &&
              refreshed.CurrentBlockId == target.BlockId && refreshed.CurrentStageId == target.StageId &&
              refreshed.StageExecutions.Count == 1 && refreshed.StageExecutions[0].StageId == target.StageId &&
              refreshed.StageExecutions[0].BlockId == target.BlockId && refreshed.StageExecutions[0].Sequence == 1 &&
               refreshed.StageExecutions[0].ChatUrl is null && refreshed.TaskLog.Single().Kind == "ProcessRefreshed",
            $"{scenario}: refresh selected the wrong Stage or did not create exactly one fresh execution.");
        var history = (await caller.GetFromJsonAsync<ProcessRunDto[]>($"{endpoint}/history"))!;
        Check(history.Length == 1 && history[0].Id == originalRunId && history[0].Status == ProcessRunStatus.Superseded &&
              history[0].StageExecutions.Count == 2 && history[0].TaskLog.Any(entry => entry.Text == "First completed"),
            $"{scenario}: previous execution history was not preserved.");
        using var stale = await caller.PostAsJsonAsync($"{endpoint}/refresh", new { expectedRunId = originalRunId });
        Check(stale.StatusCode == HttpStatusCode.Conflict, $"{scenario}: stale refresh was accepted.");
        Console.WriteLine($"PASS: {scenario}");
    }

    async Task CheckBacktracking(string scenario, int matchingIndex, bool description, bool futureOnly)
    {
        Guid taskId;
        Guid runId;
        Guid expectedStageId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var saved = (await projects.GetByIdAsync(project.Id, default))!;
            var process = TodoGraph.Domain.Processes.Process.Create(scenario, "Old instructions 0");
            process.SetOpenCodeProfile("test/model", "Shared prompt", null);
            process.Blocks[0].UpdateStageTitle(process.Blocks[0].Stages[0].Id, "Old title 0");
            process.Blocks[0].AddStage("Old title 1", "Old instructions 1");
            process.Blocks[0].AddStage("Old title 2", "Old instructions 2");
            process.Blocks[0].AddStage("Old title 3", "Old instructions 3");
            var initial = ProcessDefinition.From(process);
            process.ApplyDefinition(initial with { Blocks = [
                new(initial.Blocks[0].Id, [initial.Blocks[0].Stages[0]]),
                new(Guid.NewGuid(), initial.Blocks[0].Stages.Skip(1).Select(stage => stage with { Id = Guid.NewGuid() }).ToArray())
            ] });
            var original = ProcessDefinition.From(process);
            var task = saved.CreateTask(scenario, []);
            task.StartProcess(process);
            task.CompleteCurrentProcessStage(new(null, null, null, "First done", null));
            task.CompleteCurrentProcessStage(new(null, null, null, "Second done", null));
            task.CompleteCurrentProcessStage(new(null, null, "Keep this question", "Current third Stage", null));
            taskId = task.Id;
            runId = task.CurrentProcessRun!.Id;
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
            await projects.SaveChangesAsync(default);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, task.CurrentProcessRun, default);
            var allOldStages = original.Blocks.SelectMany(block => block.Stages).ToArray();
            var updatedStages = allOldStages.Select((stage, index) => stage with { Id = Guid.NewGuid(),
                Title = $"New title {index}", Instructions = $"New instructions {index}" }).ToArray();
            // A farther match must not win over the nearest candidate, even by the stronger criterion.
            if (matchingIndex >= 0)
            {
                updatedStages[0] = updatedStages[0] with { Instructions = allOldStages[0].Instructions };
                updatedStages[matchingIndex] = description
                    ? updatedStages[matchingIndex] with { Instructions = allOldStages[matchingIndex].Instructions }
                    : updatedStages[matchingIndex] with { Title = allOldStages[matchingIndex].Title };
            }
            if (futureOnly) updatedStages[3] = updatedStages[3] with { Instructions = allOldStages[3].Instructions, Title = allOldStages[3].Title };
            expectedStageId = matchingIndex < 0 ? Guid.Empty : updatedStages[matchingIndex].Id;
            process.ApplyDefinition(original with { Blocks = [new(Guid.NewGuid(), updatedStages)] });
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().SaveChangesAsync(default);
        }
        var endpoint = $"/api/projects/{project.Id}/tasks/{taskId}/process-run";
        var before = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
        using var response = await RefreshAndWait(endpoint, runId);
        var after = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
        Check(!assessor.Assessed.Contains(taskId), $"{scenario}: ordinary refresh called AI.");
        if (matchingIndex < 0)
        {
            Check(response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync()).Contains("Обновить с ИИ"), $"{scenario}: missing actionable no-match error.");
            Check(System.Text.Json.JsonSerializer.Serialize(before) == System.Text.Json.JsonSerializer.Serialize(after), $"{scenario}: no-match request changed the run or created an operation.");
            Check((await caller.GetFromJsonAsync<ProcessRunDto[]>($"{endpoint}/history"))!.Length == 0, $"{scenario}: no-match request replaced the run.");
        }
        else
        {
            Check(response.IsSuccessStatusCode && after.CurrentStageId == expectedStageId && after.StageExecutions.Count == 1 &&
                after.TaskLog.Single().Text.Contains($"Откат назад по этапам: {2 - matchingIndex}"), $"{scenario}: wrong rollback Stage/reason.");
            var history = (await caller.GetFromJsonAsync<ProcessRunDto[]>($"{endpoint}/history"))!;
            Check(history.Single().Id == runId && history[0].StageExecutions.Count == 3, $"{scenario}: historical executions were lost.");
            await using var scope = app.Services.CreateAsyncScope();
            var events = await scope.ServiceProvider.GetRequiredService<ITaskTimelineReader>().ReadContextAsync(taskId, default);
            Check(events.Events.Single(item => item.Kind == "ProcessRefresh").Refresh?.Mode == ProcessRefreshMode.MatchingStage, $"{scenario}: chronology lost the selected mode.");
        }
        Console.WriteLine($"PASS: {scenario}");
    }

    async Task<HttpResponseMessage> RefreshAndWait(string endpoint, Guid runId, ProcessRefreshMode mode = ProcessRefreshMode.MatchingStage)
    {
        var response = await caller.PostAsJsonAsync($"{endpoint}/refresh", new { expectedRunId = runId, mode });
        if (!response.IsSuccessStatusCode) return response;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        ProcessRunDto run;
        do
        {
            await Task.Delay(30, timeout.Token);
            run = (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint, timeout.Token))!;
        } while (run.Refresh?.IsActive == true);
        Check(run.Refresh?.Status == "Completed", run.Refresh?.Error ?? "Refresh did not complete.");
        return response;
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

static (Guid BlockId, Guid StageId) FirstStage(ProcessDefinition definition) => (definition.Blocks[0].Id, definition.Blocks[0].Stages[0].Id);
static (Guid BlockId, Guid StageId) CurrentStage(ProcessDefinition definition) => (definition.Blocks[0].Id, definition.Blocks[0].Stages[1].Id);
static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class StopTransport : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/session")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<object>()) });
        throw new InvalidOperationException($"Unexpected OpenCode request: {request.Method} {request.RequestUri}");
    }
}

sealed class SelectionAssessor(Dictionary<Guid, Guid> stages) : IProcessRefreshClient
{
    public HashSet<Guid> Assessed { get; } = [];
    public Task<SavedProcessRefreshInput?> ReadOriginalInputAsync(string sessionId, CancellationToken token) => Task.FromResult<SavedProcessRefreshInput?>(null);
    public async Task<ProcessRefreshDecision> EvaluateAsync(ProcessRefreshAssessment request, Func<OpenCodeChatReference, Task> sessionCreated,
        Func<string, Task> messageSelected, Func<ProcessRefreshProgressDto, Task> progressChanged, CancellationToken token)
    {
        Assessed.Add(request.TaskId);
        await sessionCreated(OpenCodeChatReference.Create("ses_fixture", "http://localhost:4096/session/ses_fixture"));
        await messageSelected("msg_fixture_" + request.OperationId);
        return new(stages[request.TaskId], "Fixture work", "Fixture remaining work", "Scripted AI selection", "ses_fixture");
    }
}
