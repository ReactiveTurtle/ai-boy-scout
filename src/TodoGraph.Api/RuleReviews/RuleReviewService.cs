using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

public sealed record PreviewRuleSources(IReadOnlyList<string> Paths, Guid? TaskId);
public sealed record ExpectedRuleSource(string Path, string Sha256);
public sealed record ApproveProjectRules(int ExpectedVersion, IReadOnlyList<ProjectReviewRule> Rules,
    IReadOnlyList<ExpectedRuleSource> Sources, bool EmptySetApproved, Guid? TaskId);
public sealed record SetProjectReviewPolicy(int ExpectedRevision, bool Enabled, Guid RuleSetId, Guid ProcessId,
    Guid EntryStageId, string Model, string? Variant, IReadOnlyList<string> InputPaths)
{
    public IReadOnlyList<Guid>? ProtectedStageIds { get; init; }
}
public sealed record ReviewGenerationView(Guid Id, Guid RuleSetId, int Number, int Revision, string Fingerprint,
    IReadOnlyList<RuleCheckReport> Reports, IReadOnlyList<RuleReviewDecision> Decisions, IReadOnlyList<RuleReviewDecisionEvent> DecisionHistory, IReadOnlyList<ReviewAttemptView> Attempts);
public sealed record ReviewAttemptView(Guid Id, string RuleId, int Number, string Phase, string? Error, string? ChatUrl);
public sealed record TaskRuleReviewView(bool Required, int Revision, Guid? RuleSetId, string? Error,
    RuleReviewGateResult? Gate, Guid? CurrentGenerationId, IReadOnlyList<ReviewGenerationView> Generations,
    Guid? RunId, Guid? StageExecutionId, IReadOnlyList<RuleReviewReworkRoute> ReworkRoutes, IReadOnlyList<string> InputPaths, string? Model, string? Variant, Guid? EntryStageId)
{
    public IReadOnlyList<Guid> ProtectedStageIds { get; init; } = [];
    public bool ExplicitBoundary { get; init; }
}
public sealed record RuleReviewReworkRoute(string Id, string Label);
public sealed record RequestRuleFindingFix(Guid ExpectedRunId, Guid ExpectedExecutionId, Guid GenerationId, int ExpectedGenerationRevision,
    string RuleId, Guid FindingId, string TransitionId, string Comment);
public sealed record ProjectRuleSetView(Guid Id, int Version, IReadOnlyList<ProjectReviewRule> Rules, IReadOnlyList<RuleSource> Sources, bool EmptySetApproved);
public sealed record ProjectReviewPolicyView(int Revision, bool Enabled, Guid RuleSetId, Guid ProcessId, Guid EntryStageId, string Model, string? Variant, IReadOnlyList<string> InputPaths)
{
    public IReadOnlyList<Guid> ProtectedStageIds { get; init; } = [];
    public bool ExplicitBoundary { get; init; }
}
public sealed record ProjectRuleReviewView(ProjectRuleSetView? RuleSet, ProjectReviewPolicyView? Policy);

public sealed class RuleReviewService(TodoGraphDbContext db, IProjectRepository projects, IProcessRunRepository runs, IProcessRepository processes)
{
    public async Task<ProjectRuleReviewView?> ProjectAsync(Guid project, CancellationToken token)
    {
        if (!await db.Projects.AnyAsync(x => x.Id == project, token)) return null;
        var set = await db.ProjectRuleSets.AsNoTracking().Where(x => x.ProjectId == project).OrderByDescending(x => x.Version).FirstOrDefaultAsync(token);
        var policy = await db.ProjectRuleReviewPolicies.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == project, token);
        var binding = policy is null ? null : RuleReviewJson.Read<RuleReviewBinding>(policy.BindingJson);
        return new(set is null ? null : new(set.Id, set.Version, RuleReviewJson.Read<ProjectReviewRule[]>(set.RulesJson), RuleReviewJson.Read<RuleSource[]>(set.SourcesJson), set.EmptySetApproved),
            policy is null ? null : new(policy.Revision, policy.Enabled, policy.RuleSetId, binding!.ProcessId, binding.EntryStageId, policy.Model, policy.Variant, RuleReviewJson.Read<string[]>(policy.InputPathsJson))
            { ProtectedStageIds = binding.ProtectedStageIds, ExplicitBoundary = binding.Mode == RuleReviewBoundaryMode.ExplicitStages });
    }

    public async Task<RuleSource[]> SourcesAsync(Guid project, PreviewRuleSources request, CancellationToken token)
    {
        var folder = await projects.GetByIdAsync(project, token) ?? throw new ArgumentException("Проект не найден.");
        var directory = folder.FullPath;
        if (request.TaskId is { } taskId)
        {
            var task = await projects.GetWorkContextAsync(project, taskId, token) ?? throw new ArgumentException("Рабочий контекст не принадлежит проекту.");
            directory = (await runs.GetForProjectTaskAsync(taskId, token))?.WorkingDirectory ?? task.WorktreePath ?? directory;
        }
        return await RuleReviewInputs.SourcesAsync(directory, request.Paths, token);
    }

    public async Task<ProjectRuleSetView> ApproveAsync(Guid project, ApproveProjectRules request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request.Sources);
        if (request.Sources.Any(source => source is null || string.IsNullOrWhiteSpace(source.Path) || string.IsNullOrWhiteSpace(source.Sha256)))
            throw new ArgumentException("Укажите просмотренные редакции источников.");
        var sources = await SourcesAsync(project, new(request.Sources.Select(x => x.Path).ToArray(), request.TaskId), token);
        if (sources.Any(source => request.Sources.Single(x => x.Path == source.Path).Sha256 != source.Sha256))
            throw new InvalidOperationException("Источник изменился после просмотра. Прочитайте новую редакцию перед утверждением.");
        var row = await new RuleReviewRepository(db).ApproveAsync(project, request.ExpectedVersion, request.Rules, sources, request.EmptySetApproved, token);
        return new(row.Id, row.Version, request.Rules, sources, row.EmptySetApproved);
    }

    public async Task SetPolicyAsync(Guid project, SetProjectReviewPolicy request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request.InputPaths);
        var set = await db.ProjectRuleSets.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == project && x.Id == request.RuleSetId, token)
            ?? throw new ArgumentException("Сначала утвердите набор правил этого проекта.");
        var process = await processes.GetByIdAsync(request.ProcessId, token) ?? throw new ArgumentException("Процесс не найден.");
        var row = await db.ProjectRuleReviewPolicies.SingleOrDefaultAsync(x => x.ProjectId == project, token);
        if ((row?.Revision ?? 0) != request.ExpectedRevision) throw new InvalidOperationException("Политика проекта изменилась.");
        var previous = row is null ? null : RuleReviewJson.Read<RuleReviewBinding>(row.BindingJson);
        var binding = Bind(process.CaptureSnapshot(), request.EntryStageId, request.ProtectedStageIds, previous);
        if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 256 || request.Variant?.Length > 128 || request.InputPaths.Count is < 1 or > 100)
            throw new ArgumentException("Нужны модель и явно выбранные входные пути.");
        foreach (var path in request.InputPaths) RuleReviewInputs.Relative(path);
        if (row is null) { row = new() { ProjectId = project }; db.ProjectRuleReviewPolicies.Add(row); }
        row.Enabled = request.Enabled; row.RuleSetId = set.Id; row.BindingJson = RuleReviewJson.Write(binding);
        row.Model = request.Model; row.Variant = request.Variant; row.InputPathsJson = RuleReviewJson.Write(request.InputPaths); row.Revision++;
        await db.SaveChangesAsync(token);
    }

    public async Task<TaskRuleReviewView?> TaskAsync(Guid project, Guid task, CancellationToken token)
    {
        if (!await WorkContextQueries.OwnsAsync(db, project, task, token, includeArchived: true)) return null;
        var requirement = await db.TaskRuleReviews.AsNoTracking().SingleOrDefaultAsync(x => x.TaskId == task && x.ProjectId == project, token);
        if (requirement is null) return new(false, 0, null, null, null, null, [], null, null, [], [], null, null, null);
        var run = await runs.GetForProjectTaskAsync(task, token);
        var boundary = RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson);
        var gate = run is null ? new RuleReviewGateResult([new("NotStarted", null, "Запуск задачи ещё не начат.")], false)
            : !RuleReviewProcessBoundary.Matches(RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson), run.Snapshot)
                ? new([new("BindingChanged", null, "Подтвердите привязку ревью к текущему процессу.")], false)
                : await RuleReviewRuntime.EvaluateLiveAsync(db, requirement, run, token);
        var generations = await db.RuleReviewGenerations.AsNoTracking().Where(x => x.TaskId == task).OrderByDescending(x => x.Number).ToArrayAsync(token);
        var ids = generations.Select(x => x.Id).ToArray();
        var attempts = await db.RuleReviewAttempts.AsNoTracking().Where(x => ids.Contains(x.GenerationId)).ToArrayAsync(token);
        return new(true, requirement.Revision, requirement.RuleSetId, requirement.Error, gate, requirement.CurrentGenerationId,
            generations.Select(g => new ReviewGenerationView(g.Id, g.RuleSetId, g.Number, g.Revision, g.Fingerprint,
                RuleReviewJson.Read<RuleCheckReport[]>(g.ReportsJson), RuleReviewJson.Read<RuleReviewDecision[]>(g.DecisionsJson), RuleReviewJson.Read<RuleReviewDecisionEvent[]>(g.DecisionEventsJson),
                attempts.Where(a => a.GenerationId == g.Id).OrderBy(a => a.RuleId).ThenBy(a => a.Number)
                    .Select(a => new ReviewAttemptView(a.Id, a.RuleId, a.Number, a.Phase, a.Error, a.ChatId is { } chat ? $"/api/opencode/chats/{chat}" : null)).ToArray())).ToArray(),
            run?.Id, run?.CurrentStageExecutionId, run?.CurrentStageSnapshot?.Workflow?.Transitions.Where(x => RuleReviewProcessBoundary.IsReworkRoute(boundary, run.Snapshot, x))
                .Select(x => new RuleReviewReworkRoute(x.Id, x.Label ?? x.Condition ?? "Безусловный переход")).ToArray() ?? [], RuleReviewJson.Read<string[]>(requirement.InputPathsJson), requirement.Model, requirement.Variant, boundary.EntryStageId)
            { ProtectedStageIds = boundary.ProtectedStageIds, ExplicitBoundary = boundary.Mode == RuleReviewBoundaryMode.ExplicitStages };
    }

    public async Task<bool> BeforeStageAsync(Guid project, Guid task, ProcessRun run, CancellationToken token)
    {
        var requirement = await db.TaskRuleReviews.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == project && x.TaskId == task, token);
        if (requirement is null) return true;
        var binding = RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson);
        if (!RuleReviewProcessBoundary.Matches(binding, run.Snapshot)) { await ErrorAsync(requirement, "Подтвердите привязку обязательного ревью к изменившемуся процессу.", token); return false; }
        if (run.CurrentStageId != binding.EntryStageId && !(run.CurrentStageId is { } current && binding.ProtectedStageIds.Contains(current))) return true;
        var ready = await PrepareAsync(project, task, token);
        if (ready) await RuleReviewRuntime.AttachConstraintAsync(db, task, run, token);
        return ready;
    }

    public async Task<bool> PrepareAsync(Guid project, Guid task, CancellationToken token)
    {
        if (!await OwnsAsync(project, task, token)) throw new ArgumentException("Задача не принадлежит проекту.");
        var requirement = await db.TaskRuleReviews.AsNoTracking().SingleOrDefaultAsync(x => x.TaskId == task && x.ProjectId == project, token)
            ?? throw new ArgumentException("Для задачи обязательное ревью не включено.");
        var run = await runs.GetForProjectTaskAsync(task, token) ?? throw new InvalidOperationException("Задача ещё не запущена.");
        if (run.Status is ProcessRunStatus.Completed or ProcessRunStatus.Superseded or ProcessRunStatus.Stopping or ProcessRunStatus.Stopped)
            throw new InvalidOperationException("Новые проверки создаются только для активной задачи; остановка и завершение не отменяются.");
        try
        {
            if (!RuleReviewProcessBoundary.Matches(RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson), run.Snapshot))
                throw new InvalidOperationException("Привязка ревью к процессу требует подтверждения.");
            var input = await RuleReviewRuntime.CaptureAsync(db, requirement, run, token);
            var current = await db.RuleReviewGenerations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requirement.CurrentGenerationId, token);
            if (current?.Fingerprint != input.Fingerprint)
            {
                current = await new RuleReviewRepository(db).PublishAsync(task, run.Id, requirement.Revision, input, token);
                requirement.CurrentGenerationId = current.Id;
            }
            if (requirement.Error is not null) await ErrorAsync(requirement, null, token);
            return (await new RuleReviewRepository(db).EvaluateAsync(requirement, true, true, token)).Allowed;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException)
        { await ErrorAsync(requirement, error.Message, token); return false; }
    }

    public async Task DecideAsync(Guid project, Guid task, Guid generation, int revision, RuleReviewDecision decision, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (!await OwnsAsync(project, task, token)) throw new ArgumentException("Задача не принадлежит проекту.");
        Guid? verified = null;
        if (decision.Kind == RuleReviewDecisionKind.FixVerified)
        {
            var requirement = await db.TaskRuleReviews.AsNoTracking().SingleAsync(x => x.TaskId == task && x.ProjectId == project, token);
            var run = await runs.GetForProjectTaskAsync(task, token) ?? throw new InvalidOperationException("Запуск отсутствует.");
            var input = await RuleReviewRuntime.CaptureAsync(db, requirement, run, token);
            var current = await db.RuleReviewGenerations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requirement.CurrentGenerationId && x.Fingerprint == input.Fingerprint, token)
                ?? throw new InvalidOperationException("Нужна свежая повторная проверка исправленного кода.");
            verified = current.Id;
        }
        await new RuleReviewRepository(db).DecideAsync(task, generation, revision, decision, verified, token);
    }
    public async Task RetryAsync(Guid project, Guid task, Guid generation, int revision, string rule, CancellationToken token)
    {
        if (!await OwnsAsync(project, task, token)) throw new ArgumentException("Задача не принадлежит проекту.");
        await new RuleReviewRepository(db).RetryAsync(task, generation, revision, rule, token);
    }
    public async Task AdoptAsync(Guid project, Guid task, int revision, Guid setId, Guid entryStage, IReadOnlyList<string> inputPaths, string model, string? variant, CancellationToken token,
        IReadOnlyList<Guid>? protectedStageIds = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        if (!await OwnsAsync(project, task, token)) throw new ArgumentException("Задача не принадлежит проекту.");
        var set = await db.ProjectRuleSets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == setId && x.ProjectId == project, token)
            ?? throw new ArgumentException("Набор правил не принадлежит проекту.");
        var requirement = await db.TaskRuleReviews.SingleAsync(x => x.TaskId == task && x.ProjectId == project, token);
        if (requirement.Revision != revision) throw new InvalidOperationException("Обязательство задачи изменилось.");
        var run = await runs.GetForProjectTaskAsync(task, token) ?? throw new InvalidOperationException("Задача не запущена.");
        if (run.Status is ProcessRunStatus.Completed or ProcessRunStatus.Superseded) throw new InvalidOperationException("Завершённую задачу нельзя перепривязать к новым правилам.");
        if (inputPaths.Count is < 1 or > 100 || string.IsNullOrWhiteSpace(model) || model.Length > 256 || variant?.Length > 128) throw new ArgumentException("Нужны явно подтверждённые входные пути и модель.");
        foreach (var path in inputPaths) RuleReviewInputs.Relative(path);
        var previous = RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson);
        requirement.BindingJson = RuleReviewJson.Write(Bind(run.Snapshot, entryStage, protectedStageIds, previous));
        var paths = RuleReviewJson.Write(inputPaths);
        if (requirement.RuleSetId != set.Id || requirement.InputPathsJson != paths || requirement.Model != model || requirement.Variant != variant)
            requirement.CurrentGenerationId = null;
        requirement.RuleSetId = set.Id; requirement.InputPathsJson = paths; requirement.Model = model; requirement.Variant = variant;
        requirement.Revision++; requirement.Error = null; await db.SaveChangesAsync(token);
    }
    public async Task<object> ReadMaterialAsync(Guid project, Guid task, Guid generationId, string path, int offset, int length, CancellationToken token)
    {
        if (!await WorkContextQueries.OwnsAsync(db, project, task, token, includeArchived: true)) throw new ArgumentException("Задача не принадлежит проекту.");
        var generation = await db.RuleReviewGenerations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == generationId && x.TaskId == task, token)
            ?? throw new ArgumentException("Снимок не принадлежит задаче.");
        var file = RuleReviewJson.Read<ReviewInputSnapshot>(generation.SnapshotJson).Files.SingleOrDefault(x => x.Path == path)
            ?? throw new ArgumentException("Материал отсутствует в снимке.");
        if (offset < 0 || offset > file.Content.Length || length is < 1 or > 16384) throw new ArgumentException("Недопустимый диапазон.");
        var end = offset + Math.Min(length, file.Content.Length - offset);
        return new { file.Path, file.Sha256, offset, end, text = file.Content[offset..end], totalCharacters = file.Content.Length };
    }
    public async Task RequestFixAsync(Guid projectId, Guid taskId, RequestRuleFindingFix request, IArtifactCommentRepository comments, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new ArgumentException("Проект не найден.");
        var task = await projects.GetWorkContextAsync(projectId, taskId, token) ?? throw new ArgumentException("Рабочий контекст не принадлежит проекту.");
        var run = await runs.GetForProjectTaskAsync(taskId, token) ?? throw new InvalidOperationException("Задача не запущена.");
        var generation = await db.RuleReviewGenerations.AsNoTracking().SingleAsync(x => x.Id == request.GenerationId && x.TaskId == taskId, token);
        var requirement = await db.TaskRuleReviews.AsNoTracking().SingleAsync(x => x.TaskId == taskId, token);
        if (run.Id != request.ExpectedRunId || run.CurrentStageExecutionId != request.ExpectedExecutionId ||
            requirement.CurrentGenerationId != generation.Id || generation.Revision != request.ExpectedGenerationRevision ||
            run.Status is not (ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser)) throw new InvalidOperationException("Ревью или выполнение задачи изменилось.");
        var finding = RuleReviewJson.Read<RuleCheckReport[]>(generation.ReportsJson).SingleOrDefault(x => x.RuleId == request.RuleId)?.Findings.SingleOrDefault(x => x.Id == request.FindingId)
            ?? throw new ArgumentException("Находка отсутствует в текущем ревью.");
        if (string.IsNullOrWhiteSpace(request.Comment) || request.Comment.Length > 8000) throw new ArgumentException("Опишите согласованную доработку.");
        var binding = RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson);
        var route = run.CurrentStageSnapshot?.Workflow?.Transitions.SingleOrDefault(x => x.Id == request.TransitionId && RuleReviewProcessBoundary.IsReworkRoute(binding, run.Snapshot, x));
        if (route is null)
            throw new ArgumentException("Выберите существующий маршрут доработки текущего этапа.");
        var latest = run.LatestMarkdownArtifactIds().ToHashSet();
        var document = run.Artifacts.SingleOrDefault(x => latest.Contains(x.Id) && x.DocumentType == ArtifactDocumentType.EngineeringDecisions)
            ?? throw new InvalidOperationException("Сначала нужен опубликованный документ инженерных решений для существующего цикла замечаний.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await db.RuleReviewGenerations.Where(x => x.Id == generation.Id && x.Revision == request.ExpectedGenerationRevision &&
                db.TaskRuleReviews.Any(r => r.TaskId == taskId && r.CurrentGenerationId == x.Id))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Revision, x => x.Revision + 1), token) != 1)
            throw new InvalidOperationException("Редакция находки изменилась до передачи в доработку.");
        var text = $"Пользователь передал находку ревью по правилу {request.RuleId}. Finding ID: {finding.Id}; snapshot: {generation.Id}.\n{finding.Description}\n{finding.Location.Path}:{finding.Location.Offset}+{finding.Location.Length}\nСогласованная доработка: {request.Comment}";
        var comment = await comments.AddAsync(run.Id, document.Id, text, null, token);
        run.RecordReviewFeedback(request.ExpectedExecutionId, text, [comment.Id]);
        task.RestoreProcessRun(run);
        if (run.Status == ProcessRunStatus.WaitingForUser) task.SubmitProcessUserResponse(text);
        task.CompleteCurrentProcessStage(new(null, null, null, text, null) { Decision = new(route.RequiresCompletion, "Пользователь запросил доработку конкретной находки.", request.TransitionId) });
        await runs.SaveAsync(taskId, run, token); await transaction.CommitAsync(token);
    }
    private static RuleReviewBinding Bind(ProcessSnapshot snapshot, Guid entryStage, IReadOnlyList<Guid>? selected, RuleReviewBinding? previous)
    {
        if (selected is null && previous?.Mode is { } mode && mode != RuleReviewBoundaryMode.ExplicitStages)
            throw new InvalidOperationException("Неизвестная граница ревью требует явного подтверждения.");
        // An old client omitting the additive field cannot silently downgrade an
        // already explicit policy or erase the protected set on another edit.
        selected ??= previous?.Mode == RuleReviewBoundaryMode.ExplicitStages ? previous.ProtectedStageIds : null;
        return selected is null ? RuleReviewProcessBoundary.Bind(snapshot, entryStage) : RuleReviewProcessBoundary.BindExplicit(snapshot, entryStage, selected);
    }
    public async Task ReconcileAsync(Guid project, Guid task, Guid attemptId, Guid chatId, int expectedRevision, ModuleContracts.Sessions.IChatSessions chats, CancellationToken token)
    {
        if (!await OwnsAsync(project, task, token)) throw new ArgumentException("Задача не принадлежит проекту.");
        var attempt = await db.RuleReviewAttempts.AsNoTracking().SingleAsync(x => x.Id == attemptId, token);
        var generation = await db.RuleReviewGenerations.AsNoTracking().SingleAsync(x => x.Id == attempt.GenerationId && x.TaskId == task, token);
        var chat = await chats.GetAsync(chatId, token) ?? throw new ArgumentException("Зарегистрированный чат не найден.");
        var input = RuleReviewJson.Read<ReviewInputSnapshot>(generation.SnapshotJson);
        if (chat.Title != $"Ревью правила {attempt.RuleId} · {attempt.Id:N}" || Path.GetFullPath(chat.Directory) != Path.GetFullPath(input.Directory))
            throw new ArgumentException("Чат не принадлежит этой попытке и каталогу.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (await db.RuleReviewAttempts.Where(x => x.Id == attemptId && x.Phase == "NeedsReconciliation" && x.LeaseUntil <= now &&
                db.TaskRuleReviews.Any(t => t.TaskId == task && t.CurrentGenerationId == x.GenerationId))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.ChatId, chatId).SetProperty(x => x.Phase, "Reviewing").SetProperty(x => x.Error, (string?)null), token) != 1 ||
            await db.RuleReviewGenerations.Where(x => x.Id == generation.Id && x.Revision == expectedRevision)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Revision, x => x.Revision + 1), token) != 1)
            throw new InvalidOperationException("Попытка или редакция проверки изменилась.");
        await transaction.CommitAsync(token);
    }
    private Task<bool> OwnsAsync(Guid project, Guid task, CancellationToken token) => WorkContextQueries.OwnsAsync(db, project, task, token);
    private async Task ErrorAsync(TaskRuleReviewRecord row, string? error, CancellationToken token)
    {
        if (row.Error == error) return;
        await db.TaskRuleReviews.Where(x => x.TaskId == row.TaskId && x.Revision == row.Revision)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Error, error), token);
    }
}
