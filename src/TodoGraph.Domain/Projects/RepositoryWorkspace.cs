using Common.Domain;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Domain.Projects;

/// <summary>Persisted logical work context at a repository/directory address. Not proof of native lifetime identity.</summary>
public sealed class RepositoryWorkspace : BaseEntity, IProcessWorkContext
{
    private RepositoryWorkspace() { }
    public Guid ProjectId { get; private set; }
    public string RepositoryPath { get; private set; } = "";
    public string Scope { get; private set; } = "";
    public string? WorktreePath { get; private set; }
    public string? WorktreeBranch { get; private set; }
    public string? Title { get; private set; }
    public string Description { get; private set; } = "";
    public string InitialDescription { get; private set; } = "";
    public string? RefinedDescription { get; private set; }
    string IProcessWorkContext.Description => RefinedDescription ?? Description;
    public string? TaskNumber { get; private set; }
    public string? ParentBranch { get; private set; }
    public string? GitLabMergeRequestUrl { get; private set; }
    public bool IsArchived { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.UtcNow;
    public ProcessRun? CurrentProcessRun { get; private set; }
    public IReadOnlyList<ProjectTaskImage> Images => [];

    public static RepositoryWorkspace Create(Guid projectId, string repository, string directory, string scope, string? branch) =>
        new() { ProjectId = projectId, RepositoryPath = Path.GetFullPath(repository), WorktreePath = Path.GetFullPath(directory), Scope = scope, WorktreeBranch = branch };

    public void SetDescription(long expectedRevision, string? description)
    {
        if (expectedRevision != Revision) throw new InvalidOperationException("Контекст worktree изменился. Обновите страницу.");
        if (description?.Length > 32000) throw new ArgumentException("Описание не должно превышать 32000 символов.");
        Description = description?.Trim() ?? "";
        InitialDescription = Description;
        RefinedDescription = null;
        Touch();
    }
    public void StartProcess(Process process)
    {
        if (process.IsDeleted) throw new InvalidOperationException("Процесс удалён из каталога.");
        if (CurrentProcessRun is not null) throw new InvalidOperationException("Сначала остановите или завершите текущий запуск.");
        CurrentProcessRun = ProcessRun.Start(process.CaptureSnapshot());
        CurrentProcessRun.BindWorkspaceDirectory(WorktreePath!);
    }
    public void RestoreProcessRun(ProcessRun run)
    {
        if (CurrentProcessRun is not null && CurrentProcessRun.Id != run.Id) throw new InvalidOperationException("Worktree уже связан с другим запуском.");
        CurrentProcessRun = run;
        run.BindWorkspaceDirectory(WorktreePath!);
    }
    public void CompleteCurrentProcessStage(ProcessStageResult result)
    {
        if (result.WorkingDirectory is { } directory && !SamePath(directory, WorktreePath!))
            throw new InvalidOperationException("Процесс не может перенести владельца работы в другую папку. Откройте другой worktree явно.");
        (CurrentProcessRun ?? throw new InvalidOperationException("Процесс не запущен.")).CompleteCurrentStage(this, result);
    }
    public void RestartProcess(ProcessSnapshot snapshot, Guid stageId, string explanation)
    {
        DemandFinished(); CurrentProcessRun = CurrentProcessRun!.Refresh(snapshot, stageId, explanation); CurrentProcessRun.BindWorkspaceDirectory(WorktreePath!);
    }
    public void ChangeProcess(ProcessSnapshot snapshot)
    {
        DemandFinished(); CurrentProcessRun = ProcessRun.Start(snapshot); CurrentProcessRun.BindWorkspaceDirectory(WorktreePath!); // Changing a helper never resets Git.
    }
    public void SubmitProcessUserResponse(string response) => (CurrentProcessRun ?? throw new InvalidOperationException("Процесс не запущен.")).SubmitUserResponse(response);
    public void ApplyProcessUpdate(string? title, string? description, string? taskNumber = null, string? parentBranch = null, string? gitLabMergeRequestUrl = null)
    {
        if (title is not null) Title = title.Trim();
        if (description is not null) RefinedDescription = description.Trim(); // Agent output is not attributed to the human composer.
        if (taskNumber is not null) TaskNumber = taskNumber.Trim();
        if (parentBranch is not null) ParentBranch = parentBranch.Trim();
        if (gitLabMergeRequestUrl is not null)
        {
            if (!Uri.TryCreate(gitLabMergeRequestUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.AbsolutePath.Contains("/merge_requests/", StringComparison.Ordinal))
                throw new ArgumentException("Укажите HTTP(S) URL собственного merge request.");
            GitLabMergeRequestUrl = uri.AbsoluteUri;
        }
        Touch();
    }
    private void DemandFinished()
    { if (CurrentProcessRun?.Status is not (ProcessRunStatus.Stopped or ProcessRunStatus.Completed)) throw new InvalidOperationException("Сначала остановите или завершите текущий процесс."); }
    private void Touch() { Revision++; UpdatedAt = DateTimeOffset.UtcNow; }
    private static bool SamePath(string left, string right) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
