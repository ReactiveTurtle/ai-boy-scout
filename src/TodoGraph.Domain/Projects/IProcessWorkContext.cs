using TodoGraph.Domain.Processes;

namespace TodoGraph.Domain.Projects;

/// <summary>Mutable context consumed by the process engine; a description/task is not its required owner.</summary>
public interface IProcessWorkContext
{
    Guid Id { get; }
    string? Title { get; }
    string Description { get; }
    string InitialDescription { get; }
    string? TaskNumber { get; }
    string? ParentBranch { get; }
    string? WorktreePath { get; }
    string? WorktreeBranch { get; }
    string? GitLabMergeRequestUrl { get; }
    bool IsArchived { get; }
    IReadOnlyList<ProjectTaskImage> Images { get; }
    ProcessRun? CurrentProcessRun { get; }
    void StartProcess(Process process);
    void RestoreProcessRun(ProcessRun run);
    void CompleteCurrentProcessStage(ProcessStageResult result);
    void RestartProcess(ProcessSnapshot snapshot, Guid stageId, string explanation);
    void ChangeProcess(ProcessSnapshot snapshot);
    void SubmitProcessUserResponse(string response);
    void ApplyProcessUpdate(string? title, string? description, string? taskNumber = null, string? parentBranch = null, string? gitLabMergeRequestUrl = null);
}
