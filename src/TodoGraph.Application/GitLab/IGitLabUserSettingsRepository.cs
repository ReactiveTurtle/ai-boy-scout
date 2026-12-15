namespace TodoGraph.Application.GitLab;

public interface IGitLabUserSettingsRepository
{
    Task<long?> GetUserIdAsync(CancellationToken cancellationToken);
    Task SetUserIdAsync(long? userId, CancellationToken cancellationToken);
}
