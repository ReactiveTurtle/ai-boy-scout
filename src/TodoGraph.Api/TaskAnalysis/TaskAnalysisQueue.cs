using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Api.Materials;
using System.Text.Json;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record RequestTaskAnalysis(Guid RequestId, string? Comment);
public sealed record TaskAnalysisImage(Guid Id, string FileName);
public sealed record TaskAnalysisView(long Id, Guid RequestId, Guid ProjectId, Guid TaskId, Guid RunId,
    Guid? AutomaticCompletionRunId, Guid? ActiveTaskId, string Source, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, Guid? SnapshotId, Guid? ChatId, string? ChatUrl, string? Error)
{
    public long? ContinuationOfId { get; init; }
    public bool Cumulative { get; init; }
    public int ProjectionVersion { get; init; } = 1;
    public int ExecutionVersion { get; init; } = 1;
    public string Mode { get; init; } = "Archive";
    public int Revision { get; init; }
    public string? PauseReason { get; init; }
    public string? Comment { get; init; }
    public IReadOnlyList<TaskAnalysisImage> Images { get; init; } = [];
    public static TaskAnalysisView From(TaskAnalysisRecord row) => new(row.Id, row.RequestId, row.ProjectId, row.TaskId,
        row.RunId, row.AutomaticCompletionRunId, row.ActiveTaskId, row.Source, row.Status, row.CreatedAt,
         row.StartedAt, row.CompletedAt, row.SnapshotId, row.ChatId, row.ChatId is { } chat ? $"/api/opencode/chats/{chat}" : null, row.Error) { Comment = row.Comment, ContinuationOfId = row.ContinuationOfId,
               Cumulative = row.Cumulative, Mode = row.Mode, ProjectionVersion = row.ProjectionVersion, ExecutionVersion = row.ExecutionVersion, Revision = row.Revision, PauseReason = row.PauseReason };
}
public sealed record TaskAnalysisLimits(int Passes, int Minutes);
public sealed record TaskAnalysisPage(IReadOnlyList<TaskAnalysisView> Items, long? NextCursor)
{
    public TaskAnalysisLimits? Limits { get; init; }
}
public sealed record TaskAnalysisDetail(TaskAnalysisView Analysis, string? Report, DateTimeOffset? CapturedAt, bool? IsInterim,
    IReadOnlyList<MaterialGap> Gaps, IReadOnlyList<TaskAnalysisFileRecord> Files)
{
    public bool CanContinue { get; init; }
    public long? ContinuationId { get; init; }
    public TaskAnalysisProgress? Progress { get; init; }
    public bool CanOptimize { get; init; }
    public bool CanEnableParallel { get; init; }
    public AnalysisNavigationProgress? Navigation { get; init; }
}
public sealed record AnalysisNavigationProgress(int HistoryPagesSeen, int HistoryPages, int OpenedResources, int CompletedSteps, string OverviewUrl,
    string[] OpenedLinks, string? CurrentSummary);

public sealed record TaskAnalysisProgress(int TotalFiles, int ProcessedFiles, int SavedConclusions, int BlockedConclusions,
    long ProcessedCharacters, long KnownCharacters, int UnmeasuredFiles, int BudgetPasses, int PassLimit, int MinuteLimit,
    string Phase, bool CanPause, bool CanResume)
{
    public int ProjectionVersion { get; init; } = 1;
    public int ConcurrencyLimit { get; init; } = 1;
    public int ActiveCalls { get; init; }
    public long ContiguousCharacters { get; init; }
    public IReadOnlyList<TaskAnalysisActiveOperation> ActiveOperations { get; init; } = [];
    public long OriginalCharacters { get; init; }
    public TaskAnalysisEstimate? Estimate { get; init; }
    public int? CurrentFileId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TaskAnalysisRepairProvenance? OutputRepair { get; init; }
}
public sealed record TaskAnalysisActiveOperation(long PassId, string Kind, string? ChatUrl);

/// <summary>Only schedules analysis. No process mutations, native chat calls or implicit task approvals.</summary>
public sealed class TaskAnalysisQueue(TodoGraphDbContext db, TaskAnalysisPolicy? policy = null)
{
    public async Task<TaskAnalysisPage?> ListAsync(Guid project, Guid task, long? before, CancellationToken token)
    {
        if (before is <= 0) throw new ArgumentException("Курсор должен быть положительным.");
        if (!await OwnsTaskAsync(project, task, token)) return null;
        var rows = await db.TaskAnalyses.AsNoTracking().Where(item => item.TaskId == task && item.ProjectId == project &&
                (before == null || item.Id < before)).OrderByDescending(item => item.Id).Take(21).ToArrayAsync(token);
        return new(rows.Take(20).Select(TaskAnalysisView.From).ToArray(), rows.Length > 20 ? rows[19].Id : null)
            { Limits = new(policy?.PassLimit ?? 100, policy?.MinuteLimit ?? 30) };
    }

    public async Task<TaskAnalysisDetail?> GetAsync(Guid project, Guid task, long id, CancellationToken token)
    {
        if (!await OwnsTaskAsync(project, task, token)) return null;
        var row = await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id && item.TaskId == task && item.ProjectId == project, token);
        if (row is null) return null;
        var input = row.InputJson is null ? null : JsonSerializer.Deserialize<TaskAnalysisInput>(row.InputJson, TaskAnalysisEvidence.Json);
        var files = await db.TaskAnalysisFiles.AsNoTracking().Where(item => item.AnalysisId == id).OrderBy(item => item.FileId).ToArrayAsync(token);
        var images = await db.AgentContextImages.AsNoTracking().Where(item => item.TaskAnalysisId == id)
            .OrderBy(item => item.Position).Select(item => new TaskAnalysisImage(item.Id, item.FileName)).ToArrayAsync(token);
        var child = await db.TaskAnalyses.AsNoTracking().Where(item => item.ContinuationOfId == id && item.ProjectId == project && item.TaskId == task)
            .Select(item => (long?)item.Id).SingleOrDefaultAsync(token);
        var pendingReview = row.Cumulative ? await db.TaskAnalysisPasses.AsNoTracking().Where(x => x.AnalysisId == id && x.Kind == "Review" && x.Status != "Completed")
            .OrderBy(x => x.Id).Select(x => x.SourcesJson).FirstOrDefaultAsync(token) : null;
        var repairing = row.Cumulative ? await db.TaskAnalysisPasses.AsNoTracking().Where(x => x.AnalysisId == id && x.Status != "Completed" && x.OutputRepairState != null)
            .OrderBy(x => x.Id).FirstOrDefaultAsync(token) : null;
        var active = row.ExecutionVersion == 2 ? await db.TaskAnalysisPasses.AsNoTracking().Where(p => p.AnalysisId == id && p.Status == "Running").OrderBy(p => p.Id).Take(4).ToArrayAsync(token) : [];
        var accepted = row.ExecutionVersion == 2 ? await (from range in db.TaskAnalysisRanges join receipt in db.TaskAnalysisReceipts on range.PassId equals receipt.PassId
            where range.AnalysisId == id select (long)(range.End - range.Offset)).SumAsync(token) : files.Sum(f => (long)f.AnalysisThrough);
        var estimate = row.Cumulative ? await TaskAnalysisEstimates.ReadAsync(db, row, files, token) : null;
        var navigationPass = row.Mode == TaskAnalysisNavigationMaterials.Mode ? await db.TaskAnalysisPasses.AsNoTracking().Where(p => p.AnalysisId == id && p.Kind == "Navigation").OrderByDescending(p => p.Id).FirstOrDefaultAsync(token) : null;
        var navigation = navigationPass == null ? null : JsonSerializer.Deserialize<AnalysisNavigationState>(navigationPass.SourcesJson, TaskAnalysisEvidence.Json);
        if (row.ExecutionVersion == 2 && row.Status is not ("Completed" or "Partial") && estimate != null)
            estimate = estimate with { State = "ParallelTimingUnmeasured", RemainingCharacters = Math.Max(0, files.Sum(f => (long)(f.ProjectionCharacters ?? 0)) - accepted), RemainingLowSeconds = null, RemainingHighSeconds = null, EstimatedCycleSeconds = null };
        return new(TaskAnalysisView.From(row) with { Images = images }, row.Report, input?.CapturedAt, input?.IsInterim, input?.Gaps ?? [], files)
        {
            ContinuationId = child,
            Navigation = row.Mode == TaskAnalysisNavigationMaterials.Mode ? new(navigation?.HistoryPages.Length ?? 0, navigation?.TotalHistoryPages ?? 0,
                navigation?.Opened.Length ?? 0, await db.TaskAnalysisPasses.CountAsync(p => p.AnalysisId == id && p.Kind == "Navigation" && p.Status == "Completed", token), TaskAnalysisNavigationMaterials.Initial(row),
                navigation?.Opened ?? [], await db.TaskAnalysisPasses.Where(p => p.AnalysisId == id && p.Kind == "Navigation" && p.Status == "Completed").OrderByDescending(p => p.Id).Select(p => p.Conclusion).FirstOrDefaultAsync(token)) : null,
            CanOptimize = policy?.NavigationEnabled != true && child is null && row.Cumulative && row.ProjectionVersion < TargetVersion(images.Length) && row.Status == "Paused" && row.SnapshotId != null && input != null,
            CanEnableParallel = policy?.NavigationEnabled != true && child == null && row.Cumulative && row.CumulativeInitialized && row.ProjectionVersion == 3 && row.ExecutionVersion == 1 && row.Status == "Paused" && images.Length == 0 && input != null && files.Length > 0 && files.All(f => f.ProjectionCharacters != null && f.ProjectionSha256 != null),
            CanContinue = row.Mode != TaskAnalysisNavigationMaterials.Mode && policy?.NavigationEnabled != true && !row.Cumulative && child is null && row.Status == "Partial" && row.ActiveTaskId is null && row.SnapshotId is not null &&
                input is not null && !string.IsNullOrWhiteSpace(row.Report) && files.Any(file => file.ReviewStatus != "Reviewed"),
            Progress = row.Mode == TaskAnalysisNavigationMaterials.Mode ? new(files.Length, 0, navigation == null ? 0 : await db.TaskAnalysisPasses.CountAsync(p => p.AnalysisId == id && p.Kind == "Navigation" && p.Status == "Completed", token),
                0, 0, 0, 0, row.BudgetPasses, row.PassLimit, row.MinuteLimit, "HistoryNavigation", row.Status == "Analyzing", row.Status == "Paused" && navigationPass?.Status is not ("CreatingChat" or "Rejected" or "OutcomeUnknown")) : row.Cumulative ? new(files.Length, files.Count(x => x.ProjectionCharacters != null && x.AnalysisThrough == x.ProjectionCharacters),
                await db.TaskAnalysisPasses.CountAsync(x => x.AnalysisId == id && x.Status == "Completed", token),
                await db.TaskAnalysisPasses.CountAsync(x => x.AnalysisId == id && x.BlockedReason != null, token),
                accepted, files.Sum(x => (long)(x.ProjectionCharacters ?? 0)), files.Count(x => x.ProjectionCharacters == null),
                row.BudgetPasses, row.PassLimit, row.MinuteLimit,
                repairing != null ? "OutputRepair" : row.ProjectionVersion >= 2 && files.Any(x => x.ProjectionCharacters == null) ? "Preparing" :
                    files.All(x => x.ProjectionCharacters != null && x.AnalysisThrough == x.ProjectionCharacters) ? "Synthesis" : "Review",
                 policy?.NavigationEnabled != true && row.Status == "Analyzing", policy?.NavigationEnabled != true && row.Status == "Paused" && child is null)
                  { ProjectionVersion = row.ProjectionVersion, OriginalCharacters = files.Sum(x => (long)x.Characters),
                      ContiguousCharacters = files.Sum(f => (long)f.AnalysisThrough), ConcurrencyLimit = row.ConcurrencyLimit, ActiveCalls = active.Length,
                      ActiveOperations = active.Select(p => new TaskAnalysisActiveOperation(p.Id, p.OutputRepairState == "Running" ? "OutputRepair" : p.Kind,
                          (p.OutputRepairState == "Running" ? p.OutputRepairChatId : p.ChatId) is { } chat ? $"/api/opencode/chats/{chat}" : null)).ToArray(),
                     OutputRepair = repairing?.OriginalAnswer is not { } raw ? null : new(TaskAnalysisOutputRepair.OriginalUrl(id, repairing.Id, project, task),
                         TaskAnalysisOutputRepair.Hash(raw), repairing.OutputRepairChatId is { } repairChat ? $"/api/opencode/chats/{repairChat}" : null),
                    CurrentFileId = pendingReview == null ? null : JsonSerializer.Deserialize<TaskAnalysisSlice[]>(pendingReview, TaskAnalysisEvidence.Json)?.FirstOrDefault()?.FileId,
                    Estimate = estimate } : null,
        };
    }

    public Task<AgentContextImageRecord?> ReadImageAsync(Guid project, Guid task, long id, Guid imageId, CancellationToken token) =>
        db.AgentContextImages.AsNoTracking().SingleOrDefaultAsync(image => image.Id == imageId && image.TaskAnalysisId == id &&
            db.TaskAnalyses.Any(item => item.Id == id && item.ProjectId == project && item.TaskId == task), token);

    public Task<TaskAnalysisRecord?> RequestAsync(Guid project, Guid task, Guid request, string? comment, CancellationToken token,
        IReadOnlyList<InboxImage>? images = null) => EnqueueAsync(project, task, request, null, comment, token, images);

    internal async Task<TaskAnalysisRecord?> EnqueueAsync(Guid project, Guid task, Guid request, Guid? completionRun, string? comment, CancellationToken token,
        IReadOnlyList<InboxImage>? images = null)
    {
        if (request == Guid.Empty) throw new ArgumentException("Нужен непустой RequestId.");
        if (comment?.Length > 4000) throw new ArgumentException("Комментарий к анализу должен быть не длиннее 4000 символов.");
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment;
        var files = (images ?? []).Select((file, index) => new AgentContextImageRecord { Position = index, FileName = file.Name,
            ContentType = file.Image.ContentType, Content = file.Image.ReadValidated() }).ToArray();
        if (completionRun is not null && (comment is not null || files.Length > 0)) throw new ArgumentException("Комментарий и изображения доступны только при ручном запуске анализа.");
        if (!await OwnsTaskAsync(project, task, token)) return null;
        // Same identity is always idempotent, even after the original analysis has finished.
        var existing = await ExistingAsync(task, request, completionRun, comment, files, token);
        if (existing is not null) return existing;
        var run = await db.ProcessRuns.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectTaskId == task &&
            item.Status != ProcessRunStatus.Superseded, token);
        if (run is null) throw new ArgumentException("У задачи ещё нет истории выполнения процесса.");
        if (completionRun is not null && (run.Id != completionRun || run.Status != ProcessRunStatus.Completed)) return null;
        var row = new TaskAnalysisRecord
        {
            RequestId = request, ProjectId = project, TaskId = task, RunId = run.Id,
            AutomaticCompletionRunId = completionRun, ActiveTaskId = task,
            Source = completionRun is null ? "Manual" : "Automatic", CreatedAt = DateTimeOffset.UtcNow,
            Comment = comment,
            Mode = policy?.NavigationEnabled != false ? TaskAnalysisNavigationMaterials.Mode : "Archive",
            Cumulative = policy?.NavigationEnabled != false ? false : policy?.CumulativeEnabled ?? true, PassLimit = policy?.PassLimit ?? 100, MinuteLimit = policy?.MinuteLimit ?? 30,
            ProjectionVersion = TargetVersion(files.Length),
        };
        row.Images.AddRange(files);
        db.TaskAnalyses.Add(row);
        try { await db.SaveChangesAsync(token); return row; }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            db.Entry(row).State = EntityState.Detached;
            foreach (var file in files) db.Entry(file).State = EntityState.Detached;
            // Unique indexes, not a process-local semaphore, protect two concurrent scopes/hosts.
            var winner = await ExistingAsync(task, request, completionRun, comment, files, token);
            if (winner is not null) return winner;
            throw;
        }
    }

    private async Task<TaskAnalysisRecord?> ExistingAsync(Guid task, Guid request, Guid? completion, string? comment, AgentContextImageRecord[] files, CancellationToken token)
    {
        var exact = await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.TaskId == task && item.RequestId == request, token);
        if (exact is not null)
        {
            if (exact.ContinuationOfId is not null) throw new InvalidOperationException("Этот RequestId уже относится к продолжению анализа. Повторите исходное действие.");
            var original = await db.AgentContextImages.AsNoTracking().Where(item => item.TaskAnalysisId == exact.Id).OrderBy(item => item.Position).ToArrayAsync(token);
            if (exact.Comment != comment || !SameImages(original, files))
                throw new InvalidOperationException("Запрос анализа уже сохранён с другим комментарием или изображениями. Повторите исходный запрос без изменений.");
            return exact;
        }
        if (completion is { } run)
        {
            var final = await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.AutomaticCompletionRunId == run, token);
            if (final is not null) return final;
        }
        var active = await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.ActiveTaskId == task, token);
        if (active is not null && (comment is not null || files.Length > 0))
        {
            var original = await db.AgentContextImages.AsNoTracking().Where(item => item.TaskAnalysisId == active.Id).OrderBy(item => item.Position).ToArrayAsync(token);
            if (active.Comment != comment || !SameImages(original, files))
                throw new InvalidOperationException("Анализ уже выполняется. Новый комментарий или изображения не добавлены; дождитесь завершения и запустите отдельный ручной анализ.");
        }
        return active;
    }

    private static bool SameImages(AgentContextImageRecord[] original, AgentContextImageRecord[] files) => original.Length == files.Length &&
        original.Zip(files).All(pair => pair.First.FileName == pair.Second.FileName && pair.First.ContentType == pair.Second.ContentType &&
            pair.First.Content.AsSpan().SequenceEqual(pair.Second.Content));

    private Task<bool> OwnsTaskAsync(Guid project, Guid task, CancellationToken token) =>
        db.Projects.AnyAsync(item => item.Id == project && item.Tasks.Any(value => value.Id == task), token);

    // Preserve the existing image path until the selected provider exposes a verifiable visual-token bound.
    private int TargetVersion(int images) => images > 0 ? Math.Min(2, policy?.ProjectionVersion ?? 3) : policy?.ProjectionVersion ?? 3;
}
