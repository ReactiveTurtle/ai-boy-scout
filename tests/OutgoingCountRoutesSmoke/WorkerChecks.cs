using System.Collections.Concurrent;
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
using static ContractChecks;

internal static class WorkerChecks
{
    public static async Task RunAsync(string output)
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "worker.db"));
        await using var app = builder.Build();
        Guid projectId, approvalId, formatId, branchesId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
            var project = Project.Create("Count-based worker", output); projectId = project.Id;
            Definition Create(string name, ProcessStageWorkflow workflow)
            {
                var definition = Definition.Create(name, "Complete only the assigned work"); definition.SetOpenCodeProfile("fixture/model", "Base prompt", null);
                definition.Blocks[0].ConfigureStageBehavior(definition.Blocks[0].Stages[0].Id, "Work context is not a passed gate", workflow); return definition;
            }
            var approval = Create("Unconditional with approval", Workflow([Route("next", approval: true)],
                [new("approve-next", "Approve actual editions", true) { ApprovalTransitionId = "next" }]));
            var format = Create("Format only", Workflow([Route("next")]));
            var branches = Create("Choose a condition", Workflow([Route("finish", condition: "Actual evidence supports completion"), Route("other", condition: "A different result is evidenced")]));
            foreach (var definition in new[] { approval, format, branches }) await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
            var a = project.CreateTask("Unconditional initial and continuation", []); a.StartProcess(approval); approvalId = a.Id;
            var f = project.CreateTask("No repeated work during result-only recovery", []); f.StartProcess(format); formatId = f.Id;
            var b = project.CreateTask("Independent branch", []); b.StartProcess(branches); branchesId = b.Id;
            var run = f.CurrentProcessRun!;
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_count_format", "http://localhost/session/ses_count_format");
            run.BlockCurrentStage("Completed work has no final JSON"); run.RequestStageResult(run.CurrentStageExecutionId!.Value, run.CurrentStageResumeLogSequence);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
            foreach (var task in new[] { a, f, b }) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
        }
        var client = DispatchProxy.Create<IOpenCodeSessionClient, CountingWire>(); var wire = (CountingWire)(object)client;
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), client,
            new ProcessRunCancellation(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await app.StartAsync(); await worker.StartAsync(default);
        try
        {
            async Task<ProcessRun> Until(Guid taskId, ProcessRunStatus expected)
            {
                var deadline = DateTimeOffset.UtcNow.AddSeconds(25);
                while (true)
                {
                    await using var scope = app.Services.CreateAsyncScope();
                    var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
                    if (run.Status == expected) return run;
                    if (run.Status == ProcessRunStatus.Blocked || DateTimeOffset.UtcNow > deadline) throw new Exception($"Count worker: {run.Status}; {run.Error}");
                    await Task.Delay(40);
                }
            }
            var waiting = await Until(approvalId, ProcessRunStatus.WaitingForUser);
            Check(waiting.CurrentStageSnapshot!.Workflow!.Transitions.Single().Condition is null, "Worker invented a condition for the single direction.");
            await using (var scope = app.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().ContinueAsync(projectId, approvalId, waiting.Id,
                    waiting.CurrentStageExecutionId!.Value, waiting.PendingInteractionId!.Value, "approve-next", new Dictionary<string, string>(), [], default);
            _ = await Until(approvalId, ProcessRunStatus.Completed);
            _ = await Until(formatId, ProcessRunStatus.Completed);
            _ = await Until(branchesId, ProcessRunStatus.Completed);
            var turns = wire.Turns.ToArray();
            Check(turns.Length == 4 && turns.Count(turn => turn.Kind == "format") == 1 && turns.Count(turn => turn.Kind == "work" && turn.Resume is not null) == 1,
                "Worker repeated work or did not exercise initial, continued, branching and result-only turns.");
            await File.WriteAllTextAsync(Path.Combine(output, "worker-payloads.json"), JsonSerializer.Serialize(turns, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("PASS actual worker/SQLite: OutgoingCount workflow and canonical instructions before initial work/continuation/branch/result-only formatting; real configured approval wait/action. Native responses are scripted; no live LLM calls.");
        }
        finally { await worker.StopAsync(default); await app.StopAsync(); }
    }
}

public sealed record CountingTurn(string Kind, string Prompt, string ResultInstructions, int? Resume, string Workflow);
public class CountingWire : DispatchProxy
{
    private readonly ConcurrentDictionary<Guid, OpenCodeStageInput> inputs = new();
    public ConcurrentQueue<CountingTurn> Turns { get; } = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        args ??= [];
        switch (method!.Name)
        {
            case nameof(IOpenCodeSessionClient.CreateStageExecutionSessionAsync):
                var session = "ses_count_" + Guid.NewGuid().ToString("N");
                return Task.FromResult(OpenCodeChatReference.Create(session, "http://localhost/session/" + session));
            case nameof(IOpenCodeSessionClient.AddTaskLogContextAsync):
                var input = (OpenCodeStageInput)args[3]!;
                Check(input.Workflow?.Routing == StageRouting.OutgoingCount && input.Workflow.Transitions.All(route => route.Label is null && route.RequiresCompletion is null), "Worker input lost count-based routes.");
                inputs[(Guid)args[2]!] = input; return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.AddUserCommentAsync): return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync): return Task.CompletedTask;
            case nameof(IOpenCodeSessionClient.PromptStageAsync):
            case nameof(IOpenCodeSessionClient.RequestStageResultAsync):
                var format = method.Name == nameof(IOpenCodeSessionClient.RequestStageResultAsync);
                var current = inputs[(Guid)args[2]!]; var workflow = current.Workflow!;
                var prompt = format ? "" : (string)args[6]!; var instructions = (string)args[format ? 6 : 7]!; var resume = (int?)args[format ? 7 : 8];
                Check(instructions.Contains(ProcessRouteInstructions.Content) && (format || prompt.Contains(ProcessRouteInstructions.Content)), "Actual pre-work/format payload omitted the canonical count-based contract.");
                Check(instructions.Contains("\"routing\":\"OutgoingCount\"") && !instructions.Contains("requiresCompletion:true requires passed:true") &&
                    !instructions.Contains("return a concrete userPrompt, passed:false"), "Actual payload mixed legacy polarity into new routes.");
                var approval = workflow.Transitions.Any(route => route.RequiresApproval == true);
                if (approval) Check(instructions.Contains("approvalTransitionId") && instructions.Contains("Approve actual editions"), "Actual pre-work payload omitted exact approval action.");
                if (format) Check(instructions.Contains("Do not perform any work or checks"), "Formatting-only path authorized repeated work.");
                Turns.Enqueue(new(format ? "format" : "work", prompt, instructions, resume, workflow.ToJson()));
                var wait = approval && resume is null;
                return Task.FromResult(Result(wait ? null : workflow.Transitions[0].Id) with { UserPrompt = wait ? "Review actual editions and select Approve actual editions" : null });
            default: throw new Exception("Unexpected count-based native fixture call: " + method.Name);
        }
    }
}
