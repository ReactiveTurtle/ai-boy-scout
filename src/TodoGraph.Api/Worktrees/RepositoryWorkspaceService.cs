using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Worktrees;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveWorkspaceDescription(Guid RequestId, string Directory, long ExpectedRevision, string? Description);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StartWorkspaceProcess(Guid RequestId, string Directory, Guid ProcessId);
public sealed record WorkspaceCommandReceipt(Guid RequestId, Guid WorkspaceId, Guid? RunId, long Revision);
public sealed record WorkspaceContextView(Guid Id, long Revision, string Description, string? RefinedDescription, string? Title);
public sealed record LegacyWorktreeContext(Guid TaskId, string? Title, bool Archived, Guid? RunId, string? Status);
public sealed record WorkspaceView(WorkspaceContextView? Context, ProcessRunDto? Run, IReadOnlyList<LegacyWorktreeContext> LegacyHistory, IReadOnlyList<ProcessRunDto>? History = null);

public sealed class RepositoryWorkspaceService(TodoGraphDbContext db, IProjectRepository projects, IProcessRepository definitions,
    IProcessRunRepository runs, ProcessRunHandler handler, IGitWorktreeReader git)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<WorkspaceView> ReadAsync(Guid projectId, string directory, CancellationToken token)
    {
        var project = await Project(projectId, token); directory = Address(directory);
        var scope = Scope(project.FullPath, directory);
        var workspace = await db.RepositoryWorkspaces.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Scope == scope, token);
        var legacy = new List<LegacyWorktreeContext>();
        foreach (var task in project.Tasks.Where(task => task.WorktreePath is { } path && SamePath(path, directory)))
        {
            var run = await runs.GetForProjectTaskAsync(task.Id, token);
            legacy.Add(new(task.Id, task.Title, task.IsArchived, run?.Id, run?.Status.ToString()));
        }
        var current = workspace is null ? null : await handler.GetAsync(projectId, workspace.Id, token);
        var history = workspace is null ? [] : await handler.ListHistoryAsync(projectId, workspace.Id, token) ?? [];
        return new(workspace is null ? null : new(workspace.Id, workspace.Revision, workspace.Description, workspace.RefinedDescription, workspace.Title),
            current is null ? null : OpenCode.OpenCodeChatLinks.Project(current), legacy,
            history.Select(OpenCode.OpenCodeChatLinks.Project).ToArray());
    }
    public async Task<WorkspaceCommandReceipt> DescribeAsync(Guid projectId, SaveWorkspaceDescription request, CancellationToken token)
    {
        var directory = Address(request.Directory);
        return await Mutate(projectId, request.RequestId, "Description", request with { Directory = directory }, directory, workspace =>
        {
            workspace.SetDescription(request.ExpectedRevision, request.Description);
            return Task.FromResult<Guid?>(null);
        }, token);
    }
    public async Task<WorkspaceCommandReceipt> StartAsync(Guid projectId, StartWorkspaceProcess request, CancellationToken token)
    {
        if (request.ProcessId == Guid.Empty) throw new ArgumentException("Выберите процесс.");
        var directory = Address(request.Directory);
        return await Mutate(projectId, request.RequestId, "Start", request with { Directory = directory }, directory, async workspace =>
        {
            var project = await Project(projectId, token);
            foreach (var legacy in project.Tasks.Where(task => task.WorktreePath is { } path && SamePath(path, directory)))
            {
                var previous = await runs.GetForProjectTaskAsync(legacy.Id, token);
                if (previous is { Status: not (ProcessRunStatus.Stopped or ProcessRunStatus.Completed or ProcessRunStatus.Superseded) })
                    throw new InvalidOperationException("В этой папке ещё активен прежний запуск. Остановите/завершите его через прежнюю историю, чтобы не выполнять две работы одновременно.");
            }
            var current = await runs.GetForWorkContextAsync(workspace.Id, token);
            if (current is null) return (await handler.StartAsync(projectId, workspace.Id, request.ProcessId, token))!.Id;
            workspace.RestoreProcessRun(current);
            var definition = await definitions.GetByIdAsync(request.ProcessId, token) ?? throw new ArgumentException("Процесс не найден.");
            if (definition.IsDeleted) throw new InvalidOperationException("Процесс удалён из каталога.");
            workspace.ChangeProcess(definition.CaptureSnapshot());
            await runs.ReplaceAsync(workspace.Id, current.Id, workspace.CurrentProcessRun!, token);
            return workspace.CurrentProcessRun!.Id;
        }, token);
    }
    public Task<WorkspaceCommandReceipt> OpenDialogueAsync(Guid projectId, Guid requestId, string directory, CancellationToken token)
    {
        directory = Address(directory);
        return Mutate(projectId, requestId, "OpenDialogue", new { requestId, directory }, directory, _ => Task.FromResult<Guid?>(null), token);
    }
    private async Task<WorkspaceCommandReceipt> Mutate(Guid projectId, Guid requestId, string kind, object request, string directory,
        Func<RepositoryWorkspace, Task<Guid?>> change, CancellationToken token)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("Укажите RequestId.");
        var payload = JsonSerializer.Serialize(request, request.GetType(), Json);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var project = await Project(projectId, token);
        var prior = await db.RepositoryWorkspaceCommands.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.RequestId == requestId, token);
        if (prior is not null)
        {
            if (prior.Kind != kind || prior.Payload != payload) throw new InvalidOperationException("RequestId уже использован с другим действием или содержимым.");
            return JsonSerializer.Deserialize<WorkspaceCommandReceipt>(prior.Receipt, Json)!;
        }
        var status = await git.ReadStatusAsync(project.FullPath, directory, null, false, token);
        if (status.State != "Ready") throw new InvalidOperationException(status.Message ?? "Worktree недоступен.");
        var scope = Scope(project.FullPath, directory);
        var workspace = await db.RepositoryWorkspaces.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Scope == scope, token);
        if (workspace is null)
        {
            workspace = RepositoryWorkspace.Create(projectId, project.FullPath, directory, scope, status.Branch);
            await RepositoryWorkspaceEnrollment.AddAsync(db, workspace, token);
        }
        var runId = await change(workspace);
        var receipt = new WorkspaceCommandReceipt(requestId, workspace.Id, runId, workspace.Revision);
        db.RepositoryWorkspaceCommands.Add(new() { ProjectId = projectId, RequestId = requestId, WorkspaceId = workspace.Id, Kind = kind,
            Payload = payload, Receipt = JsonSerializer.Serialize(receipt, Json) });
        await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return receipt;
    }
    private async Task<Project> Project(Guid id, CancellationToken token) => await projects.GetByIdAsync(id, token) ?? throw new KeyNotFoundException();
    public static string Address(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 4096 && Path.IsPathFullyQualified(value)
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)) : throw new ArgumentException("Укажите абсолютный адрес worktree.");
    public static string Scope(string repository, string directory)
    {
        var value = Address(repository) + '\0' + Address(directory);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? value.ToUpperInvariant() : value)));
    }
    private static bool SamePath(string left, string right) => Address(left).Equals(Address(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
