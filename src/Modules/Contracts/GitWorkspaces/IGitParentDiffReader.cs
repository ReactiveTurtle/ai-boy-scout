namespace ModuleContracts.GitWorkspaces;

/// <summary>Read-only total changes from merge-base(HEAD, automatically detected parent branch)
/// to working files, including untracked non-ignored files. Local reflog/graph detection is a
/// heuristic: ambiguity/missing history is explicit. Never selects upstream/main by convention,
/// fetches, or writes HEAD/index/refs/config. Parent is not the HEAD^1 commit.</summary>
public interface IGitParentDiffReader
{
    Task<GitDiffSnapshot> ReadParentChangesAsync(string repositoryPath, string directory, CancellationToken token);
}
