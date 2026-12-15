using Common.Domain;
using System.Globalization;
using System.Text.RegularExpressions;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Domain.Projects;

public sealed class ProjectTask : BaseEntity, IProcessWorkContext
{
    private readonly List<ProjectTaskImage> images = [];

    internal ProjectTask(string description)
    {
        Description = Required(description, nameof(description));
        InitialDescription = Description;
        TaskNumber = DetectTaskNumber(Description);
    }

    internal void AddImage(ProjectTaskImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        images.Add(image);
    }

    public string? Title { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public string InitialDescription { get; private set; } = string.Empty;
    public string? TaskNumber { get; private set; }
    public string? ParentBranch { get; private set; }
    public string? WorktreePath { get; private set; }
    public string? WorktreeBranch { get; private set; }
    public string? GitLabMergeRequestUrl { get; private set; }
    public bool IsArchived { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; } = DateTimeOffset.UtcNow;
    public ProcessRun? CurrentProcessRun { get; private set; }
    public IReadOnlyList<ProjectTaskImage> Images => images.AsReadOnly();

    public void Archive() => IsArchived = true;

    public void RestoreFromArchive() => IsArchived = false;

    public void StartProcess(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (process.IsDeleted)
            throw new InvalidOperationException("Процесс удалён из каталога. Выберите другой процесс.");
        if (CurrentProcessRun is not null)
            throw new InvalidOperationException("A ProjectTask can start only one ProcessRun.");

        CurrentProcessRun = ProcessRun.Start(process.CaptureSnapshot());
    }

    public void RestoreProcessRun(ProcessRun processRun)
    {
        ArgumentNullException.ThrowIfNull(processRun);
        if (CurrentProcessRun is not null && CurrentProcessRun.Id != processRun.Id)
            throw new InvalidOperationException("The ProjectTask already has a different ProcessRun.");

        CurrentProcessRun = processRun;
    }

    public void CompleteCurrentProcessStage(ProcessStageResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (CurrentProcessRun is null)
            throw new InvalidOperationException("The ProjectTask has not started a Process.");

        CurrentProcessRun.CompleteCurrentStage(this, result);
    }

    public void RestartProcess(ProcessSnapshot snapshot, Guid stageId, string explanation)
    {
        if (CurrentProcessRun is not { Status: ProcessRunStatus.Stopped or ProcessRunStatus.Completed } previous)
            throw new InvalidOperationException("Stop the current ProcessRun before refreshing its Process.");
        // A refresh continues the same work; switching to another process still clears the worktree.
        CurrentProcessRun = previous.Refresh(snapshot, stageId, explanation);
    }

    public void ChangeProcess(ProcessSnapshot snapshot)
    {
        if (CurrentProcessRun is not { Status: ProcessRunStatus.Stopped or ProcessRunStatus.Completed } previous)
            throw new InvalidOperationException("Stop the current ProcessRun before switching its Process.");
        if (snapshot.ProcessId == previous.Snapshot.ProcessId)
            throw new InvalidOperationException("Select a different Process. Use Update Process to refresh the current definition.");
        StartReplacement(ProcessRun.Start(snapshot));
    }

    private void StartReplacement(ProcessRun replacement)
    {
        CurrentProcessRun = replacement;
        WorktreePath = null;
        WorktreeBranch = null;
    }

    public void SubmitProcessUserResponse(string response)
    {
        if (CurrentProcessRun is null)
            throw new InvalidOperationException("The ProjectTask has not started a Process.");

        CurrentProcessRun.SubmitUserResponse(response);
    }

    public void ApplyProcessUpdate(string? title, string? description, string? taskNumber = null, string? parentBranch = null,
        string? gitLabMergeRequestUrl = null)
    {
        if (title is null && description is null && taskNumber is null && parentBranch is null && gitLabMergeRequestUrl is null)
            throw new ArgumentException("A process update must contain at least one metadata change.");

        var normalizedTitle = title is null ? null : Required(title, nameof(title));
        var normalizedDescription = description is null ? null : Required(description, nameof(description));
        var normalizedTaskNumber = taskNumber is null ? null : Required(taskNumber, nameof(taskNumber));
        var normalizedParentBranch = parentBranch is null ? null : Required(parentBranch, nameof(parentBranch));
        var ownMergeRequest = gitLabMergeRequestUrl is null ? null : TryGetGitLabMergeRequestUrl(gitLabMergeRequestUrl)
            ?? throw new ArgumentException("The task's own merge request must be an absolute HTTP(S) GitLab MR URL.", nameof(gitLabMergeRequestUrl));

        if (normalizedTitle is not null) Title = normalizedTitle;
        if (normalizedDescription is not null) Description = normalizedDescription;
        SetTaskContext(normalizedTaskNumber, normalizedParentBranch);
        if (ownMergeRequest is not null) GitLabMergeRequestUrl = ownMergeRequest;
    }

    public void UpdateDescription(string description)
        => UpdateDescription(description, []);

    public void UpdateDescription(string description, IReadOnlyList<ProjectTaskImage> additionalImages)
    {
        if (CurrentProcessRun is not null)
            throw new InvalidOperationException("A ProjectTask description cannot be edited after its ProcessRun has started.");
        if (additionalImages.Count > 0 && images.Concat(additionalImages).Sum(image => (long)image.Content.Length) > 25L * 1024 * 1024)
            throw new ArgumentException("Общий размер изображений задачи не должен превышать 25 МБ.");
        Description = Required(description, nameof(description));
        InitialDescription = Description;
        images.AddRange(additionalImages);
    }

    public void SetTaskContext(string? taskNumber, string? parentBranch)
    {
        if (taskNumber is not null) TaskNumber = Required(taskNumber, nameof(taskNumber));
        if (parentBranch is not null) ParentBranch = Required(parentBranch, nameof(parentBranch));
    }

    public void SetWorktree(string fullPath, string branchName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(branchName);
        if (!Path.IsPathFullyQualified(fullPath))
            throw new ArgumentException("A Worktree path must be absolute.", nameof(fullPath));
        WorktreePath = Path.GetFullPath(fullPath);
        WorktreeBranch = branchName.Trim();
    }

    private static string Required(string? value, string parameterName)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("Project task text is required.", parameterName);
        return normalized;
    }

    private static string? DetectTaskNumber(string description)
    {
        var match = Regex.Match(description, @"\b[A-Z][A-Z0-9]+-\d+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Value : null;
    }

    private static string? TryGetGitLabMergeRequestUrl(string value)
    {
        var normalized = value.Trim();
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !Uri.IsWellFormedUriString(normalized, UriKind.Absolute))
            return null;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var mergeRequestsIndex = Array.FindIndex(segments, segment => segment.Equals("merge_requests", StringComparison.OrdinalIgnoreCase));
        if (mergeRequestsIndex < 0 || mergeRequestsIndex == segments.Length - 1 ||
            !long.TryParse(segments[mergeRequestsIndex + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var iid) || iid <= 0)
            return null;

        return uri.AbsoluteUri;
    }
}
