using System.Diagnostics;
using Common.Processes;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Applications;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.StageAutomation;

/// <summary>Host lifecycle scripts, not shell capabilities granted to a task agent.</summary>
public sealed class StageAutomationRunner(IServiceScopeFactory scopes)
{
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    private readonly string Owner = $"{Environment.MachineName}|{Environment.ProcessId}|{System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks}|{Guid.NewGuid():N}";

    public async Task<bool> EnsureAsync(Guid projectId, Guid taskId, ProcessRun run, string phase, CancellationToken token, Guid? manualInteractionId = null)
    {
        if (phase is not ("Before" or "After")) throw new ArgumentException("Unknown stage script phase.");
        if (manualInteractionId is not null && (phase != "After" || !run.IsWaitingForRoute || run.PendingInteractionId != manualInteractionId))
            throw new InvalidOperationException("Скрипты после ручного этапа требуют его точного ожидания выбора.");
        var executionId = run.CurrentStageExecutionId ?? throw new InvalidOperationException("Нет исполнения этапа.");
        var gate = gates[(uint)executionId.GetHashCode() % (uint)gates.Length];
        await gate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var store = scope.ServiceProvider.GetRequiredService<StageAutomationStore>();
            var row = await store.CaptureAsync(projectId, taskId, run, token, manualInteractionId);
            var workspace = await db.RepositoryWorkspaces.AnyAsync(item => item.ProjectId == projectId && item.Id == taskId, token);
            var plan = StageAutomationStore.ReadPlan(row);
            if (phase == "After" && await db.StageAutomationAttempts.AnyAsync(item => item.ExecutionId == executionId && item.Phase == "Before" && item.State != "Succeeded", token))
                throw new InvalidOperationException("Нельзя выполнить скрипты после этапа без успешных скриптов до этапа.");
            foreach (var script in phase == "Before" ? plan.Before : plan.After)
            {
                var attempt = await db.StageAutomationAttempts.AsNoTracking().SingleAsync(item => item.ExecutionId == executionId && item.ScriptId == script.Id && item.Phase == phase, token);
                if (attempt.State == "Succeeded") continue;
                if (attempt.State == "Running")
                {
                    if (attempt.Owner != Owner && OwnerIsAlive(attempt.Owner)) return false;
                    await db.StageAutomationAttempts.Where(item => item.Id == attempt.Id && item.State == "Running")
                        .ExecuteUpdateAsync(update => update.SetProperty(item => item.State, "Unknown")
                            .SetProperty(item => item.Error, "Исход запуска после потери исполнителя неизвестен. Автоматический повтор запрещён."), token);
                    throw new InvalidOperationException($"Скрипт «{script.Title}»: исход предыдущего запуска неизвестен; проверьте диагностику скриптов задачи.");
                }
                if (attempt.State != "Pending") throw new InvalidOperationException($"Скрипт «{script.Title}»: {attempt.Error ?? attempt.State}. Автоматический повтор не выполняется.");
                await store.DemandCurrentAsync(projectId, taskId, run.Id, executionId, token, manualInteractionId);
                var claimed = await db.StageAutomationAttempts.Where(item => item.Id == attempt.Id && item.State == "Pending")
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.State, "Running").SetProperty(item => item.Owner, Owner)
                        .SetProperty(item => item.StartedAt, DateTimeOffset.UtcNow), token);
                if (claimed != 1) return false;
                var state = "Failed"; string? error = null; var output = ""; int? exitCode = null;
                try
                {
                    await store.DemandCurrentAsync(projectId, taskId, run.Id, executionId, token, manualInteractionId);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    if (script.TimeoutSeconds > 0) deadline.CancelAfter(TimeSpan.FromSeconds(script.TimeoutSeconds));
                    using var process = new WindowsApplicationProcess(row.Directory, script.Command, new Dictionary<string, string> {
                        ["TODOGRAPH_PROJECT_ID"] = projectId.ToString(), ["TODOGRAPH_TASK_ID"] = workspace ? "" : taskId.ToString(),
                        ["TODOGRAPH_WORKSPACE_ID"] = workspace ? taskId.ToString() : "", ["TODOGRAPH_WORK_CONTEXT_ID"] = taskId.ToString(),
                        ["TODOGRAPH_RUN_ID"] = run.Id.ToString(), ["TODOGRAPH_STAGE_EXECUTION_ID"] = executionId.ToString(),
                        ["TODOGRAPH_STAGE_DIRECTORY"] = row.Directory, ["TODOGRAPH_SCRIPT_PHASE"] = phase,
                        ["TODOGRAPH_SCRIPT_ATTEMPT_ID"] = attempt.Id.ToString(),
                    });
                    try { await process.WaitForExitAsync(deadline.Token); }
                    finally { output = string.Join('\n', process.Output); if (output.Length > 16000) output = "[Начало вывода сокращено]\n" + output[^16000..]; }
                    exitCode = process.ExitCode;
                    if (exitCode != 0) error = $"Код завершения: {exitCode}.";
                    else { await store.DemandCurrentAsync(projectId, taskId, run.Id, executionId, token, manualInteractionId); state = "Succeeded"; }
                }
                catch (OperationCanceledException) { state = token.IsCancellationRequested ? "Cancelled" : "TimedOut"; error = state == "Cancelled" ? "Выполнение отменено." : "Превышен таймаут скрипта."; }
                catch (ProcessRunStoppedException) { state = "Cancelled"; error = "Состояние задачи изменилось; результат не применён."; }
                catch (Exception failure) { error = failure.Message; }
                // Store the outcome even when Stop/host shutdown cancelled the original request.
                using var receiptBudget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var saved = await db.StageAutomationAttempts.Where(item => item.Id == attempt.Id && item.State == "Running" && item.Owner == Owner)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.State, state).SetProperty(item => item.Error, error)
                        .SetProperty(item => item.Output, output).SetProperty(item => item.ExitCode, exitCode)
                        .SetProperty(item => item.CompletedAt, DateTimeOffset.UtcNow), receiptBudget.Token);
                token.ThrowIfCancellationRequested();
                if (saved != 1) throw new InvalidOperationException("Квитанция исполнения скрипта изменилась. Успех не подтверждён.");
                if (state != "Succeeded") throw new InvalidOperationException($"Скрипт «{script.Title}»: {error} См. диагностику скриптов задачи.");
            }
            return true;
        }
        catch (InvalidOperationException error)
        {
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var current = await repository.GetForProjectTaskAsync(taskId, token);
            if (current?.Id == run.Id && current.Status == ProcessRunStatus.Running && current.CurrentStageExecutionId == executionId)
            { current.BlockCurrentStage("Автоматизация этапа: " + error.Message); await repository.SaveAsync(taskId, current, token); }
            return false;
        }
        finally { gate.Release(); }
    }

    private static bool OwnerIsAlive(string? value)
    {
        var parts = value?.Split('|');
        if (parts is not { Length: 4 } || parts[0] != Environment.MachineName || !int.TryParse(parts[1], out var pid) || !long.TryParse(parts[2], out var ticks)) return false;
        try { using var process = System.Diagnostics.Process.GetProcessById(pid); return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == ticks; }
        catch (ArgumentException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // Unknown ownership never authorizes another launch.
    }
}
