using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Development;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
        if (args.Contains("--native")) { await NativeCheck.RunAsync(args); return; }
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
        await using var fixture = new Fixture(); await fixture.Initialize(token);
        await UpgradeCheck.RunAsync(fixture.Root, token);

        var scheduled = await fixture.NewCase("existing-worker", token);
        var revision = (await fixture.RunState(scheduled, token)).RecoveryStateRevision();
        var id = await fixture.Queue(scheduled, "Stage", token);
        var row = await fixture.Row(id, token);
        Check(row.Model == "fixture/model" && row.ContextRevision is not null && row.Contract!.Contains("not the user's dialogue") &&
            row.Contract.Contains("not a runtime grant") && row.ContextJson!.Contains("Original Stage constraints"),
            "Pinned actual executor instructions/context include Stage boundaries and approval limits before work");
        Check(DevelopmentAssignmentDriver.MessageId(id, row.DispatchRequestId!.Value) != DevelopmentAssignmentDriver.MessageId(id, Guid.NewGuid()),
            "Durable prompt identity includes the dispatch UUID, not a database-local integer alone");
        Check((await fixture.Driver.QueueAsync(scheduled.ProjectId, scheduled.TaskId, id, row.DispatchRequestId!.Value, token)).Status == "Queued",
            "Exact dispatch request replay preserves the queued assignment");
        await Reject(() => fixture.Driver.QueueAsync(scheduled.ProjectId, scheduled.TaskId, id, Guid.NewGuid(), token), "A new dispatch ID cannot silently rerun admitted work");

        // The existing worker, not a newly introduced scheduler, dispatches the Stage assignment and holds for coordinator review.
        using (var worker = new OpenCodeProcessRunWorker(fixture.Services.GetRequiredService<IServiceScopeFactory>(), fixture.Native,
            fixture.Operations, NullLogger<OpenCodeProcessRunWorker>.Instance))
        {
            await worker.StartAsync(token);
            await Until(async () => (await fixture.Row(id, token)).State == "Completed", token);
            await worker.StopAsync(token);
        }
        row = await fixture.Row(id, token);
        Check(row.ExecutorChatId.HasValue && row.ResultJson!.Contains("Fixture executor") && row.SubmissionStarted && row.ChatCreationStarted,
            "Existing worker saves registered executor identity, submission fences and its linked result");
        Check((await fixture.RunState(scheduled, token)).RecoveryStateRevision() == revision &&
            await fixture.Driver.HoldsStageAsync(scheduled.TaskId, await fixture.RunState(scheduled, token), token),
            "Reported Stage result does not advance, approve or repeat the Stage while awaiting coordinator review");
        Check(((NativeProxy)(object)fixture.Native).StageCalls == 0, "Legacy executor not started in parallel or after a delegated Stage result");
        var payload = fixture.Backend.Payloads.First();
        Check(payload["permissions"] is null && payload["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph",
            "Executor native create inherits project policy without allow overrides and includes TodoGraph provenance");
        await fixture.Services.GetRequiredService<IChatSessions>().CreateAsync(new("Public deny-all unchanged", scheduled.Directory, null), token);
        Check(fixture.Backend.Payloads.Last()["permissions"]![0]!["effect"]!.GetValue<string>() == "deny", "Public chat creation still denies all tools");
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var page = await scope.ServiceProvider.GetRequiredService<TaskSupplementService>().ReadAsync(scheduled.ProjectId, scheduled.TaskId, null, token);
            Check(page.Items.Single().Text == "Fixture human instruction, not a native chat message." && page.Items.Single().Assignments.Single().Result?.Outcome == "Completed",
                "User-dialogue API exposes result beside its real source without rewriting input or inventing a user message");
        }

        var single = await fixture.NewCase("standalone", token); var before = (await fixture.RunState(single, token)).RecoveryStateRevision();
        var singleId = await fixture.Queue(single, "Standalone", token); await fixture.Run(single, token);
        Check((await fixture.Row(singleId, token)).State == "Completed" &&
            (await fixture.RunState(single, token)).RecoveryStateRevision() == before &&
            !await fixture.Driver.HoldsStageAsync(single.TaskId, await fixture.RunState(single, token), token),
            "Standalone work returns a result without pretending to own or complete the Stage");
        Check(!await fixture.Run(single, token), "Polling completed work never sends a second prompt");

        var competing = await fixture.NewCase("competing-polls", token); var competingId = await fixture.Queue(competing, "Standalone", token);
        var competingCalls = fixture.Agent.Calls.Count;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => fixture.Run(competing, token)));
        Check((await fixture.Row(competingId, token)).State == "Completed" && fixture.Agent.Calls.Count == competingCalls + 1,
            "Competing selections recheck durable state under the directory mutex and dispatch only once");

        var serial = await fixture.NewCase("serial-directory", token);
        var first = await fixture.Queue(serial, "Standalone", token); var second = await fixture.Queue(serial, "Standalone", token, true);
        var hold = fixture.Agent.Hold(first); var calls = fixture.Agent.Calls.Count;
        var firstWork = fixture.Run(serial, token); await fixture.Agent.WaitStarted(first, token);
        Check(await fixture.Run(serial, token, true) && fixture.Agent.Calls.Count == calls + 1,
            "Another task's assignment at the same directory waits instead of launching a second executor");
        using (var blocked = fixture.Services.GetRequiredService<DevelopmentWorktreeGate>().TryEnter(serial.Directory + Path.DirectorySeparatorChar))
            Check(blocked is null, "Directory mutex normalizes trailing separators");
        Check(!await fixture.Services.GetRequiredService<DevelopmentExecutionAccess>().CanUseAsync(serial.Directory, null, null, null, token),
            "Ordinary Stage admission sees the durable active assignment fence");
        hold.TrySetResult(); await firstWork; await fixture.Run(serial, token, true);
        Check((await fixture.Row(second, token)).State == "Completed" && fixture.Agent.MaxActive == 1,
            "Same-directory assignments execute serially, including across different task IDs");

        var left = await fixture.NewCase("left-directory", token); var right = await fixture.NewCase("right-directory", token);
        var leftId = await fixture.Queue(left, "Standalone", token); var rightId = await fixture.Queue(right, "Standalone", token);
        var leftHold = fixture.Agent.Hold(leftId); var rightHold = fixture.Agent.Hold(rightId);
        var leftWork = fixture.Run(left, token); await fixture.Agent.WaitStarted(leftId, token);
        var rightWork = fixture.Run(right, token); await fixture.Agent.WaitStarted(rightId, token);
        Check(fixture.Agent.Active == 2, "Different directories are not globally serialized");
        leftHold.TrySetResult(); rightHold.TrySetResult(); await Task.WhenAll(leftWork, rightWork);

        var restored = await fixture.NewCase("saved-native-answer", token); var restoredId = await fixture.Queue(restored, "Standalone", token);
        var restoredChat = await fixture.Services.GetRequiredService<IExecutorChatSessions>().CreateExecutorAsync("Fixture persisted session", restored.Directory, token);
        fixture.Agent.Answers[DevelopmentAssignmentDriver.MessageId(restoredId, (await fixture.Row(restoredId, token)).DispatchRequestId!.Value)] = "{\"outcome\":\"Completed\",\"summary\":\"Saved answer after restart\",\"evidence\":\"No replay\"}";
        await fixture.Change(restoredId, item => { item.ExecutorChatId = restoredChat.ChatId; item.ChatCreationStarted = true; item.SubmissionStarted = true; item.State = "Running"; }, token);
        var beforeRestartCalls = fixture.Agent.Calls.Count; var beforeRestartCreates = fixture.Backend.Payloads.Count;
        await fixture.Restart(); await fixture.Run(restored, token);
        Check((await fixture.Row(restoredId, token)).State == "Completed" && fixture.Agent.Calls.Count == beforeRestartCalls &&
            fixture.Backend.Payloads.Count == beforeRestartCreates, "Fresh provider recovers saved native result without recreating a session or replaying work");

        var unknownCreate = await fixture.NewCase("unknown-native-create", token); var unknownId = await fixture.Queue(unknownCreate, "Standalone", token);
        await fixture.Change(unknownId, item => { item.ChatCreationStarted = true; item.State = "CreatingChat"; }, token);
        var creates = fixture.Backend.Payloads.Count; await fixture.Run(unknownCreate, token); await fixture.Run(unknownCreate, token);
        Check((await fixture.Row(unknownId, token)).State == "Uncertain" && fixture.Backend.Payloads.Count == creates &&
            !await fixture.Services.GetRequiredService<DevelopmentExecutionAccess>().CanUseAsync(unknownCreate.Directory, null, null, null, token),
            "Unknown create persists a directory fence and never creates a replacement chat");

        var missingAnswer = await fixture.NewCase("missing-native-answer", token); var missingId = await fixture.Queue(missingAnswer, "Standalone", token);
        var missingChat = await fixture.Services.GetRequiredService<IExecutorChatSessions>().CreateExecutorAsync("Fixture uncertain submission", missingAnswer.Directory, token);
        await fixture.Change(missingId, item => { item.ExecutorChatId = missingChat.ChatId; item.ChatCreationStarted = true; item.SubmissionStarted = true; item.State = "Running"; }, token);
        calls = fixture.Agent.Calls.Count; await fixture.Run(missingAnswer, token);
        Check((await fixture.Row(missingId, token)).State == "Blocked" && fixture.Agent.Calls.Count == calls,
            "A saved submission without an answer/active loop is blocked, never automatically resent");

        var stopping = await fixture.NewCase("manual-stop", token); var stopId = await fixture.Queue(stopping, "Standalone", token);
        fixture.Agent.Hold(stopId); var stopWork = fixture.Run(stopping, token); await fixture.Agent.WaitStarted(stopId, token);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var stopper = new ProcessRunStopper(scope.ServiceProvider.GetRequiredService<ProcessRunHandler>(), fixture.Operations, fixture.Native,
                new OpenCodeInboxState(), NullLogger<ProcessRunStopper>.Instance);
            var stopped = await stopper.StopAsync(stopping.ProjectId, stopping.TaskId, token);
            Check(stopped?.Status == ProcessRunStatus.Stopped, "Existing Stop waits for assignment cancellation and confirmed native drain");
        }
        await stopWork;
        Check((await fixture.Row(stopId, token)).State == "Interrupted" && (await fixture.RunState(stopping, token)).Status == ProcessRunStatus.Stopped,
            "Interrupted assignment neither restarts itself nor clears the user's Stop");

        var stale = await fixture.NewCase("stale-result", token); var staleId = await fixture.Queue(stale, "Standalone", token);
        var staleHold = fixture.Agent.Hold(staleId); var staleWork = fixture.Run(stale, token); await fixture.Agent.WaitStarted(staleId, token);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var run = (await runs.GetForProjectTaskAsync(stale.TaskId, token))!; run.RequestStop(); run.RecordStopResult(null); await runs.SaveAsync(stale.TaskId, run, token);
        }
        staleHold.TrySetResult(); await staleWork;
        Check((await fixture.Row(staleId, token)).State == "Cancelled" && (await fixture.Row(staleId, token)).ResultJson is not null &&
            (await fixture.RunState(stale, token)).Status == ProcessRunStatus.Stopped,
            "Late result is retained as historical data but cannot cross a changed context/Stop");

        var bad = await fixture.NewCase("forged-stage-result", token); var badId = await fixture.Queue(bad, "Stage", token);
        fixture.Agent.NextAnswer = "{\"outcome\":\"Completed\",\"summary\":\"Forged\",\"evidence\":\"None\",\"decision\":{\"passed\":true}}";
        await fixture.Run(bad, token); fixture.Agent.NextAnswer = null;
        Check((await fixture.Row(badId, token)).State == "Blocked" && (await fixture.RunState(bad, token)).Status == ProcessRunStatus.Running,
            "Unexpected Stage/approval fields are rejected rather than applied from executor output");

        var archived = await fixture.NewCase("archived-queued", token); var archiveId = await fixture.Queue(archived, "Standalone", token);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            (await projects.GetByIdAsync(archived.ProjectId, token))!.Tasks.Single(item => item.Id == archived.TaskId).Archive(); await projects.SaveChangesAsync(token);
        }
        Check((await fixture.Driver.ListTaskIdsAsync(archived.ProjectId, token)).Contains(archived.TaskId), "Existing worker can retire queued work whose task was archived");
        calls = fixture.Agent.Calls.Count; await fixture.Run(archived, token);
        Check((await fixture.Row(archiveId, token)).State == "Cancelled" && fixture.Agent.Calls.Count == calls, "Archive retires queued work without native execution");

        var unconfirmed = await fixture.NewCase("unconfirmed-drain", token); var unconfirmedId = await fixture.Queue(unconfirmed, "Standalone", token);
        var unconfirmedHold = fixture.Agent.Hold(unconfirmedId); var unconfirmedWork = fixture.Run(unconfirmed, token);
        await fixture.Agent.WaitStarted(unconfirmedId, token);
        var unconfirmedChat = (await fixture.Row(unconfirmedId, token)).ExecutorChatId!.Value;
        fixture.Agent.FailInterrupt.Add(unconfirmedChat); unconfirmedHold.TrySetResult(); await unconfirmedWork;
        calls = fixture.Agent.Calls.Count; await fixture.Run(unconfirmed, token);
        Check((await fixture.Row(unconfirmedId, token)).State == "Uncertain" && fixture.Agent.Calls.Count == calls &&
            !await fixture.Services.GetRequiredService<DevelopmentExecutionAccess>().CanUseAsync(unconfirmed.Directory, null, null, null, token),
            "Unconfirmed native drain retains the directory fence even after an answer; polling never replays work");
        fixture.Agent.FailInterrupt.Remove(unconfirmedChat); await fixture.Agent.InterruptAsync(unconfirmedChat, token);

        var surviving = await fixture.NewCase("surviving-legacy-native", token);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var run = (await runs.GetForProjectTaskAsync(surviving.OtherTaskId, token))!;
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_surviving_native", "http://fixture/chat"); await runs.SaveAsync(surviving.OtherTaskId, run, token);
        }
        ((NativeProxy)(object)fixture.Native).Busy.Add("ses_surviving_native");
        var survivingId = await fixture.Queue(surviving, "Standalone", token); calls = fixture.Agent.Calls.Count;
        await fixture.Restart(); await fixture.Run(surviving, token);
        Check((await fixture.Row(survivingId, token)).State == "Queued" && fixture.Agent.Calls.Count == calls,
            "After host restart a surviving busy Stage session prevents another assignment at the same directory");
        ((NativeProxy)(object)fixture.Native).Busy.Remove("ses_surviving_native"); await fixture.Run(surviving, token);
        Check((await fixture.Row(survivingId, token)).State == "Completed", "Confirmed native idle allows the queued assignment to run");

        // Separate host database so unrelated Running fixtures cannot enter this ordinary-Stage regression.
        await using (var normalFixture = new Fixture())
        {
            await normalFixture.Initialize(token);
            var normal = await normalFixture.NewCase("ordinary-stage-serialization", token);
            var normalId = await normalFixture.Queue(normal, "Standalone", token);
            var normalHold = normalFixture.Agent.Hold(normalId);
            var assignmentWork = normalFixture.Run(normal, token); await normalFixture.Agent.WaitStarted(normalId, token);
            var wire = (NativeProxy)(object)normalFixture.Native; wire.AllowLegacy = true;
            using var worker = new OpenCodeProcessRunWorker(normalFixture.Services.GetRequiredService<IServiceScopeFactory>(), normalFixture.Native,
                normalFixture.Operations, NullLogger<OpenCodeProcessRunWorker>.Instance);
            await worker.StartAsync(token);
            try
            {
                await Task.Delay(1100, token);
                Check(wire.StageCalls == 0, "Actual ordinary Stage worker waits while a development executor owns its directory");
                normalHold.TrySetResult(); await assignmentWork; await wire.LegacyStarted.Task.WaitAsync(token);
                await Task.Delay(600, token);
                Check(wire.LegacyActive == 1 && wire.MaxLegacyActive == 1, "Ordinary Stage jobs also share the directory mutex with each other");
                wire.LegacyRelease.TrySetResult();
                await Until(async () =>
                {
                    await using var scope = normalFixture.Services.CreateAsyncScope();
                    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
                    return (await runs.GetForProjectTaskAsync(normal.TaskId, token))?.Status == ProcessRunStatus.Completed &&
                        (await runs.GetForProjectTaskAsync(normal.OtherTaskId, token))?.Status == ProcessRunStatus.Completed;
                }, token);
                Check(true, "Ordinary Stage execution remains operational after the assignment releases its directory");
            }
            finally { normalHold.TrySetResult(); wire.LegacyRelease.TrySetResult(); await worker.StopAsync(CancellationToken.None); }
        }

        Console.WriteLine("PASS: existing worker dispatch, project-policy SessionManagement create, scoped linked results, serial directory access, restart/no replay, Stop/drain and stale-result fencing.");
        Console.WriteLine(fixture.Root);
    }

    internal static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    private static async Task Reject<T>(Func<Task<T>> action, string message)
    { try { await action(); } catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException) { Check(true, message); return; } throw new Exception("Expected rejection: " + message); }
    private static async Task Until(Func<Task<bool>> condition, CancellationToken token)
    { while (!await condition()) await Task.Delay(50, token); }
}
