using ModuleContracts.GitWorkspaces;

// The launch HTTP/native regression must still work when the unrelated full Git scan is unavailable.
internal sealed class ForbiddenFullStatusReader : IGitWorktreeReader
{
    public Task<GitStatusSnapshot> ReadStatusAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token) => throw new Exception("Launch called forbidden full Git-status");
    public Task<GitDiffSnapshot> ReadDiffAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token) => throw new Exception("Launch called forbidden full Git-diff");
    public Task<GitDiffSnapshot> ReadChangesAsync(string repositoryPath, string directory, string comparison, CancellationToken token) => throw new Exception("Launch called forbidden full Git-changes");
}
