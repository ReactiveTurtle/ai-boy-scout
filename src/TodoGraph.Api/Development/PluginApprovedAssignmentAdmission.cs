using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Development;

/// <summary>Explicit plugin UI action → the existing assignment worker. Never fabricates a TaskChat or invokes a coordinator.</summary>
public sealed class PluginApprovedAssignmentAdmission(TodoGraphDbContext db, IProjectRepository projects,
    IProcessRunRepository runs, RepositoryWorkspaceService workspaces, TaskSupplementGate gate,
    IOpenCodeSessionClient native, IPluginProjectScope pluginScope, IPluginProjectSettings settings,
    IServiceProvider services, DevelopmentAssignmentDriver driver) : IPluginApprovedAssignments
{
    private static readonly JsonSerializerOptions Json = DevelopmentDialogGateway.Json;

    public async Task<Guid?> CurrentRunAsync(Guid projectId, string directory, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var scope = RepositoryWorkspaceService.Scope(project.FullPath, directory);
        var owner = await db.RepositoryWorkspaces.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Scope == scope, token);
        return owner is null ? null : (await runs.GetForWorkContextAsync(owner.Id, token))?.Id;
    }

    private async Task<IPluginAssignmentGuard> DemandGuard(Guid projectId, string pluginId, CancellationToken token, bool workshop = false)
    {
        if (workshop)
        {
            if (pluginId != "plugin-workshop") throw new InvalidOperationException("Неверный владелец чата мастерской.");
            // Only the internal host entrypoint can choose WorkshopChat. A plugin request cannot opt into this path.
            return services.GetRequiredService<Workshop.WorkshopGuard>();
        }
        if (!pluginScope.Allows(pluginId, projectId) || (await settings.DisabledAsync(projectId, token)).Contains(pluginId))
            throw new InvalidOperationException("Плагин согласованного действия выключен или недоступен проекту. Исполнение не запущено.");
        return services.GetServices<IPluginAssignmentGuard>().SingleOrDefault(x => x.PluginId == pluginId) ?? throw new InvalidOperationException("Плагин не предоставляет проверку согласованного действия.");
    }

    public Task<JsonObject> QueueAsync(Guid projectId, ApprovedPluginAssignment request, CancellationToken token) => QueueCoreAsync(projectId, request, false, token);
    internal Task<JsonObject> QueueWorkshopAsync(Guid projectId, ApprovedPluginAssignment request, CancellationToken token) => QueueCoreAsync(projectId, request, true, token);
    internal Task<JsonObject> QueueWorkshopAsync(Guid projectId, ApprovedPluginAssignment request, IReadOnlyList<InboxImage> images, CancellationToken token) => QueueCoreAsync(projectId, request, true, token, images);

    private async Task<JsonObject> QueueCoreAsync(Guid projectId, ApprovedPluginAssignment request, bool workshop, CancellationToken token, IReadOnlyList<InboxImage>? images = null)
    {
        var origin = workshop ? "WorkshopChat" : "PluginAction";
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.PluginId) || string.IsNullOrWhiteSpace(request.Model) ||
            request.UserText is null || request.UserText.Length > 8000 || string.IsNullOrWhiteSpace(request.Instruction) || request.Instruction.Length > 8000)
            throw new ArgumentException("Нужны RequestId, профиль и ограниченное согласованное поручение.");
        request = request with { Directory = RepositoryWorkspaceService.Address(request.Directory) };
        var payload = JsonSerializer.Serialize(request, Json);
        var prior = await db.TaskSupplements.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == request.RequestId &&
            (x.Source == origin || workshop && x.Source == "PluginAction"), token);
        if (prior is not null) return await Replay(prior);
        var guard = await DemandGuard(projectId, request.PluginId, token, workshop);
        await guard.ValidateAsync(projectId, request, true, token);
        var model = (await native.ListAvailableModelsAsync(token)).SingleOrDefault(x => x.Id == request.Model)
            ?? throw new ArgumentException("Выбранная модель недоступна; другая не подставлена.");
        if (!string.IsNullOrEmpty(request.Variant) && !model.Variants.Contains(request.Variant)) throw new ArgumentException("Режим модели недоступен.");
        if (await CurrentRunAsync(projectId, request.Directory, token) != request.ExpectedRunId)
            throw new InvalidOperationException("Контекст процесса изменился. Согласование не перенесено в другой запуск.");
        var opened = await workspaces.OpenDialogueAsync(projectId, request.RequestId, request.Directory, token);
        using var input = await gate.EnterAsync(opened.WorkspaceId, token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        prior = await db.TaskSupplements.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == request.RequestId &&
            (x.Source == origin || workshop && x.Source == "PluginAction"), token);
        if (prior is not null) return await Replay(prior);
        var owner = await projects.GetWorkContextAsync(projectId, opened.WorkspaceId, token) ?? throw new KeyNotFoundException();
        var run = await runs.GetForWorkContextAsync(owner.Id, token);
        if (owner.IsArchived || run?.Id != request.ExpectedRunId || run?.Status is ProcessRunStatus.Stopped or ProcessRunStatus.Stopping)
            throw new InvalidOperationException("Контекст процесса изменился или остановлен. Принятие не возобновляет процесс.");
        if (run is not null && await db.TaskSupplements.AnyAsync(x => x.TaskId == owner.Id && x.TargetRunId == run.Id && x.BlocksExecution, token))
            throw new InvalidOperationException("Новые вводные ещё передаются текущему исполнителю.");
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        if (!DevelopmentWorktreeGate.Same(DevelopmentContext.Directory(owner, run, project.FullPath), request.Directory))
            throw new InvalidOperationException("Исполнитель процесса использует другой каталог. Предложение туда не перенесено.");
        var source = new TaskSupplementRecord { ProjectId = projectId, TaskId = owner.Id, RunId = run?.Id, RequestId = request.RequestId,
            Source = origin, Text = request.UserText, Assignment = request.Instruction, Status = "Recorded", DecisionAction = origin,
            CreatedAt = DateTimeOffset.UtcNow, ContextJson = payload, TurnId = request.RequestId };
        if (images is not null) source.Images.AddRange(images.Select((image, index) => new AgentContextImageRecord {
            Position = index, FileName = image.Name, ContentType = image.Image.ContentType, Content = image.Image.ReadValidated() }));
        db.TaskSupplements.Add(source); await db.SaveChangesAsync(token);
        var context = JsonSerializer.Serialize(new { assignment = new { kind = "Standalone", instruction = request.Instruction },
            userAction = new { source = origin, pluginId = request.PluginId, request.RequestId, text = request.UserText },
            approvedContext = request.Context }, Json);
        var executorContract = workshop ? DevelopmentExecutorAgent.Contract.Replace(
            "Inherited project/agent permissions remain authoritative; this assignment grants no new allow overrides.",
            "The workshop grants host-scoped plugin writes/verification and ask-only native read/search. All other tools stay denied. Apply the affected owner's repository instructions; permission requests require a real human decision.")
            .Replace("Completed|Blocked", "Completed|Blocked|Continue") : DevelopmentExecutorAgent.Contract;
        var contract = (run?.CurrentStageSnapshot?.BasePrompt ?? "Follow the selected project's instructions and actual permissions.") + "\n\n" +
            executorContract + "\n\n" + guard.Contract;
        if (Encoding.UTF8.GetByteCount(context) + Encoding.UTF8.GetByteCount(contract) > 96 * 1024)
            throw new InvalidOperationException("Поручение превышает 96 КиБ UTF-8; контекст не обрезан.");
        var row = new DevelopmentAssignmentRecord { ProjectId = projectId, TaskId = owner.Id, RequestId = request.RequestId, SourceSupplementId = source.Id,
            Kind = "Standalone", Instruction = request.Instruction, CreatedAt = source.CreatedAt, DispatchRequestId = request.RequestId,
            ContextRunId = run?.Id, ContextRevision = DevelopmentContext.Revision(owner, run, false), Directory = request.Directory,
            Model = request.Model, Variant = request.Variant, ContextJson = context, Contract = contract, State = "Queued", Revision = 1 };
        db.DevelopmentAssignments.Add(row); await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return View(row);

        async Task<JsonObject> Replay(TaskSupplementRecord source)
        {
            if (source.ContextJson != payload) throw new InvalidOperationException("RequestId уже использован для другого согласования.");
            if (images is not null)
            {
                var saved = await db.AgentContextImages.AsNoTracking().Where(image => image.TaskSupplementId == source.Id).OrderBy(image => image.Position).ToArrayAsync(token);
                if (saved.Length != images.Count || saved.Zip(images).Any(pair => pair.First.FileName != pair.Second.Name || pair.First.ContentType != pair.Second.Image.ContentType || !pair.First.Content.AsSpan().SequenceEqual(pair.Second.Image.ReadValidated())))
                    throw new InvalidOperationException("Исходные изображения поручения не совпадают; повтор не выполнен.");
            }
            return View(await db.DevelopmentAssignments.AsNoTracking().SingleAsync(x => x.SourceSupplementId == source.Id && x.RequestId == request.RequestId, token));
        }
    }

    internal async Task ValidateAsync(DevelopmentAssignmentRecord row, TaskSupplementRecord source, bool beforeSubmission, CancellationToken token)
    {
        if (source.Source is not ("PluginAction" or "WorkshopChat") || source.RequestId != row.RequestId || source.ProjectId != row.ProjectId || source.TaskId != row.TaskId)
            throw new InvalidOperationException("Исходное согласование поручения не подтверждено.");
        var approved = JsonSerializer.Deserialize<ApprovedPluginAssignment>(source.ContextJson!, Json) ?? throw new InvalidOperationException("Согласование недоступно.");
        if (approved.RequestId != row.RequestId || approved.Model != row.Model || approved.Variant != row.Variant ||
            !DevelopmentWorktreeGate.Same(approved.Directory, row.Directory!) || approved.ExpectedRunId != row.ContextRunId)
            throw new InvalidOperationException("Профиль или адрес согласованного поручения изменились.");
        var workshop = source.Source == "WorkshopChat" || approved.PluginId == "plugin-workshop";
        if (workshop && source.Source == "PluginAction" && beforeSubmission && (await settings.DisabledAsync(row.ProjectId, token)).Contains("plugin-workshop"))
            throw new InvalidOperationException("Прежний плагин мастерской был выключен; старое поручение не запускается автоматически после переноса.");
        var guard = await DemandGuard(row.ProjectId, approved.PluginId, token, workshop);
        var contract = workshop && source.Source == "PluginAction" && approved.Context["authoring"] is null ? Workshop.WorkshopGuard.LegacyInstructions : guard.Contract;
        if (!row.Contract!.EndsWith(contract, StringComparison.Ordinal)) throw new InvalidOperationException("Контракт поручения изменился; прежнее согласование не переотправлено.");
        await guard.ValidateAsync(row.ProjectId, approved, beforeSubmission, token);
    }

    private async Task<DevelopmentAssignmentRecord> DemandAssignment(Guid projectId, string pluginId, long id, CancellationToken token)
    {
        await DemandGuard(projectId, pluginId, token);
        var row = await db.DevelopmentAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProjectId == projectId, token) ?? throw new KeyNotFoundException();
        var source = await db.TaskSupplements.AsNoTracking().SingleAsync(x => x.Id == row.SourceSupplementId, token);
        if (source.Source != "PluginAction" || JsonSerializer.Deserialize<ApprovedPluginAssignment>(source.ContextJson!, Json)?.PluginId != pluginId) throw new KeyNotFoundException();
        return row;
    }
    public async Task<JsonObject> ReadAsync(Guid projectId, string pluginId, long assignmentId, CancellationToken token) => View(await DemandAssignment(projectId, pluginId, assignmentId, token));
    public async Task<JsonObject> ControlAsync(Guid projectId, string pluginId, long assignmentId, Guid requestId, string action, int expectedRevision, CancellationToken token)
    {
        var row = await DemandAssignment(projectId, pluginId, assignmentId, token);
        return JsonSerializer.SerializeToNode(await driver.ControlAsync(projectId, row.TaskId, row.Id, requestId, action, expectedRevision, token), Json)!.AsObject();
    }
    private async Task<DevelopmentAssignmentRecord> DemandWorkshopAsync(Guid projectId, long id, CancellationToken token)
    {
        var row = await db.DevelopmentAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProjectId == projectId, token) ?? throw new KeyNotFoundException();
        var source = await db.TaskSupplements.AsNoTracking().SingleAsync(x => x.Id == row.SourceSupplementId, token);
        if (source.Source is not ("WorkshopChat" or "PluginAction")) throw new KeyNotFoundException();
        var approved = JsonSerializer.Deserialize<ApprovedPluginAssignment>(source.ContextJson!, Json) ?? throw new KeyNotFoundException();
        // Legacy PluginAction is readable/recoverable only if its exact intent is in this project's preserved workshop store.
        await (await DemandGuard(projectId, approved.PluginId, token, true)).ValidateAsync(projectId, approved, false, token);
        return row;
    }
    internal async Task<JsonObject> ReadWorkshopAsync(Guid projectId, long id, CancellationToken token) => View(await DemandWorkshopAsync(projectId, id, token));
    // Read-only projection: batch exact receipt links without running execution guards/Git status for every row.
    // Queue, control and driver recovery retain DemandGuard/ValidateAsync.
    internal async Task<IReadOnlyDictionary<long, JsonObject>> ReadWorkshopHistoryAsync(Guid projectId,
        IReadOnlyList<Workshop.WorkshopRecord> records, CancellationToken token, bool lastOnly = false)
    {
        var turns = records.SelectMany(record => lastOnly ? record.Turns.TakeLast(1) : record.Turns).Where(turn => turn.AssignmentId is not null).ToArray();
        var ids = turns.Select(turn => turn.AssignmentId!.Value).Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<long, JsonObject>();
        var links = await (from row in db.DevelopmentAssignments.AsNoTracking()
                          join source in db.TaskSupplements.AsNoTracking() on row.SourceSupplementId equals source.Id
                          where row.ProjectId == projectId && ids.Contains(row.Id)
                          select new { row.Id, row.TaskId, row.RequestId, row.State, SourceProjectId = source.ProjectId,
                              SourceTaskId = source.TaskId, SourceRequestId = source.RequestId, source.Source, source.ContextJson }).ToArrayAsync(token);
        var result = new Dictionary<long, JsonObject>();
        foreach (var turn in turns)
        {
            var item = links.SingleOrDefault(item => item.Id == turn.AssignmentId) ?? throw new InvalidOperationException("Квитанция чата недоступна; состояние не подтверждено.");
            if (item.SourceProjectId != projectId || item.SourceTaskId != item.TaskId || item.Source is not ("WorkshopChat" or "PluginAction") ||
                item.RequestId != turn.Input.RequestId || item.SourceRequestId != turn.Input.RequestId ||
                item.ContextJson != JsonSerializer.Serialize(turn.Assignment, Json))
                throw new InvalidOperationException("Сохранённая квитанция не соответствует сообщению мастерской.");
            result[item.Id] = new JsonObject { ["status"] = item.State };
        }
        if (!lastOnly)
            foreach (var row in await db.DevelopmentAssignments.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.Id)).ToArrayAsync(token))
                result[row.Id] = View(row);
        return result;
    }
    internal async Task<JsonObject> ControlWorkshopAsync(Guid projectId, long id, Guid requestId, string action, int expectedRevision, CancellationToken token)
    {
        var row = await DemandWorkshopAsync(projectId, id, token);
        return JsonSerializer.SerializeToNode(await driver.ControlAsync(projectId, row.TaskId, row.Id, requestId, action, expectedRevision, token), Json)!.AsObject();
    }
    private static JsonObject View(DevelopmentAssignmentRecord row) => JsonSerializer.SerializeToNode(DevelopmentAssignmentStore.View(row), Json)!.AsObject();
}
