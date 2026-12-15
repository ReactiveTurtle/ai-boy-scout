using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class WorkerChecks
{
    public static async Task RunAsync(string output)
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "worker.db"));
        await using var app = builder.Build();
        Guid projectId, taskId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
            var process = Definition.Create("Conditional worker", "Prepare the bounded result and request its real approval");
            process.SetOpenCodeProfile("fixture/model", "Use current evidence", null); var stageId = process.Blocks[0].Stages[0].Id;
            process.Blocks[0].ConfigureStageBehavior(stageId, null, new([
                new StageTransition("release", "Release", null) { Condition = "Reviewed evidence permits release", RequiresApproval = true },
                new StageTransition("continue", "Continue work", stageId) { Condition = "There is unfinished work", RequiresApproval = false }], [],
                [new StageUserAction("approve-release", "Approve this route and edition", true) { ApprovalTransitionId = "release" }], null, StageRouting.Conditions));
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
            var project = Project.Create("Worker fixture", output); projectId = project.Id;
            var task = project.CreateTask("Check independent worker contract", []); taskId = task.Id; task.StartProcess(process);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, task.CurrentProcessRun!, default);
        }
        var client = DispatchProxy.Create<IOpenCodeSessionClient, ConditionalWorkerWire>();
        var wire = (ConditionalWorkerWire)(object)client;
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), client, new ProcessRunCancellation(),
            app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await app.StartAsync(); await worker.StartAsync(default);
        try
        {
            async Task<ProcessRun> Read()
            {
                await using var scope = app.Services.CreateAsyncScope();
                return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
            }
            async Task<ProcessRun> Until(ProcessRunStatus status)
            {
                var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
                while (true)
                {
                    var run = await Read();
                    if (run.Status == status) return run;
                    if (run.Status == ProcessRunStatus.Blocked || DateTimeOffset.UtcNow > deadline)
                        throw new Exception("Conditional worker did not reach expected state: " + run.Status + "; " + run.Error);
                    await Task.Delay(40);
                }
            }
            var waiting = await Until(ProcessRunStatus.WaitingForUser);
            if (wire.Turns.Count != 1 || waiting.CurrentStageSnapshot!.Workflow!.Routing != StageRouting.Conditions)
                throw new Exception("Conditional worker did not preserve its configured format.");
            await using (var scope = app.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().ContinueAsync(projectId, taskId, waiting.Id,
                    waiting.CurrentStageExecutionId!.Value, waiting.PendingInteractionId!.Value, "approve-release", new Dictionary<string, string>(), [], default);
            _ = await Until(ProcessRunStatus.Completed);
            if (wire.Turns.Count != 2 || wire.Turns[0].Resume is not null || wire.Turns[1].Resume is null)
                throw new Exception("Expected exactly initial and resumed conditional worker turns.");
            await File.WriteAllTextAsync(Path.Combine(output, "worker-payloads.json"), JsonSerializer.Serialize(wire.Turns, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("PASS real worker: independent initial/resumed condition and matching approval instructions before execution; no passed/revision routing contract, real wait/action, exact transition and completion. Native calls are scripted, no real LLM/AInbox/Telegram.");
        }
        finally { await worker.StopAsync(default); await app.StopAsync(); }
    }
}

public class ConditionalWorkerWire : DispatchProxy
{
    private OpenCodeStageInput? input;
    public List<ConditionalTurn> Turns { get; } = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        args ??= [];
        switch (method!.Name)
        {
            case nameof(IOpenCodeSessionClient.CreateStageExecutionSessionAsync):
                return Task.FromResult(OpenCodeChatReference.Create("ses_conditional_worker", "http://localhost/session/ses_conditional_worker"));
            case nameof(IOpenCodeSessionClient.AddTaskLogContextAsync):
                input = (OpenCodeStageInput)args[3]!;
                if (input.Workflow?.Routing != StageRouting.Conditions || input.Workflow.Transitions.Any(route => route.RequiresCompletion is not null))
                    throw new Exception("Worker input lost independent conditions.");
                return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.AddUserCommentAsync): return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync): return Task.CompletedTask;
            case nameof(IOpenCodeSessionClient.PromptStageAsync):
                var prompt = (string)args[6]!; var result = (string)args[7]!; var resume = (int?)args[8];
                if (!prompt.Contains(ProcessRouteInstructions.Content) || !result.Contains(ProcessRouteInstructions.Content) ||
                    !result.Contains("approvalTransitionId") || !result.Contains("Reviewed evidence permits release") ||
                    result.Contains("requiresCompletion:true requires passed:true") || result.Contains("return a concrete userPrompt, passed:false"))
                    throw new Exception("Actual worker instructions mix legacy and conditional routing or omit approval addressing.");
                Turns.Add(new(prompt, result, resume));
                return Task.FromResult(new ProcessStageResult(null, null, resume is null ? "Review the exact result and select Approve this route and edition." : null,
                    "Scripted worker evidence", null) { Decision = new(null, resume is null ? "Awaiting actual route approval" : "Current action approves this route", resume is null ? null : "release") });
            default: throw new Exception("Unexpected conditional worker fixture call: " + method.Name);
        }
    }
}
public sealed record ConditionalTurn(string Prompt, string ResultInstructions, int? Resume);
