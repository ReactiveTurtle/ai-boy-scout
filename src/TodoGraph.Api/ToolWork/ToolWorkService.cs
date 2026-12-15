using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.ToolWork;

public sealed record StartToolWork(Guid RequestId, Guid ProcessId);
public sealed record ToolWorkOutput(string Name, ArtifactDocumentType DocumentType, Guid? ReplacesArtifactId);
public sealed record ToolWorkAssignment(string Instruction, Guid[] Inputs, ToolWorkOutput[] Outputs);

/// <summary>Explicit opt-in for NEW runs only. No conversion of a pending human question or existing agent chat.</summary>
public sealed class ToolWorkService(TodoGraphDbContext db, IProjectRepository projects, IProcessRepository definitions,
    IProcessRunRepository runs)
{
    public async Task<object?> StartAsync(Guid projectId, Guid taskId, StartToolWork request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.ProcessId == Guid.Empty) throw new ArgumentException("Нужны RequestId и ProcessId.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var project = await projects.GetByIdAsync(projectId, token);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId && !item.IsArchived);
        if (task is null) return null;
        var prior = await db.ToolWorkRuns.SingleOrDefaultAsync(item => item.TaskId == taskId && item.RequestId == request.RequestId, token);
        if (prior is not null)
        {
            var saved = await db.ProcessRuns.AsNoTracking().SingleAsync(item => item.Id == prior.RunId, token);
            if (saved.ProcessId != request.ProcessId) throw new InvalidOperationException("RequestId уже использован для другого процесса.");
            return new { runId = prior.RunId, mode = "tool-driven", status = saved.Status.ToString() };
        }
        if (await runs.GetForProjectTaskAsync(taskId, token) is not null)
            throw new InvalidOperationException("Этот срез поддерживает только новый запуск. Существующая задача не переводится автоматически.");
        var definition = await definitions.GetByIdAsync(request.ProcessId, token) ?? throw new ArgumentException("Процесс не найден.");
        task.StartProcess(definition);
        var run = task.CurrentProcessRun!;
        if (run.Snapshot.StageSnapshots.Any(stage => stage.Role != ProcessStageRole.Standard))
            throw new ArgumentException("Первый срез поддерживает обычные документные этапы, без GitLab-ролей.");
        await runs.SaveAsync(taskId, run, token);
        db.ToolWorkRuns.Add(new ToolWorkRunRecord { RunId = run.Id, TaskId = taskId, RequestId = request.RequestId,
            CoordinatorModel = definition.OpenCodeModel!, CoordinatorVariant = definition.OpenCodeVariant, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new { runId = run.Id, mode = "tool-driven", status = run.Status.ToString() };
    }

    public async Task<object?> ReadAsync(Guid projectId, Guid taskId, CancellationToken token)
    {
        if (!await db.Projects.AnyAsync(item => item.Id == projectId && item.Tasks.Any(task => task.Id == taskId), token)) return null;
        var mode = await (from item in db.ToolWorkRuns.AsNoTracking()
                          join run in db.ProcessRuns.AsNoTracking() on item.RunId equals run.Id
                          where item.TaskId == taskId && run.Status != ProcessRunStatus.Superseded
                          select item).SingleOrDefaultAsync(token);
        if (mode is null) return null;
        var turns = await db.ToolWorkTurns.AsNoTracking().Where(item => item.RunId == mode.RunId).ToArrayAsync(token);
        var ids = turns.Select(item => item.Id).ToArray();
        var actions = await db.ToolWorkActions.AsNoTracking().Where(item => ids.Contains(item.TurnId)).OrderBy(item => item.Sequence).ToArrayAsync(token);
        return new { mode = "tool-driven", mode.RunId, turns = turns.Select(item => new { item.Id, item.ExecutionId, item.ResumeSequence,
            item.State, item.CoordinatorChatId, item.ExecutorChatId, item.AssignmentJson, item.ExecutorResult, item.Error }),
            history = actions.Select(item => new { item.Sequence, item.TurnId, item.RequestId, item.Kind, item.ResultJson, item.CreatedAt }) };
    }

    public static string Revision(IProcessWorkContext task, ProcessRun run) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(task.Description + "\n" + task.InitialDescription + "\n" + run.RecoveryStateRevision())));
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
}
