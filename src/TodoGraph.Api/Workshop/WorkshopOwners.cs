using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopOwner(string Id, string Name, Guid? ProjectId, string? Directory, string? Error = null);
public sealed record WorkshopCatalog(IReadOnlyList<WorkshopOwner> Owners, IReadOnlyList<WorkshopChat> Items);

/// <summary>Source ownership, not installation scope or permission to install a package.</summary>
public sealed class WorkshopOwners(IProjectRepository projects, IConfiguration configuration)
{
    private static readonly SemaphoreSlim registration = new(1, 1);
    private string? TodoGraphDirectory => string.IsNullOrWhiteSpace(configuration["Workshop:TodoGraphDirectory"])
        ? null : PluginGit.Address(configuration["Workshop:TodoGraphDirectory"]!);

    public async Task<IReadOnlyList<WorkshopOwner>> ListAsync(CancellationToken token)
    {
        var all = await projects.ListAsync(token); var directory = TodoGraphDirectory;
        var own = directory is null ? [] : all.Where(project => PluginGit.Same(project.FullPath, directory)).ToArray();
        var error = own.Length > 1 ? "Несколько проектов связаны с исходниками TodoGraph. Нужен однозначный владелец; история не объединена."
            : directory is null ? "Каталог исходников TodoGraph не настроен. Создание чата недоступно." : null;
        var result = new List<WorkshopOwner> { new("todograph", "TodoGraph", own.Length == 1 ? own[0].Id : null, directory, error) };
        result.AddRange(all.Where(project => directory is null || own.Length > 1 || !PluginGit.Same(project.FullPath, directory))
            .Select(project => new WorkshopOwner(project.Id.ToString(), project.Name, project.Id, project.FullPath)));
        return result;
    }

    public async Task<Guid> ResolveTodoGraphAsync(CancellationToken token)
    {
        await registration.WaitAsync(token);
        try
        {
            var owner = (await ListAsync(token)).Single(item => item.Id == "todograph");
            if (owner.Error is not null) throw new InvalidOperationException(owner.Error);
            if (owner.Directory is not { } directory) throw new InvalidOperationException(owner.Error);
            // Never infer source from the installation directory or a display name. Validate before registering.
            PluginGit.DemandPlain(directory);
            if (!PluginGit.Same(await PluginGit.Required(directory, ["rev-parse", "--show-toplevel"], token), directory) ||
                !Directory.Exists(Path.Combine(directory, ".git")))
                throw new InvalidOperationException("Для TodoGraph нужна основная Git-копия исходников, не установленное приложение или дополнительный worktree.");
            if (owner.ProjectId is { } id) return id;
            // Registration is a consequence of explicit Create, never of viewing the catalogue.
            var project = Project.Create("TodoGraph", directory); await projects.AddAsync(project, token); return project.Id;
        }
        finally { registration.Release(); }
    }
}
