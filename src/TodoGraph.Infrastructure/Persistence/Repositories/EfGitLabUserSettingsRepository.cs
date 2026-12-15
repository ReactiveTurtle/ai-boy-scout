using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.GitLab;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfGitLabUserSettingsRepository(TodoGraphDbContext context) : IGitLabUserSettingsRepository
{
    private const int SettingsId = 1;

    public async Task<long?> GetUserIdAsync(CancellationToken cancellationToken) =>
        await context.GitLabUserSettings.AsNoTracking()
            .Where(settings => settings.Id == SettingsId)
            .Select(settings => settings.UserId)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task SetUserIdAsync(long? userId, CancellationToken cancellationToken)
    {
        var settings = await context.GitLabUserSettings.SingleOrDefaultAsync(
            item => item.Id == SettingsId,
            cancellationToken);
        if (settings is null)
        {
            context.GitLabUserSettings.Add(new GitLabUserSettingsRecord { Id = SettingsId, UserId = userId });
        }
        else
        {
            settings.UserId = userId;
        }

        await context.SaveChangesAsync(cancellationToken);
    }
}
