namespace TodoGraph.Domain.Processes;

public sealed record ProcessStageResult(
    string? Title,
    string? Description,
    string? UserPrompt,
    string? Conclusion,
    string? RepeatReason,
    string? TaskNumber = null,
    string? ParentBranch = null)
{
    public string? WorkingDirectory { get; init; }
    public string? GitLabMergeRequestUrl { get; init; }
    public StageDecision? Decision { get; init; }
    public IReadOnlyList<ProcessArtifactResult> Artifacts { get; init; } = [];

    public ProcessStageResult WithoutUnchangedWorkingDirectory(string currentDirectory) =>
        WorkingDirectory is { } directory && Path.IsPathFullyQualified(directory) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentDirectory)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? this with { WorkingDirectory = null } : this;
}
