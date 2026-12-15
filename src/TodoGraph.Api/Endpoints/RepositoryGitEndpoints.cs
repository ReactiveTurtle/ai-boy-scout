using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Projects;

namespace TodoGraph.Api.Endpoints;

public static class RepositoryGitEndpoints
{
    public static IEndpointRouteBuilder MapRepositoryGitEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = GitEndpointAccess.CreateGroup(endpoints, "/api/projects/{projectId:guid}/git");
        group.MapGet("/worktrees", async Task<IResult> (Guid projectId, bool? details, IProjectRepository projects, IGitWorkspaceRegistry registry, IGitWorktreeSummaryReader summaries, CancellationToken token) =>
        {
            if (details == true) return await Invoke(projectId, projects, async root =>
            {
                var snapshot = await summaries.ReadAsync(root, token);
                return new { snapshot.RepositoryPath, snapshot.ObservedAt, snapshot.Worktrees, CanOpenFolder = OperatingSystem.IsWindows() };
            }, token);
            return await
            Invoke(projectId, projects, async root => {
                var snapshot = await registry.ReadAsync(root, "todograph:repository:" + projectId.ToString("N"), token);
                return new { snapshot.RepositoryPath, snapshot.ObservedAt, Worktrees = snapshot.Resources.Where(item => item.Kind == "Worktree")
                    .Select(item => new { Path = item.Name, item.Exists, item.Head, item.Branch, item.IsMainWorktree, item.Locked, item.Prunable }).ToArray(), CanOpenFolder = OperatingSystem.IsWindows() };
            }, token);
        });
        group.MapPost("/worktrees/open-folder", async Task<IResult> (Guid projectId, OpenRepositoryWorktreeFolder request, IProjectRepository projects,
            IGitWorktreeReader reader, CancellationToken token) =>
        {
            if (!OperatingSystem.IsWindows()) return Results.Problem("Открытие в проводнике доступно только на Windows.", statusCode: 501);
            return await Invoke(projectId, projects, async root =>
            {
                var status = await reader.ReadStatusAsync(root, request.Directory, null, false, token);
                if (status.State != "Ready" || status.WorktreePath is null) throw new InvalidOperationException(status.Message ?? "Worktree недоступен.");
                token.ThrowIfCancellationRequested();
                var start = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                start.ArgumentList.Add(status.WorktreePath);
                using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить проводник.");
                return new { Started = true }; // Dispatch acknowledgement, not a claim the human has seen the window.
            }, token);
        });
        group.MapGet("/status", (Guid projectId, string directory, string? baseBranch, IProjectRepository projects, IGitWorktreeReader reader, CancellationToken token) =>
            Invoke(projectId, projects, root => reader.ReadStatusAsync(root, directory, baseBranch, false, token), token));
        group.MapGet("/diff", (Guid projectId, string directory, string? baseBranch, IProjectRepository projects, IGitWorktreeReader reader, CancellationToken token) =>
            Invoke(projectId, projects, root => reader.ReadDiffAsync(root, directory, baseBranch, false, token), token));
        group.MapGet("/changes", (Guid projectId, string directory, string comparison, IProjectRepository projects, IGitWorktreeReader reader, CancellationToken token) =>
            Invoke(projectId, projects, root => reader.ReadChangesAsync(root, directory, comparison, token), token));
        group.MapPost("/diff/refresh", (Guid projectId, ReadRepositoryDiff request, IProjectRepository projects, IGitWorktreeReader reader, CancellationToken token) =>
            Invoke(projectId, projects, root => reader.ReadDiffAsync(root, request.Directory, request.BaseBranch, true, token), token));
        return endpoints;
    }

    private static async Task<IResult> Invoke<T>(Guid projectId, IProjectRepository projects, Func<string, Task<T>> action, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        if (project is null) return Results.NotFound();
        try { return Results.Ok(await action(project.FullPath)); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        catch (Exception error) when (error is GitRegistryUnavailableException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return Results.Problem("Не удалось прочитать репозиторий. Проверьте каталог и доступность Git.", statusCode: 503); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return Results.Problem("Чтение Git не завершилось вовремя. Обновите список worktree.", statusCode: 503); }
    }
}

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ReadRepositoryDiff(string Directory, string? BaseBranch);

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record OpenRepositoryWorktreeFolder(string Directory);
