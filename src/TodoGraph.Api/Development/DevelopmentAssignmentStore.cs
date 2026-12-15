using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Development;

public sealed record RecordDevelopmentAssignment(Guid RequestId, long SourceSupplementId, string Kind, string Instruction,
    Guid? ExpectedRunId = null, Guid? ExpectedExecutionId = null);

public sealed record DevelopmentAssignmentView(long Id, Guid RequestId, long SourceSupplementId, string Kind, string Instruction,
    Guid? RunId, Guid? ExecutionId, DateTimeOffset CreatedAt)
{
    public string Status { get; init; } = "Recorded";
    public bool ExecutionAvailable => false;
    public DevelopmentExecutorResult? Result { get; init; }
    public string? Error { get; init; }
    public int Revision { get; init; }
    public string? Model { get; init; }
    public string? Variant { get; init; }
}

public sealed record DevelopmentAssignmentPage(IReadOnlyList<DevelopmentAssignmentView> Items, long? NextCursor);

/// <summary>Storage only. No HTTP/MCP admission, native calls, scheduler or ProcessRun mutation.</summary>
public sealed class DevelopmentAssignmentStore(TodoGraphDbContext db, IProjectRepository projects,
    IProcessRunRepository runs, TaskSupplementGate gate)
{
    public async Task<DevelopmentAssignmentView> RecordAsync(Guid projectId, Guid taskId, RecordDevelopmentAssignment request,
        CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.SourceSupplementId <= 0 ||
            string.IsNullOrWhiteSpace(request.Instruction) || request.Instruction.Length > 8000)
            throw new ArgumentException("Нужны идентификатор запроса, исходное сообщение и поручение от 1 до 8000 символов.");
        if (request.Kind is not ("Stage" or "Standalone"))
            throw new ArgumentException("Вид поручения должен быть Stage или Standalone.");
        if (request.Kind == "Stage" && (request.ExpectedRunId is null || request.ExpectedRunId == Guid.Empty ||
                request.ExpectedExecutionId is null || request.ExpectedExecutionId == Guid.Empty) ||
            request.Kind == "Standalone" && (request.ExpectedRunId is not null || request.ExpectedExecutionId is not null))
            throw new ArgumentException("Этап требует точные RunId и ExecutionId; отдельное задание не привязывается к этапу.");

        using var lease = await gate.EnterAsync(taskId, token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await DemandTaskAsync(projectId, taskId, false, token);
        var existing = await db.DevelopmentAssignments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TaskId == taskId && item.RequestId == request.RequestId, token);
        if (existing is not null)
        {
            if (existing.ProjectId != projectId || existing.SourceSupplementId != request.SourceSupplementId ||
                existing.Kind != request.Kind || existing.Instruction != request.Instruction.Trim() ||
                existing.RunId != request.ExpectedRunId || existing.ExecutionId != request.ExpectedExecutionId)
                throw new InvalidOperationException("Этот RequestId уже использован для другого поручения.");
            return View(existing); // Reconcile the saved result even if the Stage has since advanced.
        }

        var source = await db.TaskSupplements.AsNoTracking().SingleOrDefaultAsync(item => item.Id == request.SourceSupplementId &&
            item.ProjectId == projectId && item.TaskId == taskId, token) ?? throw new KeyNotFoundException("Исходное сообщение не найдено.");
        // Provenance is not authentication or permission. Actual admission/authority belongs to the future caller-bound executor integration.
        if (source.Source != "TaskChat")
            throw new InvalidOperationException("Основанием поручения в этом срезе должно быть сохранённое сообщение пользовательского диалога.");

        string? revision = null;
        if (request.Kind == "Stage")
        {
            var run = await runs.GetForProjectTaskAsync(taskId, token);
            if (run is null || run.Id != request.ExpectedRunId || run.CurrentStageExecutionId != request.ExpectedExecutionId ||
                source.RunId != run.Id || run.Status != ProcessRunStatus.Running)
                throw new InvalidOperationException("Текущий этап изменился или недоступен для назначения. Запуск и согласования не изменены.");
            revision = run.RecoveryStateRevision();
        }

        var row = new DevelopmentAssignmentRecord
        {
            RequestId = request.RequestId, ProjectId = projectId, TaskId = taskId, SourceSupplementId = source.Id,
            Kind = request.Kind, Instruction = request.Instruction.Trim(), RunId = request.ExpectedRunId,
            ExecutionId = request.ExpectedExecutionId, SourceRevision = revision, CreatedAt = DateTimeOffset.UtcNow
        };
        db.DevelopmentAssignments.Add(row);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return View(row);
    }

    public async Task<DevelopmentAssignmentPage> ReadAsync(Guid projectId, Guid taskId, long? before, CancellationToken token)
    {
        if (before is <= 0) throw new ArgumentException("Cursor должен быть положительным идентификатором поручения.");
        await DemandTaskAsync(projectId, taskId, true, token);
        var rows = await db.DevelopmentAssignments.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.TaskId == taskId && (!before.HasValue || item.Id < before))
            .OrderByDescending(item => item.Id).Take(21).ToArrayAsync(token);
        return new(rows.Take(20).Select(View).ToArray(), rows.Length > 20 ? rows[19].Id : null);
    }

    private async Task DemandTaskAsync(Guid projectId, Guid taskId, bool allowArchived, CancellationToken token)
    {
        var owner = await projects.GetWorkContextAsync(projectId, taskId, token);
        if (owner is null || !allowArchived && owner.IsArchived)
            throw new KeyNotFoundException("Задача не найдена.");
    }

    internal static DevelopmentAssignmentView View(DevelopmentAssignmentRecord row) => new(row.Id, row.RequestId,
        row.SourceSupplementId, row.Kind, row.Instruction, row.RunId, row.ExecutionId, row.CreatedAt)
        { Status = row.State, Error = row.Error, Revision = row.Revision, Model = row.Model, Variant = row.Variant, Result = ReadResult(row) };

    private static DevelopmentExecutorResult? ReadResult(DevelopmentAssignmentRecord row)
    {
        if (row.ResultJson is null) return null;
        if (Workshop.WorkshopAuthoring.Scoped(row.ContextJson))
        {
            using var body = JsonDocument.Parse(row.ResultJson);
            if (body.RootElement.TryGetProperty("outcome", out var outcome) && outcome.GetString() == "Continue" && body.RootElement.TryGetProperty("continuation", out _))
            {
                var progress = JsonSerializer.Deserialize<WorkshopProgress>(row.ResultJson, DevelopmentAssignmentDriver.Json) ?? throw new JsonException("Нет progress мастерской.");
                // Durable host cursor is not part of the public/model result schema.
                return new("Continue", progress.Summary, progress.Evidence);
            }
        }
        return JsonSerializer.Deserialize<DevelopmentExecutorResult>(row.ResultJson, DevelopmentAssignmentDriver.Json);
    }
}
