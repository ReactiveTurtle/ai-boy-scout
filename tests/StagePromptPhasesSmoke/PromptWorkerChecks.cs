using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.StageAutomation;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using static ContractChecks;

internal static class PromptWorkerChecks
{
    public static async Task RunAsync(WebApplication app, string output, ChoiceFixture choices)
    {
        Guid projectId, automaticId, manualId, formatId, blockedExitId, beforeOnlyId;
        var scriptFiles = new Dictionary<Guid, string>();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var project = Project.Create("Actual prompt worker", output); projectId = project.Id;
            var definitions = new[] { PromptDomainChecks.Create(), PromptDomainChecks.Create(true), PromptDomainChecks.Create(), PromptDomainChecks.Create(), PromptDomainChecks.CreateBeforeOnly() };
            var tasks = new[] { project.CreateTask("Automatic phase", []), project.CreateTask("Manual phase", []), project.CreateTask("After result-only recovery", []), project.CreateTask("Failed host exit must not replay agent After", []), project.CreateTask("Before only needs no extra After turn", []) };
            automaticId = tasks[0].Id; manualId = tasks[1].Id; formatId = tasks[2].Id; blockedExitId = tasks[3].Id; beforeOnlyId = tasks[4].Id;
            foreach (var definition in definitions.Take(4))
            {
                var stage = definition.Blocks[0].Stages[0]; var workflow = stage.Workflow!;
                definition.Blocks[0].ConfigureStageBehavior(stage.Id, null, Workflow(workflow.Transitions.Select(route => route with { RequiresApproval = route.Id == "other" }).ToArray(),
                    [new("approve-other", "Approve only the unrelated route", true) { ApprovalTransitionId = "other" }], workflow.Selection));
            }
            for (var i = 0; i < definitions.Length; i++)
            {
                await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definitions[i], default);
                tasks[i].StartProcess(definitions[i]);
            }
            var formatRun = tasks[2].CurrentProcessRun!;
            formatRun.SetOpenCodeChat(formatRun.CurrentStageExecutionId!.Value, "ses_prompt_format", "http://localhost/session/ses_prompt_format");
            tasks[2].CompleteCurrentProcessStage(Result("chosen"));
            formatRun.BlockCurrentStage("Scripted native After work already complete; final JSON missing");
            formatRun.RequestStageResult(formatRun.CurrentStageExecutionId!.Value, formatRun.CurrentStageResumeLogSequence);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
            foreach (var task in tasks) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
            var scripts = new List<StageScript>(); var bindings = new List<StageScriptBinding>();
            foreach (var definition in new[] { definitions[0], definitions[1], definitions[3] })
            {
                var file = Path.Combine(output, definition.Id.ToString("N") + "-after.txt"); scriptFiles[definition.Id] = file;
                var command = $"Add-Content -LiteralPath '{file.Replace("'", "''")}' -Value 'shell-after'" +
                    (definition.Id == definitions[3].Id ? "\nthrow 'Expected fixture host exit failure'" : "");
                var id = Guid.NewGuid(); scripts.Add(new(id, "Shell After must follow agent After", command, 10));
                bindings.Add(new(id, definition.Id, definition.Blocks[0].Stages[0].Id, "After"));
            }
            var store = scope.ServiceProvider.GetRequiredService<StageAutomationStore>();
            await store.SaveAsync(projectId, new(0, new(scripts.ToArray(), bindings.ToArray())), default);
        }
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var client = DispatchProxy.Create<IOpenCodeSessionClient, PhaseWire>(); var wire = (PhaseWire)(object)client;
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), client,
            app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(default);
        try
        {
            async Task<ProcessRun> Read(Guid id)
            {
                await using var scope = app.Services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id, default))!;
            }
            async Task<ProcessRun> Until(Guid id, Func<ProcessRun, bool> predicate)
            {
                var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
                while (true)
                {
                    var run = await Read(id); if (predicate(run)) return run;
                    if (run.Status == ProcessRunStatus.Blocked || DateTimeOffset.UtcNow > deadline) throw new Exception($"Prompt worker {id}: {run.Status}; {run.Error}");
                    await Task.Delay(40);
                }
            }
            var autoAfter = await Until(automaticId, run => run.Status == ProcessRunStatus.WaitingForUser && run.PendingAfterTransition is not null);
            _ = await Until(blockedExitId, run => run.Status == ProcessRunStatus.WaitingForUser && run.PendingAfterTransition is not null);
            var manualChoice = await Until(manualId, run => run.IsWaitingForRoute);
            Check(!File.Exists(scriptFiles[autoAfter.Snapshot.ProcessId]), "Shell After ran before the agent After completed.");
            var mainManualTurns = wire.Turns.Count(turn => turn.TaskId == manualId);
            Check(mainManualTurns == 1, "Manual work unexpectedly made another routing turn before choice.");
            var manualExecution = manualChoice.CurrentStageExecutionId; var manualChat = manualChoice.CurrentStageExecution!.OpenCodeChat!.SessionId;
            await using (var scope = app.Services.CreateAsyncScope())
                await ActivatorUtilities.CreateInstance<AInboxRouteBridge>(scope.ServiceProvider).SynchronizeAsync(default);
            using (var choice = await http.PostAsJsonAsync($"/api/projects/{projectId}/tasks/{manualId}/process-run/route-choice",
                new TodoGraph.Api.Endpoints.ManualRouteEndpoints.ChooseRoute(manualChoice.Id, manualExecution!.Value, manualChoice.PendingInteractionId!.Value,
                    "chosen", null, new Dictionary<string, string>(), []))) choice.EnsureSuccessStatusCode();
            var manualAfter = await Until(manualId, run => run.Status == ProcessRunStatus.WaitingForUser && run.PendingAfterTransition is not null);
            Check(manualAfter.CurrentStageExecutionId == manualExecution && manualAfter.CurrentStageExecution!.OpenCodeChat!.SessionId == manualChat &&
                !File.Exists(scriptFiles[manualAfter.Snapshot.ProcessId]), "Manual After switched execution/chat or ran shell hooks early.");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
                await handler.SubmitUserResponseAsync(projectId, automaticId, "Continue only the remaining configured After action", default);
                await handler.SubmitUserResponseAsync(projectId, manualId, "Continue only the remaining configured After action", default);
                await handler.SubmitUserResponseAsync(projectId, blockedExitId, "Continue only the remaining configured After action", default);
            }
            var blocked = await Until(blockedExitId, run => run.Status == ProcessRunStatus.Blocked);
            Check(blocked.AfterInstructionsCompleted && !blocked.CanCollectLateStageResult && wire.Turns.Count(turn => turn.TaskId == blockedExitId) == 3,
                "Failed host exit lost durable agent completion or would poll/replay the native phase.");
            await using (var scope = app.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().RetryBlockedStageAsync(projectId, blockedExitId, default);
            var blockedAgain = await Until(blockedExitId, run => run.Status == ProcessRunStatus.Blocked);
            Check(blockedAgain.AfterInstructionsCompleted && blockedAgain.CurrentStageExecutionId == blocked.CurrentStageExecutionId &&
                wire.Turns.Count(turn => turn.TaskId == blockedExitId) == 3, "Retry of failed shell exit reran agent work or created an execution.");
            foreach (var id in new[] { automaticId, manualId, formatId, beforeOnlyId }) _ = await Until(id, run => run.Status == ProcessRunStatus.Completed);
            foreach (var file in scriptFiles.Values) Check(File.ReadAllLines(file).Length == 1, "Shell After did not run exactly once at the actual exit.");
            var turns = wire.Turns.ToArray();
            Check(turns.Count(turn => turn.TaskId == beforeOnlyId) == 2 && turns.Where(turn => turn.TaskId == beforeOnlyId).All(turn => turn.Phase == "Work"),
                "Before-only configuration caused an extra After model turn.");
            foreach (var id in new[] { automaticId, manualId })
            {
                var own = turns.Where(turn => turn.TaskId == id).ToArray();
                Check(own.Count(turn => turn.Phase == "Work" && turn.IsSource) == 1 && own.Count(turn => turn.Phase == "After" && turn.IsSource) == 2 &&
                    own.Count(turn => turn.Phase == "Work" && !turn.IsSource) == 1 && own.Count(turn => turn.Phase == "After" && !turn.IsSource) == 1,
                    "Worker replayed main work, omitted phases or used an extra routing call.");
            }
            Check(turns.Single(turn => turn.TaskId == formatId && turn.IsSource).Kind == "format", "Result-only recovery performed main or After work again.");
            Check(choices.Requests.Values.Count(request => request.Status == "applied") == 1, "Addressed manual choice did not resolve once.");
            await File.WriteAllTextAsync(Path.Combine(output, "phase-worker-payloads.json"), JsonSerializer.Serialize(turns, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("PASS actual worker/SQLite: before/main and pinned After separate native turns in same chat; automatic/manual choice, After question/resume, actual incoming branch, result-only without replay; durable agent-completion receipt survives failed shell exit/retry without new LLM turns or shell replay. Native LLM responses and AInbox owner are isolated fixtures.");
        }
        finally { await worker.StopAsync(default); }
    }
}

public sealed record PhaseTurn(Guid TaskId, Guid ExecutionId, string SessionId, string Phase, bool IsSource, string Kind, int? Sequence, string Work, string Result);
public class PhaseWire : DispatchProxy
{
    public ConcurrentDictionary<Guid, OpenCodeStageInput> Inputs { get; } = new();
    private readonly ConcurrentDictionary<Guid, int> afterCalls = new();
    public ConcurrentQueue<PhaseTurn> Turns { get; } = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        args ??= [];
        switch (method!.Name)
        {
            case nameof(IOpenCodeSessionClient.CreateStageExecutionSessionAsync):
                var session = "ses_phase_" + Guid.NewGuid().ToString("N"); return Task.FromResult(OpenCodeChatReference.Create(session, "http://localhost/session/" + session));
            case nameof(IOpenCodeSessionClient.AddTaskLogContextAsync):
                var context = (OpenCodeStageInput)args[3]!;
                Check(context.Workflow?.Transitions.All(route => route.AfterSourceInstructions is null && route.BeforeTargetInstructions is null) != false,
                    "Branch prompt bodies leaked through the native context workflow.");
                Inputs[(Guid)args[2]!] = context; return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.AddUserCommentAsync): return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync): return Task.CompletedTask;
            case nameof(IOpenCodeSessionClient.PromptStageAsync):
            case nameof(IOpenCodeSessionClient.RequestStageResultAsync):
                var executionId = (Guid)args[2]!; var input = Inputs[executionId];
                var format = method.Name == nameof(IOpenCodeSessionClient.RequestStageResultAsync);
                var work = format ? "" : (string)args[6]!; var result = (string)args[format ? 6 : 7]!; var sequence = (int?)args[format ? 7 : 8];
                var phase = input.StagePhase!; var source = input.StageInstructions.Contains("MAIN_WORK") || input.StageInstructions.Contains("EXIT_CHOSEN");
                Check(result.Contains(StagePromptInstructions.Contract) && (format || work.Contains(StagePromptInstructions.Contract)), "Actual phase contract was not delivered before execution/formatting.");
                if (phase == "After")
                {
                    Check(!work.Contains("MAIN_WORK") && !result.Contains("MAIN_WORK") && !work.Contains("COMMON_BEFORE") && !work.Contains("EXIT_OTHER") &&
                        !result.Contains("EXIT_OTHER") && input.SelectedTransitionId == (source ? "chosen" : "finish"), "After work/result payload replayed main or lost branch pinning.");
                    Check(!work.Contains("This Stage collects approval ONLY") && !result.Contains("This Stage collects approval ONLY"),
                        "An unrelated route's approval produced executable approval instructions in this free After route.");
                    if (source) Check(input.StageInstructions.IndexOf("EXIT_CHOSEN", StringComparison.Ordinal) < input.StageInstructions.IndexOf("COMMON_AFTER", StringComparison.Ordinal), "Selected After/common After order failed.");
                }
                else if (source)
                    Check(input.StageInstructions.IndexOf("COMMON_BEFORE", StringComparison.Ordinal) < input.StageInstructions.IndexOf("MAIN_WORK", StringComparison.Ordinal) &&
                        !work.Contains("EXIT_CHOSEN") && !work.Contains("ENTRY_OTHER"), "Before/main phase order or branch isolation failed.");
                else
                    Check(input.IncomingRoute?.TransitionId == "chosen" && input.StageInstructions.IndexOf("TARGET_BEFORE", StringComparison.Ordinal) < input.StageInstructions.IndexOf("ENTRY_CHOSEN", StringComparison.Ordinal) &&
                        input.StageInstructions.IndexOf("ENTRY_CHOSEN", StringComparison.Ordinal) < input.StageInstructions.IndexOf("TARGET_MAIN", StringComparison.Ordinal), "Actual incoming instructions were not delivered before target work.");
                Turns.Enqueue(new(input.ProjectTaskId, executionId, (string)args[0]!, phase, source, format ? "format" : "work", sequence, work, result));
                if (format)
                {
                    Check(result.Contains("Do not perform any work or checks"), "Result-only recovery authorized work.");
                    return Task.FromResult(Result(input.SelectedTransitionId));
                }
                if (phase == "After" && source && afterCalls.AddOrUpdate(executionId, 1, (_, count) => count + 1) == 1)
                    return Task.FromResult(Result(null) with { UserPrompt = "Grant the exact remaining configured After action?" });
                return Task.FromResult(Result(phase == "After" ? input.SelectedTransitionId : source ? input.Workflow!.Selection == StageRouteSelection.Manual ? null : "chosen" : "finish"));
            default: throw new Exception("Unexpected phase fixture native call: " + method.Name);
        }
    }
}
