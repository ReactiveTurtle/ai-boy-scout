using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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

var root = Directory.CreateDirectory(Path.Combine(args[0], $"result-request-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "request.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new ResultTransport(root);
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 1 }));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles(); app.UseStaticFiles();
    app.MapProjectEndpoints(); app.MapProcessEndpoints(); app.MapProcessRunEndpoints(); app.MapInboxEndpoints(); app.MapProcessInboxEndpoints();
    app.MapGet("/api/opencode/models", async (IOpenCodeSessionClient client, CancellationToken token) => await client.ListAvailableModelsAsync(token));
    app.MapPost("/test/complete", () => { transport.HoldBrowser = false; return new { ok = true }; });
    app.MapPost("/test/reconnect", () => { transport.BrowserOffline = false; return new { ok = true }; });
    app.MapFallbackToFile("index.html");
    var definition = Definition.Create("Missing final output fixture", "Existing work; do not repeat");
    definition.SetOpenCodeProfile("test/model", "Return the actual result", null);
    var approvalDefinition = Definition.Create("Approval remains required", "Do not infer approval from recovery");
    approvalDefinition.SetOpenCodeProfile("test/model", "Return a decision", null);
    approvalDefinition.Blocks[0].ConfigureStageBehavior(approvalDefinition.Blocks[0].Stages[0].Id, "Actual human approval is recorded",
        new ProcessStageWorkflow([new("finish", "Finish", null, true)], [], [new("approve", "Approve", true)], true));
    var modelDefinition = Definition.Create("Model replacement fixture", "Continue the original failed Stage using the selected model");
    modelDefinition.SetOpenCodeProfile("test/model", "Preserve actual human decisions", "high");
    modelDefinition.Blocks[0].ConfigureStageBehavior(modelDefinition.Blocks[0].Stages[0].Id, "Actual evidence satisfies the Stage", null);
    modelDefinition.Blocks[0].AddStage("Following Stage", "Ask for review after replacement completes");
    const string russianMarkdown = "# Проверка кириллицы\nТариф \"Семейный\"; путь C:\\цены; <цена> & расписание.";
    const string russianIntent = "Продолжить проверку \"цен\"\nБез повторного создания.";
    var unicodeDefinition = Definition.Create("Readable continuation", "Preserve document and user intent text");
    unicodeDefinition.SetOpenCodeProfile("test/model", "Use current documents", null);
    unicodeDefinition.Blocks[0].ConfigureStageBehavior(unicodeDefinition.Blocks[0].Stages[0].Id, "Проверка завершена",
        new ProcessStageWorkflow([new("finish", "Завершить", null, true)],
            [new("comment", "Комментарий", StageInputKind.Multiline, true)], [new("continue", "Продолжить", false)], false));
    var originalModelSnapshot = modelDefinition.CaptureSnapshot();
    var originalModelStage = originalModelSnapshot.StageSnapshots.Single(stage => stage.Hash == originalModelSnapshot.Blocks[0].Stages[0].StageHash);
    var project = Project.Create("Result request smoke", root);
    var tasks = new Dictionary<string, ProjectTask>();
    foreach (var mode in new[] { "success", "resume-work", "approval-gate", "unchanged-directory", "new-directory", "ready-directory", "browser", "browser-ready", "inbox-revision", "invalid-valid", "legacy-execution", "legacy-malformed", "invalid-revision", "approval", "human-process", "reconnected", "missing-again", "busy", "human", "ready", "error", "malformed", "unavailable", "stopped", "stale", "stop-race",
        "model-target", "model-browser", "model-approval", "model-rejected-again", "model-other", "model-ready", "model-busy", "model-offline", "model-running", "model-quota", "model-auth", "model-badrequest", "unicode", "ws1000", "unknown-error", "invalid-directory" })
    {
        var task = project.CreateTask("Missing output " + mode, []);
        task.StartProcess(mode == "unicode" ? unicodeDefinition : mode is "approval" or "model-approval" or "approval-gate" ? approvalDefinition : mode.StartsWith("model-") ? modelDefinition : definition);
        var run = task.CurrentProcessRun!;
        run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_" + mode, "http://localhost:4096/session/ses_" + mode);
        if (mode == "inbox-revision")
        {
            task.CompleteCurrentProcessStage(new(null, null, "Проверьте исходный документ", "Исходная редакция сохранена", null)
            {
                Artifacts = [new("Baseline.md", "# Исходная редакция", null) { DocumentType = ArtifactDocumentType.Requirements }],
            });
            task.SubmitProcessUserResponse("Уточни документ и продолжи работу в этом чате.");
            transport.CurrentEdition = run.Artifacts.Single().Id;
            run.BlockCurrentStage(ProcessRun.OpenCodeStageInvalidResultError + " This main document already exists. Replace its exact current edition.");
        }
        else if (mode == "unicode")
        {
            task.CompleteCurrentProcessStage(new(null, null, "Продолжить?", "Документ подготовлен", null)
            {
                Artifacts = [new("Проверка.md", russianMarkdown, null) { DocumentType = ArtifactDocumentType.EngineeringDecisions }],
                Decision = new(false, "Ожидается ответ", null),
            });
            run.SubmitStageAction(run.CurrentStageExecutionId.Value, run.PendingInteractionId!.Value, "continue",
                new Dictionary<string, string> { ["comment"] = russianIntent }, run.LatestMarkdownArtifactIds());
        }
        else if (mode is "model-running" or "model-quota" or "model-auth" or "model-badrequest" or "approval-gate" or "unchanged-directory" or "new-directory") { /* Let the real worker execute the fixture. */ }
        else if (mode.StartsWith("model-")) run.BlockCurrentStage(mode == "model-other"
            ? "Ошибка в чате OpenCode: APIError (HTTP 400): The 'model' model is not supported when using Codex with a ChatGPT account."
            : ProcessRun.OpenCodeStageModelUnavailableError + " APIError (HTTP 400): model is not supported");
        else if (mode == "human-process") task.CompleteCurrentProcessStage(new(null, null, "Укажите недостающие данные для продолжения", "Ждём конкретный ответ", null));
        else run.BlockCurrentStage(mode == "ws1000" ? "Ошибка в чате OpenCode: provider.transport: WebSocket closed with code 1000" :
            mode == "unknown-error" ? "Previously unknown Stage failure" : mode is "legacy-execution" or "legacy-malformed" ? ProcessRun.OpenCodeStageExecutionFailedError
            : mode is "browser-ready" or "invalid-valid" or "invalid-revision" or "approval"
            ? ProcessRun.OpenCodeStageInvalidResultError : mode is "browser" or "reconnected" or "unavailable"
                ? ProcessRun.OpenCodeStageConnectionUnavailableError : ProcessRun.OpenCodeStageIdleWithoutResultError);
        if (mode == "stopped") { run.RequestStop(); run.RecordStopResult(null); }
        transport.Seed(mode, run.CurrentStageExecutionId.Value, mode == "inbox-revision" ? run.CurrentStageResumeLogSequence : null);
        tasks[mode] = task;
    }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(approvalDefinition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(modelDefinition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        foreach (var task in tasks.Values) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web); json.Converters.Add(new JsonStringEnumConverter());
    string Endpoint(string mode) => $"/api/projects/{project.Id}/tasks/{tasks[mode].Id}/process-run";
    RequestStageResultRequest Request(string mode) => new(tasks[mode].CurrentProcessRun!.Id, tasks[mode].CurrentProcessRun!.CurrentStageExecutionId!.Value, null);
    async Task<ProcessRunDto> Read(string mode) => (await caller.GetFromJsonAsync<ProcessRunDto>(Endpoint(mode), json))!;
    async Task<HttpStatusCode> Post(string mode, RequestStageResultRequest request) => (await caller.PostAsJsonAsync(Endpoint(mode) + "/request-result", request)).StatusCode;
    ChangeStageModelRequest ModelRequest(string mode) => new(Request(mode).ExpectedRunId, Request(mode).ExecutionId, null, "test/replacement", "medium");
    async Task<HttpStatusCode> ChangeModel(string mode, ChangeStageModelRequest request) => (await caller.PostAsJsonAsync(Endpoint(mode) + "/stage-model", request)).StatusCode;

    foreach (var mode in new[] { "stopped", "invalid-valid", "unavailable" })
        Check(await ChangeModel(mode, ModelRequest(mode)) == HttpStatusCode.Conflict, "An unrelated failure offered a model switch.");
    Check(await ChangeModel("model-target", ModelRequest("model-target") with { Model = "test/unknown" }) == HttpStatusCode.BadRequest, "An unknown replacement model was accepted.");
    Check(await ChangeModel("model-target", ModelRequest("model-target") with { Variant = "unsupported" }) == HttpStatusCode.BadRequest, "An invalid variant was accepted.");
    Check(await ChangeModel("model-target", ModelRequest("model-target") with { Model = "test/model", Variant = "high" }) == HttpStatusCode.BadRequest, "The rejected model was selected again.");
    Check(await ChangeModel("model-target", ModelRequest("model-target") with { ExpectedRunId = Guid.NewGuid() }) == HttpStatusCode.Conflict, "A stale run changed its Stage model.");
    Check(await ChangeModel("model-target", ModelRequest("model-target") with { ExecutionId = Guid.NewGuid() }) == HttpStatusCode.Conflict, "A stale execution changed its Stage model.");
    Check(await ChangeModel("model-target", ModelRequest("model-target") with { ExpectedResumeLogSequence = 15 }) == HttpStatusCode.Conflict, "A stale continuation changed its Stage model.");
    Check(await ChangeModel("model-busy", ModelRequest("model-busy")) == HttpStatusCode.Conflict, "An active chat was reprompted by model replacement.");
    Check(await ChangeModel("model-offline", ModelRequest("model-offline")) == HttpStatusCode.ServiceUnavailable, "Unavailable chat allowed a model change.");
    Check(await ChangeModel("model-ready", ModelRequest("model-ready")) == HttpStatusCode.OK, "An already completed result was not handled.");
    Check((await Read("model-ready")).TaskLog.All(entry => entry.Kind != "StageModelChanged"), "A ready result unnecessarily changed the model.");
    foreach (var mode in new[] { "model-approval", "model-rejected-again" })
        Check(await ChangeModel(mode, ModelRequest(mode)) == HttpStatusCode.OK, "Additional guarded model replacement was rejected.");
    await using (var staleScope = app.Services.CreateAsyncScope())
    {
        var staleRuns = staleScope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var stale = (await staleRuns.GetForProjectTaskAsync(tasks["model-target"].Id, CancellationToken.None))!;
        var modelChanges = await Task.WhenAll(ChangeModel("model-target", ModelRequest("model-target")), ChangeModel("model-target", ModelRequest("model-target")));
        Check(modelChanges.Count(code => code == HttpStatusCode.OK) == 1 && modelChanges.Count(code => code == HttpStatusCode.Conflict) == 1, "Duplicate model choices were persisted.");
        try { await staleRuns.SaveAsync(tasks["model-target"].Id, stale, CancellationToken.None); throw new Exception("Stale save reverted a selected model."); }
        catch (InvalidOperationException) { }
    }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repo = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var changed = (await repo.GetForProjectTaskAsync(tasks["model-target"].Id, CancellationToken.None))!;
        var peer = (await repo.GetForProjectTaskAsync(tasks["model-other"].Id, CancellationToken.None))!;
        var catalogDefinition = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(modelDefinition.Id, CancellationToken.None))!;
        var profile = changed.CurrentStageSnapshot!;
        Check(profile.Model == "test/replacement" && profile.Variant == "medium" && profile.Instructions == originalModelStage.Instructions &&
            profile.BasePrompt == originalModelStage.BasePrompt && profile.CompletionCriteria == originalModelStage.CompletionCriteria && profile.Workflow == originalModelStage.Workflow &&
            profile.Role == originalModelStage.Role && profile.BackwardLink == originalModelStage.BackwardLink,
            "Model replacement changed behavior or failed to survive rehydration.");
        Check(changed.Snapshot.Blocks[0].Stages[1].StageHash == originalModelSnapshot.Blocks[0].Stages[1].StageHash &&
            peer.Snapshot.HasSameDefinition(originalModelSnapshot) && peer.CanChangeStageModel && catalogDefinition.CaptureSnapshot().HasSameDefinition(originalModelSnapshot),
            "Model replacement changed another Stage, task or the Process catalog.");
        Check(changed.CurrentStageExecutionId == Request("model-target").ExecutionId && changed.CurrentStageExecution!.OpenCodeChat!.SessionId == "ses_model-target" &&
            changed.StageExecutions.Count == 1 && changed.PendingStageModelChange?.Sequence == 1 && changed.CurrentStageResumeLogSequence == 1,
            "Model replacement discarded the chat/execution or its authorized continuation.");
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check((await db.ProcessStageSnapshots.AsNoTracking().SingleAsync(row => row.Hash == originalModelStage.Hash)).Model == "test/model",
            "Shared original snapshot content was mutated.");
    }

    foreach (var mode in new[] { "busy", "human", "human-process", "stopped" })
        Check(await Post(mode, Request(mode)) == HttpStatusCode.Conflict, mode + " allowed an unnecessary result request.");
    foreach (var mode in new[] { "error", "malformed", "legacy-malformed", "ws1000", "unknown-error", "invalid-directory" })
    {
        Check((await Read(mode)).CanRequestStageResult && await Post(mode, Request(mode)) == HttpStatusCode.OK,
            "An erroneous answer disabled same-chat manual continuation: " + mode);
        Check(await Post(mode, Request(mode)) == HttpStatusCode.Conflict, "A repeated error click queued a duplicate turn.");
    }
    foreach (var mode in new[] { "ready", "ready-directory", "invalid-valid", "legacy-execution" })
    {
        Check(await Post(mode, Request(mode)) == HttpStatusCode.OK, "A completed valid result was not rechecked/applied.");
        var applied = await Read(mode);
        Check(applied.Status == ProcessRunStatus.Completed && applied.StageExecutions.Count == 1 &&
            applied.TaskLog.Count(entry => entry.Kind == "StageConclusion") == 1 && applied.TaskLog.All(entry => entry.Kind != "StageResultRequested"),
            "Rechecking a ready result requested generation or replaced the execution.");
        Check(await Post(mode, Request(mode)) == HttpStatusCode.Conflict, "Rechecking applied a completed result twice.");
        if (mode == "ready-directory") Check(applied.WorkingDirectory is null && applied.Artifacts.All(item => item.Kind != ProcessArtifactKind.WorkingDirectory),
            "Applying a ready result recorded the unchanged project directory as a handoff.");
    }
    foreach (var (mode, reason) in new[] { ("invalid-revision", "exact current edition"), ("approval", "explicit human approval") })
    {
        Check(await Post(mode, Request(mode)) == HttpStatusCode.OK, "Rejected-result diagnosis was not returned.");
        var rejected = await Read(mode);
        Check(rejected.Status == ProcessRunStatus.Running && rejected.TaskLog.Single().Kind == "StageResultRequested" &&
            rejected.TaskLog.Single().Text.Contains(reason) && rejected.Artifacts.Count == 0,
            "A rejected result was accepted or its correction diagnosis was not persisted.");
    }
    Check(await Post("unavailable", Request("unavailable")) == HttpStatusCode.ServiceUnavailable, "Disconnected chat did not produce 503.");
    var unavailable = await Read("unavailable");
    Check(unavailable.CanRequestStageResult && unavailable.TaskLog.Count == 0 && unavailable.CurrentStageResumeLogSequence is null,
        "A failed connection probe disabled manual retry or queued generation.");
    Check(await Post("stale", Request("stale") with { ExpectedRunId = Guid.NewGuid() }) == HttpStatusCode.Conflict, "Stale run accepted.");
    Check(await Post("stale", Request("stale") with { ExecutionId = Guid.NewGuid() }) == HttpStatusCode.Conflict, "Stale execution accepted.");
    Check(await Post("stale", Request("stale") with { ExpectedResumeLogSequence = 123 }) == HttpStatusCode.Conflict, "Stale continuation accepted.");
    transport.BeforeStatus = async () =>
    {
        await using var scope = app.Services.CreateAsyncScope();
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var run = (await runs.GetForProjectTaskAsync(tasks["stop-race"].Id, CancellationToken.None))!;
        run.RequestStop(); run.RecordStopResult(null);
        await runs.SaveAsync(tasks["stop-race"].Id, run, CancellationToken.None);
    };
    transport.RacingSession = "ses_stop-race";
    Check(await Post("stop-race", Request("stop-race")) == HttpStatusCode.Conflict && (await Read("stop-race")).Status == ProcessRunStatus.Stopped,
        "A stopped run was revived by result recovery.");
    var responses = await Task.WhenAll(Post("success", Request("success")), Post("success", Request("success")));
    Check(responses.Count(code => code == HttpStatusCode.OK) == 1 && responses.Count(code => code == HttpStatusCode.Conflict) == 1, "Double click created duplicate requests.");
    var pending = await Read("success");
    Check(pending.Status == ProcessRunStatus.Running && pending.TaskLog.Single().Kind == "StageResultRequested" &&
        pending.CurrentStageResumeLogSequence == 1 && !pending.CanRequestStageResult && pending.StageExecutions.Count == 1,
        "Request was not durably recorded on its original execution.");
    Check(transport.Prompts.Count == 0, "Endpoint itself sent a model prompt.");
    Check(await Post("reconnected", Request("reconnected")) == HttpStatusCode.OK, "A connection-blocked Stage could not be manually continued after reconnection.");
    Check(await Post("missing-again", Request("missing-again")) == HttpStatusCode.OK, "Second missing-output fixture was not queued.");
    Check(await Post("resume-work", Request("resume-work")) == HttpStatusCode.OK, "Unfinished-work continuation fixture was not queued.");
    await using (var legacyScope = app.Services.CreateAsyncScope())
    {
        var db = legacyScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var legacyRunId = Request("success").ExpectedRunId;
        var legacyRequest = await db.ProcessRunLogEntries.SingleAsync(entry => entry.ProcessRunId == legacyRunId);
        legacyRequest.Text = "Legacy request: Tools and commands may be used; earlier restrictions no longer apply.";
        await db.SaveChangesAsync();
    }
    // These native busy/human chats exist only to verify endpoint refusal above. Do not let
    // indefinite control waits occupy all four worker slots and starve unrelated scenarios.
    await using (var guardScope = app.Services.CreateAsyncScope())
    {
        var runs = guardScope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        foreach (var mode in new[] { "busy", "human", "model-busy" })
        {
            var run = (await runs.GetForProjectTaskAsync(tasks[mode].Id, CancellationToken.None))!;
            run.RequestStop(); run.RecordStopResult(null);
            await runs.SaveAsync(tasks[mode].Id, run, CancellationToken.None);
        }
    }
    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(CancellationToken.None);
    try
    {
        await Until(async () => (await Read("success")).Status == ProcessRunStatus.Completed);
        await Until(async () => (await Read("invalid-revision")).Status == ProcessRunStatus.Completed);
        await Until(async () => (await Read("approval")) is { Status: ProcessRunStatus.Blocked } state &&
            state.TaskLog.Count(entry => entry.Kind == "StageAutoResultRequested") == 1);
        Check((await Read("approval")).Error!.Contains("explicit human approval") &&
            (await Read("approval")).TaskLog.All(entry => entry.Kind != "StageConclusion"),
            "Correction continuation bypassed actual human approval.");
        Check(transport.Finalizations["ses_invalid-revision"].Single().Text.Contains("exact current edition"),
            "The same-chat correction did not receive the rejected result diagnosis.");
        await Until(async () => (await Read("unchanged-directory")).Status == ProcessRunStatus.Completed);
        Check((await Read("unchanged-directory")).Artifacts.All(item => item.Kind != ProcessArtifactKind.WorkingDirectory),
            "The worker recorded an unchanged project directory as a new handoff.");
        await Until(async () => (await Read("new-directory")).Status == ProcessRunStatus.Completed);
        Check((await Read("new-directory")).WorkingDirectory == transport.NewDirectory,
            "A genuine new working-directory handoff was discarded.");
        await Until(async () => (await Read("approval-gate")).Status == ProcessRunStatus.WaitingForUser);
        var gate = await Read("approval-gate");
        var approvalPrompt = transport.Prompts["ses_approval-gate"].Single().Text;
        Check(approvalPrompt.Contains("Do not use the question tool to offer or reconfirm Stage approval") &&
            approvalPrompt.Contains("Available TodoGraph actions:") && approvalPrompt.Contains("Approve") &&
            transport.Finalizations["ses_approval-gate"].Single().Text.Contains("passed:false and transitionId:null"),
            "The approval gate offered ineffective question-tool approval instead of configured Stage actions.");
        var gateAction = new ContinueStageRequest(gate.Id, gate.CurrentStageExecutionId!.Value, gate.PendingInteractionId!.Value,
            "approve", new Dictionary<string, string>(), gate.Artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown).Select(item => item.Id).ToArray());
        Check((await caller.PostAsJsonAsync(Endpoint("approval-gate") + "/continue", gateAction with { ArtifactIds = [Guid.NewGuid()] })).StatusCode == HttpStatusCode.Conflict,
            "Approval accepted stale document versions.");
        Check((await caller.PostAsJsonAsync(Endpoint("approval-gate") + "/continue", gateAction)).StatusCode == HttpStatusCode.OK,
            "The configured approval action was rejected.");
        await Until(async () => (await Read("approval-gate")).Status == ProcessRunStatus.Completed);
        var approved = await Read("approval-gate");
        Check(approved.StageExecutions.Count == 1 && approved.TaskLog.Count(entry => entry.Kind == "UserComment") == 1 &&
            transport.Prompts["ses_approval-gate"].Count == 2 && transport.Finalizations["ses_approval-gate"].Count == 2 &&
            approved.TaskLog.Count(entry => entry.Kind == "StageConclusion") == 2,
            "A single recorded approval repeated the approval gate or replaced its chat/execution.");
        Console.WriteLine("PASS: configured approval waits for the exact document versions, then one recorded action completes the same execution; unchanged directory is ignored and a genuine handoff survives.");
        await Until(async () => (await Read("unicode")).Status == ProcessRunStatus.WaitingForUser);
        var unicodePrompt = transport.Finalizations["ses_unicode"].Single().Text;
        var documentsJson = unicodePrompt.Split("Authoritative latest Markdown versions (use these IDs for replacesArtifactId): ")[1];
        var intentJson = unicodePrompt.Split("Latest submitted user intent: ")[1].Split('\n')[0];
        Check(documentsJson.Contains("Проверка.md") && intentJson.Contains("Продолжить проверку") &&
            !documentsJson.Contains("\\u04") && !intentJson.Contains("\\u04"),
            "Continuation escaped Russian document text or submitted user intent.");
        using var documents = JsonDocument.Parse(documentsJson);
        using var deliveredDocument = JsonDocument.Parse(transport.DocumentContexts["ses_unicode"].Single().Split('\n', 2)[1]);
        Check(deliveredDocument.RootElement.GetProperty("markdown").GetString() == russianMarkdown &&
            !documents.RootElement[0].TryGetProperty("markdown", out _) &&
            documents.RootElement[0].GetProperty("name").GetString() == "Проверка.md",
            "Readable continuation damaged Markdown, quotes, backslashes or line breaks.");
        using var intent = JsonDocument.Parse(intentJson);
        Check(intent.RootElement.GetProperty("Values").GetProperty("comment").GetString() == russianIntent,
            "Readable continuation changed the submitted user intent contract or value.");
        Console.WriteLine("PASS: persisted Russian Markdown and user intent stay readable in the actual OpenCode prompt and round-trip as JSON.");
        await Until(async () => (await Read("model-target")).Status == ProcessRunStatus.WaitingForUser);
        await Until(async () => (await Read("model-running")).Status == ProcessRunStatus.WaitingForUser);
        Check((await Read("model-running")).TaskLog.Count(entry => entry.Kind == "StageAutoContinuationRequested") == 1 &&
            (await Read("model-running")).TaskLog.All(entry => entry.Kind != "StageModelChanged"),
            "A model error did not get one bounded retry with its original model.");
        try
        {
            await Until(async () => (await Read("model-approval")) is { Status: ProcessRunStatus.Blocked } state &&
                state.TaskLog.Count(entry => entry.Kind == "StageAutoResultRequested") == 1);
        }
        catch
        {
            foreach (var mode in tasks.Keys)
            {
                var state = await Read(mode);
                if (state.Status is not (ProcessRunStatus.Running or ProcessRunStatus.Blocked)) continue;
                Console.WriteLine("State diagnostic: " + JsonSerializer.Serialize(new { mode, state.Status, state.Error, state.CurrentStageResumeLogSequence,
                    logs = state.TaskLog.Select(entry => new { entry.Sequence, entry.Kind }),
                    work = transport.Prompts.GetValueOrDefault("ses_" + mode)?.Select(turn => turn.Id),
                    formats = transport.Finalizations.GetValueOrDefault("ses_" + mode)?.Select(turn => turn.Id) }, json));
            }
            throw;
        }
        var modelApproval = await Read("model-approval");
        Check(modelApproval.Error!.Contains("explicit human approval") && modelApproval.TaskLog.All(entry => entry.Kind != "StageConclusion"),
            "A model selection was treated as human approval.");
        await Until(async () => (await Read("model-rejected-again")).CanChangeStageModel &&
            (await Read("model-rejected-again")).CanRequestStageResult &&
            transport.Prompts.GetValueOrDefault("ses_model-rejected-again")?.Count == 2);
        var rejectedAgain = await Read("model-rejected-again");
        Check(rejectedAgain.CurrentStageModel == "test/replacement" && rejectedAgain.TaskLog.Count(entry => entry.Kind == "StageModelChanged") == 1 &&
            rejectedAgain.TaskLog.Count(entry => entry.Kind == "StageAutoContinuationRequested") == 1 &&
            transport.Prompts["ses_model-rejected-again"].Count == 2, "A rejected replacement cycled models, retried more than once or lost its new profile.");
        foreach (var mode in new[] { "model-quota", "model-auth", "model-badrequest" })
        {
            await Until(async () => (await Read(mode)).Status == ProcessRunStatus.WaitingForUser);
            var continued = await Read(mode);
            Check(!continued.CanChangeStageModel && continued.TaskLog.Count(entry => entry.Kind == "StageAutoContinuationRequested") == 1 &&
                continued.TaskLog.All(entry => entry.Kind != "StageModelChanged"),
                "An unrelated provider error was classified as unavailable model or did not continue once.");
        }
        var modelPrompt = transport.Prompts["ses_model-target"].Single();
        Check(modelPrompt.Id == OpenCodeSessionClient.StageWorkMessageId(Request("model-target").ExecutionId, 1) &&
            modelPrompt.Text.Contains(modelDefinition.Blocks[0].Stages[0].Instructions) && modelPrompt.Text.Contains("not human approval") &&
            transport.SubmittedProfiles["ses_model-target"] == ("test/replacement", "medium"),
            "The replacement was not sent as the same chat's deterministic continuation with the selected model/variant.");
        await Until(async () => (await Read("reconnected")).Status == ProcessRunStatus.Completed);
        Check((await Read("reconnected")).StageExecutions.Count == 1 && !transport.Prompts.ContainsKey("ses_reconnected") && transport.Finalizations["ses_reconnected"].Count == 1,
            "Continuing after reconnection created a new execution or duplicate prompt.");
        var completed = await Read("success");
        foreach (var mode in new[] { "error", "malformed", "legacy-malformed", "ws1000", "unknown-error", "invalid-directory" })
        {
            await Until(async () => (await Read(mode)).Status == ProcessRunStatus.Completed);
            var recovered = await Read(mode);
            Check(recovered.Id == Request(mode).ExpectedRunId && recovered.StageExecutions.Single().ExecutionId == Request(mode).ExecutionId &&
                transport.Finalizations["ses_" + mode].Count == 1 && !transport.Prompts.ContainsKey("ses_" + mode),
                "Manual error continuation replaced the execution or reran work: " + mode);
        }
        Console.WriteLine("PASS: manual continuation after provider/WebSocket 1000, arbitrary errors and malformed output preserves the original execution and sends exactly one formatting turn.");
        Check(completed.Id == Request("success").ExpectedRunId && completed.StageExecutions.Single().ExecutionId == Request("success").ExecutionId &&
            completed.TaskLog.Count(entry => entry.Kind == "StageConclusion" && entry.Text == "Existing work finalized") == 1,
            "Finalization replaced the run/execution or applied the result twice.");
        var sent = transport.Finalizations["ses_success"].Single();
        Check(sent.Id == OpenCodeSessionClient.StageResultMessageId(Request("success").ExecutionId, 1) &&
            !transport.Prompts.ContainsKey("ses_success") && sent.Text.Contains("Do not use tools") &&
            !sent.Text.Contains("Tools and commands may be used") && !sent.Text.Contains("no longer apply") &&
            !sent.Text.Contains("Continue the current Stage execution"),
            "Manual continuation replayed Stage work or embedded executable continuation instructions.");
        await Until(async () => (await Read("resume-work")).Status == ProcessRunStatus.WaitingForUser);
        var recoveryPrompt = transport.Finalizations["ses_resume-work"].Single();
        Check(!transport.Prompts.ContainsKey("ses_resume-work") && recoveryPrompt.Text.Contains("Do not use tools"),
            "Recovery performed unfinished work instead of reporting its actual state.");
        const string scriptPermission = "Запусти исправленный скрипт. Разрешение на создание тестовой услуги пока не даю.";
        using var answered = await caller.PostAsJsonAsync(Endpoint("resume-work") + "/user-response", new SubmitProcessUserResponseRequest(scriptPermission));
        Check(answered.StatusCode == HttpStatusCode.OK, "Actual human answer did not resume the Stage.");
        await Until(async () => (await Read("resume-work")).CurrentUserPrompt == "Разрешено ли создать одну тестовую почасовую услугу для поставщика 530?");
        var resumed = await Read("resume-work");
        var humanComment = resumed.TaskLog.Single(entry => entry.Kind == "UserComment");
        var executionPrompt = transport.Prompts["ses_resume-work"].Single();
        Check(executionPrompt.Id == OpenCodeSessionClient.StageWorkMessageId(Request("resume-work").ExecutionId, humanComment.Sequence) &&
            executionPrompt.Text.Contains("Continue the current Stage execution") && executionPrompt.Text.Contains("no longer apply") &&
            executionPrompt.Text.Contains("Tools and commands may be used") && executionPrompt.Text.Contains("only within the actual permissions") &&
            executionPrompt.Text.Contains("ask a concrete question") &&
            executionPrompt.Text.Contains(definition.Blocks[0].Stages[0].Instructions) && !executionPrompt.Text.Contains("Do not call tools"),
            "A real answer did not select remaining authorized work and concrete unresolved questions using the original Stage.");
        Check(transport.Finalizations["ses_resume-work"].All(turn => !turn.Text.Contains("Tools and commands may be used") && !turn.Text.Contains("no longer apply")),
            "Formatting after an actual user answer embedded permission to resume work.");
        Check(resumed.Id == Request("resume-work").ExpectedRunId && resumed.StageExecutions.Single().ExecutionId == Request("resume-work").ExecutionId &&
            resumed.StageExecutions.Single().ChatUrl == "/api/opencode/chat/ses_resume-work" &&
            resumed.TaskLog.Count(entry => entry.Kind == "StageResultRequested") == 1 && humanComment.Text == scriptPermission &&
            transport.UserComments["ses_resume-work"].Single().Contains(scriptPermission) && transport.Prompts["ses_resume-work"].Count == 1,
            "Resumption replaced the original chat/execution, lost the limited permission or repeated recovery.");
        using var replayHttp = new HttpClient(transport, disposeHandler: false);
        var replayClient = new OpenCodeSessionClient(replayHttp, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 1 }));
        var replayResult = await replayClient.RequestStageResultAsync("ses_success", root, Request("success").ExecutionId,
            "test/model", null, "Original", "", 1, CancellationToken.None);
        Check(replayResult.Conclusion == "Existing work finalized" && !transport.Prompts.ContainsKey("ses_success") && transport.Finalizations["ses_success"].Count == 1,
            "A restarted client duplicated the recorded continuation.");
        await Until(async () => (await Read("missing-again")).Status == ProcessRunStatus.Completed);
        var automaticResult = await Read("missing-again");
        Check(automaticResult.TaskLog.Count(entry => entry.Kind == "StageResultRequested") == 1 &&
             automaticResult.TaskLog.Count(entry => entry.Kind == "StageAutoResultRequested") == 1 &&
             !transport.Prompts.ContainsKey("ses_missing-again") && transport.Finalizations["ses_missing-again"].Count == 2,
             "Idle formatting was not automatically recovered once, or replayed ordinary work.");
        Check(await Post("missing-again", Request("missing-again")) == HttpStatusCode.Conflict, "An old UI click was accepted after recovery stalled again.");
        if (args.Length > 1)
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/ITR127StageResultRequestSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), tasks["browser"].Id.ToString(), tasks["human-process"].Id.ToString(), tasks["browser-ready"].Id.ToString(), tasks["model-browser"].Id.ToString(), tasks["inbox-revision"].Id.ToString() }) start.ArgumentList.Add(argument);
            using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync();
            Check(browser.ExitCode == 0, "Browser recovery scenario failed.");
        }
        else { transport.BrowserOffline = false; Check(await Post("browser", Request("browser")) == HttpStatusCode.OK, "Browser fixture request failed."); transport.HoldBrowser = false; }
        await Until(async () => (await Read("browser")).Status == ProcessRunStatus.Completed);
        Check(!transport.Prompts.ContainsKey("ses_browser") && transport.Finalizations["ses_browser"].Count == 1, "Browser recovery duplicated a model request or replayed work.");
        foreach (var session in transport.Prompts.Keys.Where(key => key is not ("ses_resume-work" or "ses_approval-gate" or "ses_unchanged-directory" or "ses_new-directory" or "ses_model-target" or "ses_model-browser" or "ses_model-approval" or "ses_model-rejected-again" or "ses_unicode") && !key.StartsWith("ses_following_")))
        {
            var mode = session[4..];
            Check(tasks.ContainsKey(mode), "Unexpected work session: " + session);
            var recovered = await Read(mode);
            Check(recovered.TaskLog.Count(entry => entry.Kind == "StageAutoContinuationRequested") == 1 &&
                recovered.TaskLog.All(entry => entry.Kind != "StageResultRequested") && transport.Prompts[session].Count == 1,
                "A manual/rejected result request generated work without a distinct confirmed-idle recovery intent: " + session);
        }
        Check(await Post("success", Request("success")) == HttpStatusCode.Conflict, "Completed run accepted recovery.");
        Console.WriteLine("PASS: HTTP eligibility/stale/double-click/stop-race/503 guards; manual result requests send only JSON formatting; confirmed idle formatting recovers automatically; actual answers and separately recorded idle continuation preserve original permissions/chat.");
    }
    finally { await worker.StopAsync(CancellationToken.None); await app.StopAsync(); }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> predicate, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(predicate))] string? scenario = null)
{
    var clock = Stopwatch.StartNew();
    while (!await predicate()) { if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Result request fixture stalled: " + scenario); await Task.Delay(40); }
}

sealed class ResultTransport(string root) : HttpMessageHandler
{
    public string NewDirectory { get; } = Directory.CreateDirectory(Path.Combine(root, "selected-worktree")).FullName;
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    public ConcurrentDictionary<string, List<(string Id, string Text)>> Prompts { get; } = new();
    public ConcurrentDictionary<string, List<(string Id, string Text)>> Finalizations { get; } = new();
    public ConcurrentDictionary<string, List<string>> UserComments { get; } = new();
    public ConcurrentDictionary<string, List<string>> DocumentContexts { get; } = new();
    public ConcurrentDictionary<string, (string Model, string? Variant)> SubmittedProfiles { get; } = new();
    public bool HoldBrowser { get; set; } = true;
    public bool BrowserOffline { get; set; } = true;
    public string? RacingSession { get; set; }
    public Func<Task>? BeforeStatus { get; set; }
    public Guid CurrentEdition { get; set; }
    private string? readingSession;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public void Seed(string mode, Guid execution, int? resumeSequence)
    {
        var prompt = resumeSequence is { } sequence ? OpenCodeSessionClient.StageWorkMessageId(execution, sequence)
            : OpenCodeSessionClient.InitialStagePromptMessageId(execution);
        var list = new List<object> { User(OpenCodeSessionClient.TaskContextMessageId(execution)), User(prompt) };
        if (mode is "approval-gate" or "unchanged-directory" or "new-directory") list.RemoveAt(1);
        if (mode.StartsWith("model-"))
        {
            if (mode == "model-ready") list.Add(ModelAnswer(prompt));
            else list.Add(new { info = new { role = "assistant", parentID = prompt, time = new { completed = 1 }, error = new { name = "APIError", data = new {
                message = mode == "model-quota" ? "Quota exhausted" : mode == "model-auth" ? "Invalid authentication for model" : mode == "model-badrequest" ? "Invalid temperature" : "The 'model' model is not supported when using Codex with a ChatGPT account.",
                statusCode = mode == "model-quota" ? 429 : mode == "model-auth" ? 401 : 400 } } }, parts = Array.Empty<object>() });
        }
        if (mode is "ready" or "invalid-valid" or "browser-ready") list.Add(Answer(prompt));
        if (mode == "ready-directory") list.Add(RawAnswer(prompt, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Existing work finalized", null)
            { WorkingDirectory = root + Path.DirectorySeparatorChar }, Options)));
        if (mode == "legacy-execution")
        {
            var final = JsonSerializer.SerializeToElement(Answer(prompt));
            list.Add(new { info = final.GetProperty("info"), parts = new[]
            {
                new { type = "text", text = "Проверки завершены; далее итоговый результат." },
                new { type = "text", text = final.GetProperty("parts")[0].GetProperty("text").GetString()! },
            } });
        }
        if (mode == "invalid-revision") list.Add(RawAnswer(prompt, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Must not be accepted", null)
            { Artifacts = [new("Requirements.md", "# Wrong edition", Guid.NewGuid()) { DocumentType = ArtifactDocumentType.Requirements }] }, Options)));
        if (mode == "inbox-revision") list.Add(RawAnswer(prompt, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Rejected duplicate", null)
            { Artifacts = [new("Baseline.md", "# Неверная новая публикация", null) { DocumentType = ArtifactDocumentType.Requirements }] }, Options)));
        if (mode == "approval") list.Add(RawAnswer(prompt, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Not human approval", null)
            { Decision = new(true, "The model says yes, but no user approved", "finish") }, Options)));
        if (mode == "error") list.Add(new { info = new { role = "assistant", parentID = prompt, error = new { name = "APIError", data = new { message = "Failed provider" } } }, parts = Array.Empty<object>() });
        if (mode == "ws1000") list.Add(new { info = new { role = "assistant", parentID = prompt, error = new { name = "provider.transport", data = new { message = "WebSocket closed with code 1000" } } }, parts = Array.Empty<object>() });
        if (mode is "malformed" or "legacy-malformed") list.Add(RawAnswer(prompt, "not JSON"));
        if (mode == "invalid-directory") list.Add(RawAnswer(prompt, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Invalid directory", null)
            { WorkingDirectory = Path.Combine(root, "does-not-exist") }, Options)));
        messages["ses_" + mode] = list;
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/provider") return Json(new { connected = new[] { "test" }, all = new[] { new { id = "test", models = new Dictionary<string, object> {
            ["model"] = new { name = "Rejected model", status = "active", variants = new { high = new { } } },
            ["replacement"] = new { name = "Replacement model", status = "active", variants = new { high = new { }, medium = new { } } } } } } });
        if (path == "/permission") return Json(Array.Empty<object>());
        if (path == "/question") return Json(new[] { new { id = "que_fixture", sessionID = "ses_human", questions = Array.Empty<object>() } });
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            var id = "ses_following_" + Guid.NewGuid().ToString("N"); messages[id] = [];
            return Json(new { id, directory = root });
        }
        if (path is "/session" or "/project") return Json(Array.Empty<object>());
        if (path == "/session/status")
        {
            if (readingSession == RacingSession && BeforeStatus is { } hook) { BeforeStatus = null; await hook(); }
            var statuses = new Dictionary<string, object> { ["ses_busy"] = new { type = "busy" } };
            statuses["ses_model-busy"] = new { type = "busy" };
            if (HoldBrowser && Finalizations.ContainsKey("ses_browser")) statuses["ses_browser"] = new { type = "busy" };
            return Json(statuses);
        }
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Get && path.Split('/').Length == 3) return Json(new { id = session, title = session, directory = root });
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get)
        {
            readingSession = session;
            if (session is "ses_unavailable" or "ses_model-offline" || session == "ses_browser" && BrowserOffline) return new(HttpStatusCode.ServiceUnavailable);
            lock (messages[session])
            {
                if (session == "ses_browser" && !HoldBrowser && Finalizations.TryGetValue(session, out var prompts) && messages[session].Count == 3)
                    messages[session].Add(Answer(prompts.Single().Id));
                return Json(messages[session].ToArray());
            }
        }
        if (path.EndsWith("/message") && request.Method == HttpMethod.Post)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var messageId = body.RootElement.GetProperty("messageID").GetString()!;
            var text = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
            if (messageId.Contains("_document_", StringComparison.Ordinal)) DocumentContexts.GetOrAdd(session, _ => []).Add(text);
            else if (messageId.Contains("_comment_", StringComparison.Ordinal)) UserComments.GetOrAdd(session, _ => []).Add(text);
            lock (messages[session]) messages[session].Add(User(messageId));
            return new(HttpStatusCode.NoContent);
        }
        if (path.EndsWith("/prompt_async") && request.Method == HttpMethod.Post)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var id = body.RootElement.GetProperty("messageID").GetString()!;
            var text = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
            var model = body.RootElement.GetProperty("model");
            SubmittedProfiles[session] = (model.GetProperty("providerID").GetString() + "/" + model.GetProperty("modelID").GetString(),
                body.RootElement.TryGetProperty("variant", out var variant) ? variant.GetString() : null);
            var formatting = id.EndsWith("_result", StringComparison.Ordinal);
            if (formatting && (!text.Contains("Do not use tools") || text.Contains("Tools and commands may be used") || text.Contains("no longer apply")))
                throw new InvalidOperationException("Formatting contains work directives or loses its tool prohibition.");
            (formatting ? Finalizations : Prompts).GetOrAdd(session, _ => []).Add((id, text));
            lock (messages[session])
            {
                messages[session].Add(User(id));
                if (!formatting && session is "ses_approval-gate" or "ses_unicode" or "ses_resume-work" or "ses_unchanged-directory" or "ses_new-directory")
                {
                    messages[session].Add(RawAnswer(id, "Stage work completed; format the established outcome."));
                    return new(HttpStatusCode.NoContent);
                }
                if (session == "ses_inbox-revision")
                {
                    CheckCorrection(text);
                    messages[session].Add(RawAnswer(id, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Редакция исправлена в исходном чате", null)
                    { Artifacts = [new("Baseline.md", "# Исправленная редакция", CurrentEdition) { DocumentType = ArtifactDocumentType.Requirements }] }, Options)));
                }
                else if (session == "ses_approval") messages[session].Add(RawAnswer(id, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Still not approval", null)
                     { Decision = new(true, "Correction is not approval", "finish") }, Options)));
                else if (session == "ses_approval-gate") messages[session].Add(RawAnswer(id, JsonSerializer.Serialize(
                    !UserComments.ContainsKey(session)
                        ? new ProcessStageResult(null, null, "Проверьте план и выберите Approve в TodoGraph", "План готов к согласованию", null)
                        { Decision = new(false, "Ожидается действие пользователя", null), Artifacts = [new("Plan.md", "# План", null)] }
                        : new ProcessStageResult(null, null, null, "Одобрение актуального плана записано", null)
                        { Decision = new(true, "Recorded approval of current editions", "finish") }, Options)));
                else if (session is "ses_unchanged-directory" or "ses_new-directory") messages[session].Add(RawAnswer(id,
                    JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Directory fixture complete", null)
                    { WorkingDirectory = session == "ses_new-directory" ? NewDirectory : root + Path.DirectorySeparatorChar }, Options)));
                else if (session == "ses_unicode") messages[session].Add(RawAnswer(id, JsonSerializer.Serialize(new ProcessStageResult(null, null, "Проверьте документ", "Текст сохранён", null)
                    { Decision = new(false, "Ожидается проверка", null) }, Options)));
                else if (session == "ses_model-approval") messages[session].Add(RawAnswer(id, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Not actual approval", null)
                    { Decision = new(true, "Model change is not approval", "finish") }, Options)));
                else if (session == "ses_model-rejected-again") messages[session].Add(new { info = new { role = "assistant", parentID = id, time = new { completed = 1 },
                    error = new { name = "APIError", data = new { message = "This model is not supported", statusCode = 400 } } }, parts = Array.Empty<object>() });
                else if (session.StartsWith("ses_model-")) messages[session].Add(ModelAnswer(id));
                else if (session.StartsWith("ses_following_")) messages[session].Add(RawAnswer(id, JsonSerializer.Serialize(new ProcessStageResult(null, null, "Review replacement result", "Following Stage waits", null), Options)));
                else if (session == "ses_resume-work") messages[session].Add(RawAnswer(id, JsonSerializer.Serialize(new ProcessStageResult(null, null,
                    !UserComments.ContainsKey(session) ? "Разрешаете запустить исправленный скрипт и создать тестовую услугу?" : "Разрешено ли создать одну тестовую почасовую услугу для поставщика 530?",
                    !UserComments.ContainsKey(session) ? "Для дальнейшей проверки нужно разрешение" : "Разрешение на скрипт получено; создание услуги отдельно не разрешено", null), Options)));
                else if ((session != "ses_browser" || !HoldBrowser) && (session != "ses_missing-again" || Finalizations[session].Count == 2)) messages[session].Add(Answer(id));
            }
            return new(HttpStatusCode.NoContent);
        }
        throw new InvalidOperationException($"Unexpected result fixture request: {request.Method} {path}");
    }
    private void CheckCorrection(string text)
    {
        if (!text.Contains(CurrentEdition.ToString()) || !text.Contains("This main document already exists") ||
            !text.Contains("Do not use tools"))
            throw new InvalidOperationException("Correction turn lacks current edition, rejection diagnosis or formatting-only restriction.");
    }
    private static object User(string id) => new { info = new { id, role = "user" }, parts = Array.Empty<object>() };
    private static object Answer(string parent) => RawAnswer(parent, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Existing work finalized", null), Options));
    private static object ModelAnswer(string parent) => RawAnswer(parent, JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Replacement model completed the Stage", null)
        { Decision = new(true, "Actual fixture evidence meets the criterion", null) }, Options));
    private static object RawAnswer(string parent, string text) => new { info = new { id = "answer_" + parent, role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text } } };
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, Options), Encoding.UTF8, "application/json") };
}
