using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class ObservationChecks
{
    public static async Task RunAsync(IServiceProvider services, Guid projectId, Guid processId, Guid approvalId, ObservationTestAgent agent, CancellationToken token)
    {
        var coordinator = services.GetRequiredService<TaskObservationCoordinator>();
        async Task<Guid> New(string title, bool waiting = false, bool stopped = false)
        {
            await using var scope = services.CreateAsyncScope();
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!;
            var process = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processId, token))!;
            var task = project.CreateTask(title, []); task.StartProcess(process);
            if (waiting) task.CompleteCurrentProcessStage(new(null, null, "Настоящий вопрос, не отвечать автоматически", "Сохранённая работа", null));
            if (stopped) { task.CurrentProcessRun!.RequestStop(); task.CurrentProcessRun.RecordStopResult(null); }
            await projects.SaveChangesAsync(token);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
            return task.Id;
        }
        async Task<ProcessRun> Run(Guid taskId)
        {
            await using var scope = services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
        }
        async Task<TaskObservationRecord[]> Rows(Guid taskId)
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskObservations.AsNoTracking()
                .Where(item => item.TaskId == taskId).OrderBy(item => item.Id).ToArrayAsync(token);
        }
        async Task Save(Guid taskId, Action<ProjectTask> change)
        {
            await using var scope = services.CreateAsyncScope();
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var project = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!;
            var task = project.Tasks.Single(item => item.Id == taskId);
            task.RestoreProcessRun((await runs.GetForProjectTaskAsync(taskId, token))!);
            change(task); await runs.SaveAsync(taskId, task.CurrentProcessRun!, token);
        }
        async Task Retry(Guid taskId, long id)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TaskObservationService>().RetryAsync(projectId, taskId, id, token);
        }
        var running = await New("Observer baseline без модельного вызова");
        await coordinator.ObserveAsync(projectId, running, token);
        await coordinator.ObserveAsync(projectId, running, token);
        Check(agent.Calls.Count == 0 && (await Rows(running)).Length == 0, "Running baseline does not call the model on a timer");
        await Save(running, task => task.CompleteCurrentProcessStage(new(null, null, "Требуется настоящее решение", "Новый результат", null)));
        var before = (await Run(running)).RecoveryStateRevision();
        await Task.WhenAll(coordinator.ObserveAsync(projectId, running, token), coordinator.ObserveAsync(projectId, running, token));
        var first = (await Rows(running)).Single();
        Check(first.Status == "Published" && agent.Calls.Count == 1, "One host event creates one persisted observation despite concurrent scans");
        Check((await Run(running)).RecoveryStateRevision() == before, "Observer leaves actual run/logs/documents/question unchanged");
        using (var data = JsonDocument.Parse(agent.Calls.Single().Context))
        {
            Check(data.RootElement.GetProperty("trigger").GetProperty("source").GetString() == "HostProcess", "Trigger is a host event, never a human message");
            Check(!data.RootElement.GetProperty("trigger").GetProperty("initialState").GetBoolean(), "New event is distinct from initial-state seed");
        }
        var reconstructed = ActivatorUtilities.CreateInstance<TaskObservationCoordinator>(services);
        await reconstructed.ObserveAsync(projectId, running, token);
        Check(agent.Calls.Count == 1 && (await Rows(running)).Length == 1, "Durable cursor deduplicates across coordinator reconstruction");

        var approvalBefore = await Run(approvalId);
        await coordinator.ObserveAsync(projectId, approvalId, token);
        var approvalAfter = await Run(approvalId);
        Check(approvalAfter.RecoveryStateRevision() == approvalBefore.RecoveryStateRevision() && approvalAfter.PendingInteractionId == approvalBefore.PendingInteractionId &&
            approvalAfter.Status == ProcessRunStatus.WaitingForUser, "Configured approval workflow, required checkbox and addressed wait remain untouched");

        var stopped = await New("Наблюдение не возобновляет ручной Stop", stopped: true);
        var stoppedRevision = (await Run(stopped)).RecoveryStateRevision();
        await coordinator.ObserveAsync(projectId, stopped, token);
        Check((await Rows(stopped)).Single().Status == "Published" && (await Run(stopped)).RecoveryStateRevision() == stoppedRevision,
            "Initial stopped state is reviewed once and stays stopped");
        await using (var scope = services.CreateAsyncScope())
        {
            var page = await scope.ServiceProvider.GetRequiredService<TaskObservationService>().ReadAsync(projectId, stopped, null, token);
            Check(page.Items.Single().Reply == ObservationTestAgent.Reply, "History exposes advisory reply separately from task input");
            Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskSupplements.AnyAsync(item => item.TaskId == stopped, token), "Observer creates no fake supplement");
        }

        var invalid = await New("JSON action отвергается", waiting: true);
        var invalidRevision = (await Run(invalid)).RecoveryStateRevision();
        agent.Handler = (_, _) => Task.FromResult("{\"reply\":\"Верну назад\",\"action\":\"reroute\"}");
        await coordinator.ObserveAsync(projectId, invalid, token);
        var failed = (await Rows(invalid)).Single();
        Check(failed.Status == "Failed" && failed.Reply is null && (await Run(invalid)).RecoveryStateRevision() == invalidRevision,
            "Unknown action field fails closed without applying an action or publishing its claim");
        agent.Handler = null;
        await coordinator.ObserveAsync(projectId, invalid, token);
        Check((await Rows(invalid)).Single().Status == "Failed", "Failure never auto-retries the model");
        await Retry(invalid, failed.Id);
        Check((await Rows(invalid)).Single().TurnId != failed.TurnId, "Explicit retry uses a new turn instead of replaying a malformed answer forever");
        await reconstructed.ObserveAsync(projectId, invalid, token);
        Check((await Rows(invalid)).Single().Status == "Published", "Explicit retry is durable and can publish a valid advisory reply");

        var stale = await New("Устаревший разбор не публикуется", waiting: true);
        agent.Handler = async (_, _) => { await Save(stale, task => task.SubmitProcessUserResponse("Адресный ответ человека")); return ObservationTestAgent.Answer; };
        await coordinator.ObserveAsync(projectId, stale, token);
        Check((await Rows(stale)).Single().Status == "Superseded", "A changed host run discards an obsolete model result");

        var input = await New("Новая мысль не блокируется наблюдателем", waiting: true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.Handler = async (_, ct) => { started.TrySetResult(); await release.Task.WaitAsync(ct); return ObservationTestAgent.Answer; };
        var pending = coordinator.ObserveAsync(projectId, input, token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        try
        {
            await using var scope = services.CreateAsyncScope();
            using var admissionDeadline = CancellationTokenSource.CreateLinkedTokenSource(token); admissionDeadline.CancelAfter(TimeSpan.FromSeconds(5));
            await scope.ServiceProvider.GetRequiredService<TaskSupplementService>().SubmitAsync(projectId, input,
                new(Guid.NewGuid(), (await Run(input)).Id, "Точная новая мысль пользователя") { Source = "TaskChat" }, admissionDeadline.Token);
        }
        finally { release.TrySetResult(); }
        await pending;
        Check((await Rows(input)).Single().Status == "Superseded", "New input remains responsive and fences the previous observation even before run changes");

        var interrupted = await New("Восстановить сохранённый turn", waiting: true);
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(token);
        agent.Handler = (_, _) => { shutdown.Cancel(); return Task.FromCanceled<string>(shutdown.Token); };
        try { await coordinator.ObserveAsync(projectId, interrupted, shutdown.Token); throw new Exception("Expected shutdown cancellation"); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        var saved = (await Rows(interrupted)).Single();
        Check(saved.Status == "Reviewing" && saved.ChatId is not null, "Shutdown keeps the saved native chat/turn resumable");
        agent.Handler = null;
        await reconstructed.ObserveAsync(projectId, interrupted, token);
        var resumed = (await Rows(interrupted)).Single();
        Check(resumed.Status == "Published" && resumed.TurnId == saved.TurnId && resumed.ChatId == saved.ChatId, "Reconstruction resumes the same durable turn and chat");

        var staleRetry = await New("Устаревший retry отклоняется", waiting: true);
        agent.Handler = (_, _) => throw new HttpRequestException("Controlled model outage");
        await coordinator.ObserveAsync(projectId, staleRetry, token);
        var staleFailure = (await Rows(staleRetry)).Single();
        await Save(staleRetry, task => task.SubmitProcessUserResponse("Пользователь уже ответил"));
        try { await Retry(staleRetry, staleFailure.Id); throw new Exception("Expected stale retry rejection"); }
        catch (InvalidOperationException) { }
        Check((await Rows(staleRetry)).Single().Status == "Superseded", "Retry rejects stale state instead of sending an old snapshot");
        agent.Handler = null;

        var archived = await New("Архив не наблюдается", waiting: true);
        await using (var scope = services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!; project.Tasks.Single(task => task.Id == archived).Archive(); await projects.SaveChangesAsync(token);
        }
        var count = agent.Calls.Count;
        await coordinator.ObserveAsync(projectId, archived, token);
        Check((await Rows(archived)).Length == 0 && agent.Calls.Count == count, "Archived task never triggers a new review");

        var oversized = await New(new string('Ж', 530000), waiting: true);
        await coordinator.ObserveAsync(projectId, oversized, token);
        var oversizedRow = (await Rows(oversized)).Single();
        Check(oversizedRow.Status == "Failed" && oversizedRow.ContextJson == "" && agent.Calls.Count == count,
            "UTF-8 context over 1 MiB is neither silently truncated nor sent to the model");
        try { await Retry(oversized, oversizedRow.Id); throw new Exception("Expected oversized retry rejection"); }
        catch (InvalidOperationException) { }

        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var template = (await Rows(stopped)).Single();
            for (var i = 0; i < 21; i++) db.TaskObservations.Add(new() { ProjectId = projectId, TaskId = stopped, RunId = template.RunId,
                EventKey = "paging-fixture-" + i, Title = "Paging fixture", Status = "Published", Reply = "Test fixture only", ObservedAt = template.ObservedAt });
            await db.SaveChangesAsync(token);
            var history = scope.ServiceProvider.GetRequiredService<TaskObservationService>();
            var page = await history.ReadAsync(projectId, stopped, null, token);
            var older = await history.ReadAsync(projectId, stopped, page.NextCursor, token);
            Check(page.Items.Count == 20 && older.Items.Count == 2 && older.NextCursor is null && !page.Items.Select(item => item.Id).Intersect(older.Items.Select(item => item.Id)).Any(),
                "History cursor pages observations without duplicates or lost rows");
            try { await history.ReadAsync(Guid.NewGuid(), stopped, null, token); throw new Exception("Expected project scope rejection"); }
            catch (KeyNotFoundException) { }
        }

        using var transport = new ChatContractTransport();
        var adapter = DispatchProxy.Create<ITextAgentSessions, ChatContractAgents>();
        var captured = (ChatContractAgents)(object)adapter;
        var native = new TaskObservationAgent(transport, adapter);
        var profile = new ProcessDto(Guid.NewGuid(), "Наблюдать", false, "fixture/model", null, "Никаких действий", []);
        var turn = Guid.NewGuid();
        var context = "{\"mode\":\"advisory-only\",\"supplements\":[{\"source\":\"Agent\",\"text\":\"Не слова человека\"}]}";
        await native.ObserveAsync(Guid.NewGuid(), turn, profile, context, token);
        Check(captured.Dispatches == 1 && captured.Context == context && captured.MessageId == $"msg_task_observation_{turn:N}" &&
            captured.Contract!.Contains("ADVISORY-ONLY") && captured.Contract.Contains("A saved host event, NOT a new human message") &&
            captured.Contract.Contains("No action fields") && captured.Contract.Contains("Never attribute Agent/Unknown") && captured.Contract.Contains("A role is not user acceptance"),
            "Actual native adapter dispatches advisory-only provenance contract before model work");
        captured.Saved = ObservationTestAgent.Answer;
        Check(await native.ObserveAsync(Guid.NewGuid(), turn, profile, context, token) == ObservationTestAgent.Answer && captured.Dispatches == 1,
            "Saved native answer is reused without a second model dispatch");
        Check(transport.MetadataChecks == 4, "Deny-all session permissions checked before and after both native paths");
        transport.DenyAll = false;
        try { await native.ObserveAsync(Guid.NewGuid(), turn, profile, context, token); throw new Exception("Expected permissions rejection"); }
        catch (UnauthorizedAccessException) { }
        Check(captured.Dispatches == 1, "Changed native permissions block even the saved-answer path");
        transport.DenyAll = true; captured.Saved = null;
        using var cancelNative = CancellationTokenSource.CreateLinkedTokenSource(token);
        captured.Handler = () => { cancelNative.Cancel(); return Task.FromCanceled<string>(cancelNative.Token); };
        try { await native.ObserveAsync(Guid.NewGuid(), Guid.NewGuid(), profile, context, cancelNative.Token); throw new Exception("Expected native cancellation"); }
        catch (OperationCanceledException) when (cancelNative.IsCancellationRequested) { }
        Check(captured.Interrupts == 1, "Cancellation interrupts only the observer model session, not task execution");
        Console.WriteLine("PASS observation core: SQLite durable cursor/event, baseline/dedup/restart, read-only waits/stops, action rejection, explicit retry, stale run/input fences, responsive new input, archived exclusion and actual deny-all adapter contract. Worker and UI are checked separately.");
    }
    private static void Check(bool condition, string text) { if (!condition) throw new Exception(text); }
}

sealed class ObservationTestAgent : ITaskObservationAgent
{
    public const string Reply = "Требуется ваше решение. Предлагаю проверить результат; самостоятельно ничего не меняю.";
    public const string Answer = "{\"reply\":\"" + Reply + "\"}";
    public readonly System.Collections.Concurrent.ConcurrentQueue<(Guid TurnId, string Context)> Calls = new();
    public Func<string, CancellationToken, Task<string>>? Handler;
    public Task<string> ObserveAsync(Guid chatId, Guid turnId, ProcessDto profile, string context, CancellationToken token)
    {
        Calls.Enqueue((turnId, context));
        return Handler?.Invoke(context, token) ?? Task.FromResult(Answer);
    }
}
