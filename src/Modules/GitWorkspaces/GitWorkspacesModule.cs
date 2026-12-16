using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.GitWorkspaces;
using GitWorkspaces.Persistence;

namespace GitWorkspaces;

/// <summary>Composition belongs to AppHost, never to another feature module.</summary>
public static class GitWorkspacesModule
{
    public static IServiceCollection AddGitWorkspaces(this IServiceCollection services)
    {
        services.AddSingleton<GitStatusReader>();
        services.AddSingleton<IGitStatusReader>(provider => provider.GetRequiredService<GitStatusReader>());
        services.AddSingleton<GitDiffReader>();
        services.AddSingleton<IGitDiffReader>(provider => provider.GetRequiredService<GitDiffReader>());
        services.AddSingleton<GitWorktreeReader>();
        services.AddSingleton<IGitWorktreeReader>(provider => provider.GetRequiredService<GitWorktreeReader>());
        services.AddSingleton<IGitWorktreeIdentityReader, GitWorktreeIdentityReader>();
        services.AddSingleton<IGitWorktreeMembershipReader, GitWorktreeMembershipReader>();
        services.AddSingleton<IGitParentDiffReader>(provider => provider.GetRequiredService<GitWorktreeReader>());
        services.AddSingleton<IGitParentMetadataReader, GitParentMetadataReader>();
        services.AddSingleton<IGitFileContextReader>(provider => provider.GetRequiredService<GitWorktreeReader>());
        services.AddSingleton<IGitReviewFileReader>(provider => provider.GetRequiredService<GitWorktreeReader>());
        services.AddSingleton<IGitWorktreeSummaryReader, GitWorktreeSummaryReader>();
        return services;
    }

    public static IServiceCollection AddGitWorkspaceRegistry(this IServiceCollection services, string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        services.AddDbContext<GitRegistryDbContext>(options => options.UseSqlite(connection,
            sqlite => sqlite.MigrationsHistoryTable("git_workspace_module_migrations")));
        services.AddScoped<IGitWorkspaceRegistry, GitWorkspaceRegistry>();
        services.AddScoped<IGitWorkspaceCreator, GitWorkspaceCreator>();
        return services;
    }

    public static async Task InitializeGitWorkspaceRegistryAsync(this IServiceProvider services, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GitRegistryDbContext>();
        if (db.Database.HasPendingModelChanges()) throw new InvalidOperationException("GitWorkspaces registry model has uncommitted schema changes.");
        await db.Database.MigrateAsync(token);
    }
}
