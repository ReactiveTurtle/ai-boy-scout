using ModuleContracts.GitWorkspaces;

namespace ModuleContracts.Plugins;

/// <summary>Host-owned local groups for read-only UI GETs. Concurrent callers may share preparation,
/// but joining closes before content is read. No retained result cache; never use for mutation validation.</summary>
public interface IPluginGitChangesReader
{
    Task<PluginGitChangesSnapshot> ReadAsync(Guid projectId, string directory, CancellationToken token);
}

public sealed record PluginGitChangesSnapshot(string Token, string? Head, string? Branch,
    GitDiffSnapshot Staged, GitDiffSnapshot Unstaged);
