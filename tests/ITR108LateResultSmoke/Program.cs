using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine(args[0], $"late-result-{Guid.NewGuid():N}")).FullName;
try
{
    var transport = new LateTransport(root);
    using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 1 }));
    foreach (var mode in new[] { "busy", "retry", "human", "retry-error", "valid-work" })
    {
        var executionId = Guid.NewGuid();
        var watch = Stopwatch.StartNew();
        var result = await client.PromptStageAsync("direct_" + mode, root, executionId, "test/model", null, "Test", "Work", "", null, CancellationToken.None);
        Check(result.Conclusion == "Direct completed" && watch.Elapsed.TotalSeconds > 2, "Active/human work was limited by total Stage duration.");
    }
    var idleWatch = Stopwatch.StartNew();
    try
    {
        await client.PromptStageAsync("direct_idle", root, Guid.NewGuid(), "test/model", null, "Test", "Work", "", null, CancellationToken.None);
        throw new InvalidOperationException("An idle incomplete session did not time out.");
    }
    catch (TimeoutException exception)
    {
        Check(exception.Message.Contains("нет итогового ответа"), "Idle missing output was not distinguished from an HTTP timeout.");
        Check(idleWatch.Elapsed >= TimeSpan.FromSeconds(9) && idleWatch.Elapsed < TimeSpan.FromSeconds(20), "Idle grace was coupled to the HTTP request timeout.");
    }
    try
    {
        await client.PromptStageAsync("direct_error", root, Guid.NewGuid(), "test/model", null, "Test", "Work", "", null, CancellationToken.None);
        throw new InvalidOperationException("A genuine chat error was ignored.");
    }
    catch (OpenCodeStagePromptIncompleteException exception)
    {
        Check(exception.Message.Contains("APIError") && exception.Message.Contains("Quota exhausted") && exception.Message.Contains("429"),
            "The actual chat error name/message/status was lost.");
    }
    Check(transport.ModelPosts.All(item => item.Value == (item.Key is "direct_error" or "direct_idle" or "direct_valid-work" ? 1 : 2)), "Waiting resent a work or formatting prompt.");
    using (var longHttp = new HttpClient(transport, disposeHandler: false))
    {
        var longClient = new OpenCodeSessionClient(longHttp, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 600 }));
        var probeWatch = Stopwatch.StartNew();
        try
        {
            await longClient.PromptStageAsync("direct_hung_read", root, Guid.NewGuid(), "test/model", null, "Test", "Work", "", null, CancellationToken.None);
            throw new InvalidOperationException("An unresponsive session read did not stop waiting.");
        }
        catch (TaskCanceledException)
        {
            Check(probeWatch.Elapsed >= TimeSpan.FromSeconds(4) && probeWatch.Elapsed < TimeSpan.FromSeconds(12),
                "Session reads inherited the ten-minute model/HTTP deadline.");
            Check(transport.ModelPosts.GetValueOrDefault("direct_hung_read") == 0, "A failed session read sent a model request.");
        }
    }

    await using var services = new ServiceCollection().AddLogging(builder => builder.SetMinimumLevel(LogLevel.Error))
        .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "recovery.db"))
        .AddSingleton<ProcessRunCancellation>().BuildServiceProvider();
    var definition = Definition.Create("Late result recovery", "Existing development work");
    definition.SetOpenCodeProfile("test/model", "Recover existing results only", null);
    var block = definition.Blocks[0];
    block.UpdateStageTitle(block.Stages[0].Id, "Development fixture");
    var reviewStage = block.AddStage("Review fixture", "Ask for review of completed work");
    var replacement = Definition.Create("Replacement", "Do not execute a superseded Stage");
    replacement.SetOpenCodeProfile("test/model", "Test replacement", null);
    var project = Project.Create("Late recovery fixture", root);
    var tasks = new Dictionary<string, ProjectTask>();
    var originals = new Dictionary<string, (Guid RunId, Guid ExecutionId, string Session)>();
    foreach (var mode in new[] { "initial", "resumed", "reformulated", "work-completed", "format-ack-lost", "format-completed", "format-interrupted", "format-invalid", "progress-result", "split-json", "trailing-prose", "invalid-final-schema", "invalid-final-json", "structured-result", "old-question-only", "foreign", "invalid-json", "invalid-result", "transport", "chat-error", "old-error", "foreign-error", "busy-recovery", "idle-recovery", "connection-failure", "http-timeout", "stop-race", "retry-race", "switch-race", "continuation-race", "already-auto", "idle-reformulation", "ws1012-work", "ws1012-format", "ws1012-saved", "ws1012-repeat", "ws1008", "ws1000-work", "ws1000-format", "ws1000-saved", "ws1000-repeat", "ws-unknown-saved" })
    {
        var task = project.CreateTask(mode, []);
        task.StartProcess(definition);
        var run = task.CurrentProcessRun!;
        if (mode is "resumed" or "reformulated" or "old-question-only" or "idle-reformulation")
        {
            task.CompleteCurrentProcessStage(new(null, null, "Need human input", "Initial question", null));
            if (mode is "reformulated" or "idle-reformulation") run.RequestUserPromptReformulation();
            else task.SubmitProcessUserResponse("Actual authorized answer");
        }
        var execution = run.CurrentStageExecution!;
        var session = "late_" + mode;
        run.SetOpenCodeChat(execution.Id, session, $"http://localhost:4096/session/{session}");
        var resume = run.CurrentStageResumeLogSequence;
        if (mode is not ("connection-failure" or "http-timeout" or "ws1012-work" or "ws1012-format" or "ws1000-work" or "ws1000-format"))
            run.BlockCurrentStage(mode == "ws1012-saved" ? "Ошибка в чате OpenCode: provider.transport: WebSocket closed with code 1012" :
                mode == "ws1000-saved" ? "Ошибка в чате OpenCode: provider.transport: WebSocket closed with code 1000" :
                mode == "ws-unknown-saved" ? "Previously unknown Stage failure" : ProcessRun.OpenCodeStageRequestTimedOutError);
        if (mode is "already-auto" or "ws1012-repeat" or "ws1000-repeat")
        {
            run.AutomaticallyContinueIdleStage(false);
            run.BlockCurrentStage(ProcessRun.OpenCodeStageAutoContinuationIdleError);
            resume = run.CurrentStageResumeLogSequence;
        }
        transport.Seed(session, execution.Id, resume, mode == "already-auto" ? "idle-recovery" : mode == "idle-reformulation" ? "old-question-only" : mode);
        tasks[mode] = task; originals[mode] = (run.Id, execution.Id, session);
    }
    Check(!await client.IsStageWorkCompletedAsync("late_format-interrupted", root,
        originals["format-interrupted"].ExecutionId, null, CancellationToken.None),
        "Completed work revived an already-submitted, interrupted formatting request.");
    transport.Unavailable["late_transport"] = true;
    transport.Unavailable["late_connection-failure"] = true;
    transport.TimeoutRequests["late_http-timeout"] = true;
    transport.Unavailable["late_idle-recovery"] = true;
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        await definitions.AddAsync(definition, CancellationToken.None); await definitions.AddAsync(replacement, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        foreach (var task in tasks.Values) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
    }
    foreach (var mode in new[] { "stop-race", "retry-race", "switch-race", "continuation-race" })
    {
        transport.BeforeRead["late_" + mode] = async () =>
        {
            await using var scope = services.CreateAsyncScope();
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var task = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!
                .Tasks.Single(item => item.Id == tasks[mode].Id);
            var run = (await runs.GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
            task.RestoreProcessRun(run);
            if (mode is "stop-race" or "switch-race")
            {
                run.RequestStop(); run.RecordStopResult(null);
                await runs.SaveAsync(task.Id, run, CancellationToken.None);
                if (mode == "switch-race")
                {
                    task.ChangeProcess(replacement.CaptureSnapshot());
                    task.CurrentProcessRun!.BlockCurrentStage("User replacement remains blocked");
                    await runs.ReplaceAsync(task.Id, run.Id, task.CurrentProcessRun, CancellationToken.None);
                }
            }
            else if (mode == "retry-race")
            {
                run.RetryBlockedStage(); run.BlockCurrentStage("User retry superseded the original execution");
                await runs.SaveAsync(task.Id, run, CancellationToken.None);
            }
            else
            {
                Check(run.ResumeRecoverableStageWait(run.CurrentStageExecutionId!.Value, originals[mode].Session), "Fixture could not resume its old timeout.");
                task.CompleteCurrentProcessStage(new(null, null, "New question", "New authorized continuation", null));
                task.SubmitProcessUserResponse("A newer authorized answer");
                run.BlockCurrentStage(ProcessRun.OpenCodeStageRequestTimedOutError);
                await runs.SaveAsync(task.Id, run, CancellationToken.None);
            }
        };
    }
    using var workerHttp = new HttpClient(transport, disposeHandler: false);
    var workerClient = new OpenCodeSessionClient(workerHttp, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 1 }));
    using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), workerClient,
        services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(CancellationToken.None);
    try
    {
        foreach (var mode in new[] { "initial", "resumed", "reformulated", "work-completed", "format-ack-lost", "format-completed", "progress-result", "split-json", "structured-result", "old-error", "foreign-error" }) await Until(async () => (await Read(mode)).Status == ProcessRunStatus.WaitingForUser);
        await Until(async () => (await Read("busy-recovery")).Status == ProcessRunStatus.Running);
        transport.FinishBusyRecovery = true;
        await Until(async () => (await Read("busy-recovery")).Status == ProcessRunStatus.WaitingForUser);
        await Until(async () => (await Read("connection-failure")).Status == ProcessRunStatus.Blocked);
        Check((await Read("connection-failure")).Error!.Contains("состояние чата неизвестно"), "A connection failure was described as a chat error.");
        transport.Unavailable["late_connection-failure"] = false;
        await Until(async () => (await Read("connection-failure")).Status == ProcessRunStatus.WaitingForUser);
        await Until(async () => (await Read("http-timeout")).Status == ProcessRunStatus.Blocked);
        Check((await Read("http-timeout")).Error == ProcessRun.OpenCodeStageConnectionUnavailableError, "An HTTP timeout was described as an idle/chat failure.");
        transport.TimeoutRequests["late_http-timeout"] = false;
        await Until(async () => (await Read("http-timeout")).Status == ProcessRunStatus.WaitingForUser);
        await Until(async () => (await Read("chat-error")).Status == ProcessRunStatus.WaitingForUser);
        var failedChat = await Read("chat-error");
        Check(failedChat.TaskLog.Single(entry => entry.Kind == ProcessRunLogEntryKind.StageAutoContinuationRequested).Text.Contains("Quota exhausted") &&
            transport.ModelPosts.GetValueOrDefault("late_chat-error") == 1, "A provider failure lost its diagnosis or did not continue once.");
        await Until(() => Task.FromResult(transport.ReadCounts.GetValueOrDefault("late_transport") > 0));
        await Until(async () => (await Read("transport")).Error == ProcessRun.OpenCodeStageConnectionUnavailableError);
        Check((await Read("transport")).CanCollectLateStageResult, "Temporary transport failure destroyed recoverability.");
        transport.Unavailable["late_transport"] = false;
        await Until(async () => (await Read("transport")).Status == ProcessRunStatus.WaitingForUser);
        await Until(async () => (await Read("idle-recovery")).Error == ProcessRun.OpenCodeStageConnectionUnavailableError);
        transport.Unavailable["late_idle-recovery"] = false;
        await Until(async () => (await Read("idle-recovery")).Status == ProcessRunStatus.WaitingForUser);
        var idleRun = await Read("idle-recovery");
        Check(idleRun.Id == originals["idle-recovery"].RunId && idleRun.StageExecutions.Single().Id == originals["idle-recovery"].ExecutionId &&
             idleRun.CurrentStageExecution!.OpenCodeChat!.SessionId == originals["idle-recovery"].Session &&
             idleRun.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.StageAutoContinuationRequested) == 1 &&
             transport.ModelPosts.GetValueOrDefault("late_idle-recovery") == 1, "Reconnected idle chat did not automatically continue exactly once in its original execution/chat.");
        var alreadyAuto = await Read("already-auto");
        Check(alreadyAuto.Error == ProcessRun.OpenCodeStageAutoContinuationIdleError && !alreadyAuto.CanAutomaticallyContinueIdleStage &&
            transport.ModelPosts.GetValueOrDefault("late_already-auto") == 0, "Reloaded automatic-recovery intent caused another prompt/retry loop.");
        await Until(async () => (await Read("idle-reformulation")).Status == ProcessRunStatus.WaitingForUser);
        Check((await Read("idle-reformulation")).TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.StageAutoResultRequested) == 1 &&
            transport.ModelPosts.GetValueOrDefault("late_idle-reformulation") == 1 && transport.WorkPosts.GetValueOrDefault("late_idle-reformulation") == 0,
             "Idle question reformulation was incorrectly converted into permission to execute remaining work.");
        foreach (var mode in new[] { "ws1012-work", "ws1012-format", "ws1012-saved", "ws1000-work", "ws1000-format", "ws1000-saved", "ws1008", "ws-unknown-saved" })
        {
            await Until(async () => (await Read(mode)).Status == ProcessRunStatus.WaitingForUser);
            var recovered = await Read(mode);
            var formatting = mode.EndsWith("-format");
            var kind = formatting ? ProcessRunLogEntryKind.StageAutoResultRequested : ProcessRunLogEntryKind.StageAutoContinuationRequested;
            Check(recovered.Id == originals[mode].RunId && recovered.StageExecutions.Single().Id == originals[mode].ExecutionId &&
                recovered.CurrentStageExecution!.OpenCodeChat!.SessionId == originals[mode].Session && recovered.Error is null &&
                recovered.TaskLog.Count(entry => entry.Kind == kind) == 1 && transport.ModelPosts.GetValueOrDefault("late_" + mode) == 1 &&
                transport.WorkPosts.GetValueOrDefault("late_" + mode) == (formatting ? 0 : 1),
                "General recovery changed identity, repeated work/formatting or failed to persist one automatic intent: " + mode);
        }
        foreach (var mode in new[] { "ws1012-repeat", "ws1000-repeat" })
        {
            await Until(async () => (await Read(mode)).Error?.Contains("WebSocket closed") == true);
            var repeated = await Read(mode);
            Check(transport.ModelPosts.GetValueOrDefault("late_" + mode) == 0 && !repeated.CanAutomaticallyContinueIdleStage && repeated.CanRequestStageResult,
                "A repeated transport failure looped or disabled manual continuation.");
        }
        Console.WriteLine("PASS: arbitrary saved errors, quota and WebSocket 1000/1008/1012 continue in the same execution/chat once; formatting stays result-only; repeated failures retain manual continuation.");
        var readTimes = transport.ReadTimes["late_transport"].ToArray();
        Check(readTimes.Length >= 2 && readTimes.Zip(readTimes.Skip(1)).All(pair => pair.Second - pair.First >= TimeSpan.FromSeconds(4.5)),
            "Late-result polling was not throttled.");
        foreach (var mode in new[] { "initial", "resumed", "reformulated", "work-completed", "format-ack-lost", "format-completed", "progress-result", "split-json", "structured-result", "transport", "old-error", "foreign-error", "busy-recovery", "connection-failure", "http-timeout" })
        {
            var run = await Read(mode);
            Check(run.Id == originals[mode].RunId && run.StageExecutions.Count == 2 && run.StageExecutions[0].Id == originals[mode].ExecutionId &&
                  run.CurrentStageId == reviewStage.Id && run.TaskLog.Count(entry => entry.Text == "Recovered " + mode) == 1,
                "Recovery reran development or did not apply its final result exactly once.");
            Check(transport.ModelPosts.GetValueOrDefault(originals[mode].Session) == (mode is "work-completed" or "format-ack-lost" ? 1 : 0),
                "Late collection resubmitted work or duplicated its formatting request.");
        }
        await Until(async () => (await Read("stop-race")).Status == ProcessRunStatus.Stopped);
        await Until(async () => (await Read("retry-race")).CurrentStageExecutionId != originals["retry-race"].ExecutionId);
        await Until(async () => (await Read("switch-race")).Id != originals["switch-race"].RunId);
        await Until(async () => (await Read("continuation-race")).CurrentStageResumeLogSequence is not null);
        foreach (var mode in new[] { "stop-race", "retry-race", "switch-race", "continuation-race", "old-question-only", "foreign" })
            Check((await Read(mode)).TaskLog.All(entry => entry.Text != "Recovered " + mode), "A stale/foreign/older-turn result was applied.");
        foreach (var mode in new[] { "invalid-json", "invalid-result", "trailing-prose", "invalid-final-schema", "invalid-final-json" })
        {
            await Until(async () => (await Read(mode)).Status == ProcessRunStatus.WaitingForUser);
            var run = await Read(mode);
            Check(run.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.StageAutoResultRequested) == 1 && run.StageExecutions.Count == 1 &&
                transport.WorkPosts.GetValueOrDefault("late_" + mode) == 0, "Invalid output bypassed validation or reran work instead of correcting JSON once.");
            if (mode is "invalid-json" or "invalid-final-json" or "trailing-prose")
            {
                var diagnosis = run.TaskLog.Single(entry => entry.Kind == ProcessRunLogEntryKind.StageAutoResultRequested).Text;
                Check(diagnosis.Contains("malformed Stage JSON") && diagnosis.Contains("exactly one JSON object") &&
                    diagnosis.Contains("Byte position:") && !diagnosis.Contains(ProcessRun.OpenCodeStageExecutionFailedError),
                    "Malformed JSON lost its actionable syntax diagnosis in the durable correction intent.");
                Check(transport.FormattingDiagnoses.GetValueOrDefault("late_" + mode)?.Contains(diagnosis[(diagnosis.IndexOf("Ошибка предыдущей попытки: ") + "Ошибка предыдущей попытки: ".Length)..]) == true,
                    "The agent did not receive the saved syntax diagnosis before correcting JSON.");
            }
        }
        await Until(async () => (await Read("format-invalid")).Status == ProcessRunStatus.Blocked && !(await Read("format-invalid")).CanAutomaticallyContinueIdleStage);
        Check(transport.ModelPosts.GetValueOrDefault("late_format-invalid") == 2, "Malformed formatting output did not get exactly one correction or started a repair loop.");
        await Until(async () => (await Read("format-interrupted")).Status == ProcessRunStatus.WaitingForUser);
        var interrupted = await Read("format-interrupted");
        Check(interrupted.StageExecutions.Single().Id == originals["format-interrupted"].ExecutionId &&
             interrupted.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.StageAutoResultRequested) == 1 &&
             transport.ModelPosts.GetValueOrDefault("late_format-interrupted") == 1 && transport.AutoFormattingWithoutWork,
             "Idle interrupted formatting did not automatically request JSON-only in the original execution.");
        transport.CompleteFormatting("late_format-interrupted", originals["format-interrupted"].ExecutionId);
        var recoveredFormatting = await Read("format-interrupted");
        Check(recoveredFormatting.Id == originals["format-interrupted"].RunId &&
             recoveredFormatting.StageExecutions[0].Id == originals["format-interrupted"].ExecutionId &&
             recoveredFormatting.TaskLog.All(entry => entry.Text != "Recovered formatting") &&
             transport.ModelPosts.GetValueOrDefault("late_format-interrupted") == 1,
             "A superseded formatting answer was applied after the correlated automatic recovery.");
        Console.WriteLine("PASS: idle work automatically continues in its original chat/execution; interrupted formatting automatically requests JSON-only; persisted intent prevents duplicate retry loops and superseded answers.");
        Console.WriteLine("PASS: final JSON after a separate progress part, split JSON and structured precedence; invalid final text/schema/JSON stay blocked. Busy/retry/human and retried provider failures keep waiting; terminal chat errors preserve name/message/HTTP code; idle missing output and connection/HTTP timeouts are distinguished; original active chats resume and late results apply once without model reruns; old/foreign errors and stop/retry/switch/continuation/invalid-output guards pass.");
    }
    finally { await worker.StopAsync(CancellationToken.None); }

    async Task<ProcessRun> Read(string mode)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(tasks[mode].Id, CancellationToken.None))!;
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> predicate)
{
    var clock = Stopwatch.StartNew();
    while (!await predicate()) { if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Late result fixture did not reach its expected state."); await Task.Delay(30); }
}

sealed class LateTransport(string root) : HttpMessageHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly ConcurrentDictionary<string, Stopwatch> direct = new();
    private readonly ConcurrentDictionary<string, string> directPrompts = new();
    public ConcurrentDictionary<string, int> ModelPosts { get; } = new();
    public ConcurrentDictionary<string, int> WorkPosts { get; } = new();
    public ConcurrentDictionary<string, string> FormattingDiagnoses { get; } = new();
    public ConcurrentDictionary<string, int> ReadCounts { get; } = new();
    public ConcurrentDictionary<string, ConcurrentQueue<TimeSpan>> ReadTimes { get; } = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    public ConcurrentDictionary<string, bool> Unavailable { get; } = new();
    public ConcurrentDictionary<string, bool> TimeoutRequests { get; } = new();
    public ConcurrentDictionary<string, Func<Task>> BeforeRead { get; } = new();
    public bool FinishBusyRecovery { get; set; }
    public bool AutoFormattingWithoutWork { get; private set; }
    private bool busyResultAdded;
    public void Seed(string session, Guid execution, int? resume, string mode)
    {
        if (mode.StartsWith("ws", StringComparison.Ordinal))
        {
            var work = OpenCodeSessionClient.StageWorkMessageId(execution, resume);
            var turns = new List<object> { User(work) };
            var closeCode = mode.StartsWith("ws1000") ? 1000 : mode == "ws1008" ? 1008 : 1012;
            if (mode.EndsWith("-format"))
            {
                turns.Add(RawAnswer(work, "Работа уже выполнена."));
                var format = OpenCodeSessionClient.StageResultMessageId(execution, resume);
                turns.Add(User(format));
                turns.Add(TransportError(format, closeCode));
            }
            else turns.Add(TransportError(work, closeCode));
            messages[session] = turns;
            return;
        }
        if (mode is "work-completed" or "format-ack-lost" or "format-completed" or "format-interrupted" or "format-invalid")
        {
            var work = OpenCodeSessionClient.StageWorkMessageId(execution, resume);
            var format = OpenCodeSessionClient.StageResultMessageId(execution, resume);
            var turns = new List<object> { User(work), RawAnswer(work, "Обычная работа закончена. Проверки уже выполнены.") };
            if (mode == "format-completed")
            {
                turns.Add(User(format));
                turns.Add(Answer(format, new(null, null, null, "Recovered " + mode, null)));
            }
            if (mode == "format-interrupted")
            {
                turns.Add(User(format));
                turns.Add(new { info = new { role = "assistant", parentID = format, time = new { created = 1 } },
                    parts = new[] { new { type = "text", text = "" } } });
            }
            messages[session] = turns;
            return;
        }
        var initial = OpenCodeSessionClient.InitialStagePromptMessageId(execution);
        var expected = resume is { } sequence ? OpenCodeSessionClient.ResumeStagePromptMessageId(execution, sequence) : initial;
        var list = new List<object> { User(initial) };
        if (mode is "old-error" or "chat-error") list.Add(Error(expected));
        if (resume.HasValue)
        {
            list.Add(Answer(initial, new ProcessStageResult(null, null, "Old completed question", "Old question", null)));
            list.Add(User(expected));
        }
        if (mode is not ("old-question-only" or "chat-error" or "busy-recovery" or "idle-recovery"))
        {
            var result = new ProcessStageResult(null, null, null, "Recovered " + mode, null)
                { WorkingDirectory = mode == "invalid-result" ? "relative/path" : null };
            var json = JsonSerializer.Serialize(result, Options);
            list.Add(mode switch
            {
                "progress-result" => RawAnswer(expected, "Проверка интерфейса завершена; результаты сохранены.", json, " "),
                "split-json" => RawAnswer(expected, json[..(json.IndexOf(',') + 1)], json[(json.IndexOf(',') + 1)..]),
                "trailing-prose" => RawAnswer(expected, json, "Additional prose is not a Stage result."),
                "invalid-final-schema" => RawAnswer(expected, "Checks completed.", "{\"conclusion\":\"Not a complete Stage result\"}"),
                "invalid-final-json" => RawAnswer(expected, "Checks completed.", json + "\"}"),
                "structured-result" => new { info = new { role = "assistant", parentID = expected, finish = "stop", time = new { completed = 1 }, structured = result }, parts = new[] { new { type = "text", text = "Not JSON; structured result takes precedence." } } },
                "invalid-json" => RawAnswer(expected, "not valid JSON"),
                _ => Answer(mode == "foreign" ? "unrelated-manual-turn" : expected, result),
            });
        }
        if (mode == "foreign-error") list.Add(Error("unrelated-manual-turn"));
        messages[session] = list;
    }
    public void CompleteFormatting(string session, Guid execution)
    {
        lock (messages[session]) messages[session].Add(Answer(OpenCodeSessionClient.StageResultMessageId(execution, null),
            new(null, null, null, "Recovered formatting", null)));
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/permission") return Json(Array.Empty<object>());
        if (path == "/question") return Json(direct.TryGetValue("direct_human", out var human) && human.Elapsed.TotalSeconds < 2.5
            ? new object[] { new { id = "que_wait", sessionID = "direct_human", questions = Array.Empty<object>() } } : Array.Empty<object>());
        if (path == "/session/status") return Json(direct.Keys.Where(id => id is "direct_busy" or "direct_retry" or "direct_retry-error" && direct[id].Elapsed.TotalSeconds < 3.2)
            .Append("late_busy-recovery").ToDictionary(id => id, id => new { type = id.Contains("retry") ? "retry" : "busy" }));
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            var id = "review_" + Guid.NewGuid().ToString("N"); messages[id] = [];
            return Json(new { id, directory = root });
        }
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get)
        {
            if (session == "direct_hung_read") await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            ReadCounts.AddOrUpdate(session, 1, (_, value) => value + 1);
            ReadTimes.GetOrAdd(session, _ => new()).Enqueue(clock.Elapsed);
            if (BeforeRead.TryRemove(session, out var hook)) await hook();
            if (Unavailable.GetValueOrDefault(session)) return new(HttpStatusCode.ServiceUnavailable);
            if (TimeoutRequests.GetValueOrDefault(session)) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            if (session.StartsWith("direct_"))
            {
                if (!direct.TryGetValue(session, out var clock)) return Json(Array.Empty<object>());
                var prompt = directPrompts[session];
                if (session == "direct_error") return Json(new[] { User(prompt), Error(prompt) });
                if (session == "direct_retry-error" && clock.Elapsed.TotalSeconds < 3.2) return Json(new[] { User(prompt), Error(prompt) });
                return Json(session != "direct_idle" && clock.Elapsed.TotalSeconds >= 3.2
                    ? new[] { User(prompt), prompt.EndsWith("_work") && session != "direct_valid-work"
                        ? RawAnswer(prompt, "Обычный ответ после завершения работы, без JSON.")
                        : Answer(prompt, new(null, null, null, "Direct completed", null)) }
                    : new[] { User(prompt) });
            }
            lock (messages[session])
            {
                if (session == "late_busy-recovery" && FinishBusyRecovery && !busyResultAdded)
                {
                    busyResultAdded = true;
                    var prompt = JsonSerializer.SerializeToElement(messages[session][0]).GetProperty("info").GetProperty("id").GetString()!;
                    messages[session].Add(Answer(prompt, new(null, null, null, "Recovered busy-recovery", null)));
                }
                return Json(messages[session].ToArray());
            }
        }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/prompt_async") || path.EndsWith("/message")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var id = document.RootElement.GetProperty("messageID").GetString()!;
            if (path.EndsWith("/prompt_async"))
            {
                var system = document.RootElement.GetProperty("system").GetString()!;
                if (id.EndsWith("_work") && session.StartsWith("direct_"))
                {
                    if (!system.StartsWith("Test") || system.Contains("TodoGraph Stage result contract") ||
                        document.RootElement.GetProperty("parts")[0].GetProperty("text").GetString() != "Work\n\nResult conditions and authoritative metadata:\n")
                        throw new InvalidOperationException("Ordinary work was warned about JSON/future formatting.");
                }
                if (id.EndsWith("_result") && (!system.Contains("TodoGraph Stage result contract") ||
                    !document.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!.Contains("Do not use tools")))
                    throw new InvalidOperationException("Formatting request lost its contract or side-effect restriction.");
                ModelPosts.AddOrUpdate(session, 1, (_, value) => value + 1);
                if (id.EndsWith("_result")) FormattingDiagnoses[session] = document.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
                if (id.EndsWith("_work")) WorkPosts.AddOrUpdate(session, 1, (_, value) => value + 1);
                if (session is "late_ws1012-work" or "late_ws1012-saved" or "late_ws1000-work" or "late_ws1000-saved")
                {
                    var text = document.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
                    if (!text.Contains("Automatic continuation after confirmed chat inactivity") || !text.Contains("в пределах уже выданных разрешений"))
                        throw new InvalidOperationException("Transport recovery lost the existing continuation authority restrictions.");
                }
                if (session == "late_format-interrupted")
                    AutoFormattingWithoutWork = id.EndsWith("_result") && system.Contains("formatting only") &&
                        document.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!.Contains("Do not use tools");
                if (session.StartsWith("direct_")) { directPrompts[session] = id; direct[session] = Stopwatch.StartNew(); }
                else if (session is "late_work-completed" or "late_format-ack-lost" or "late_format-invalid")
                {
                    if (!id.EndsWith("_result")) throw new InvalidOperationException("Recovery repeated ordinary work.");
                    lock (messages[session])
                    {
                        messages[session].Add(User(id));
                        messages[session].Add(session == "late_format-invalid" ? RawAnswer(id, "Still not JSON")
                            : Answer(id, new(null, null, null, "Recovered " + session[5..], null)));
                    }
                    if (session == "late_format-ack-lost") return new(HttpStatusCode.ServiceUnavailable);
                }
                else { lock (messages[session]) { messages[session].Add(User(id)); messages[session].Add(Answer(id, new(null, null, "Review completed work", "Review ready", null))); } }
            }
            else { lock (messages[session]) messages[session].Add(User(id)); }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected late fixture call: {request.Method} {path}");
    }
    private static object User(string id) => new { info = new { id, role = "user" }, parts = Array.Empty<object>() };
    private static object Error(string parent) => new { info = new { role = "assistant", parentID = parent, time = new { completed = 1 }, error = new { name = "APIError", data = new { message = "Quota exhausted", statusCode = 429 } } }, parts = Array.Empty<object>() };
    private static object TransportError(string parent, int code = 1012) => new { info = new { role = "assistant", parentID = parent, time = new { completed = 1 }, error = new { name = "provider.transport", data = new { message = $"WebSocket closed with code {code}" } } }, parts = Array.Empty<object>() };
    private static object Answer(string parent, ProcessStageResult result) => RawAnswer(parent, JsonSerializer.Serialize(result, Options));
    private static object RawAnswer(string parent, params string[] texts) => new { info = new { id = "answer_" + parent, role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } },
        parts = texts.Select(text => new { type = "text", text }).ToArray() };
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, Options), Encoding.UTF8, "application/json") };
}
