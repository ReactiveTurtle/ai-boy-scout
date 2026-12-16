using ModuleContracts.GitWorkspaces;

// Запрещённый прежний путь: фоновые индикаторы должны использовать только общий membership SDK.
internal sealed class ObservationForbiddenIdentity : IGitWorktreeIdentityReader
{
    public Task<GitWorktreeIdentity> ReadAsync(string repositoryPath, string directory, CancellationToken token) =>
        throw new InvalidOperationException("Observer attempted a per-card Git identity read.");
}
