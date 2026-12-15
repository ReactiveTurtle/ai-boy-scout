using ModuleContracts.Applications;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

/// <summary>Pure projection of the existing saved profile. The caller still owns binding/admission and profile-version fences.</summary>
public static class ApplicationLaunchProviderRequests
{
    public static IReadOnlyList<ApplicationServiceLaunchRequest> Capture(Project project, IProcessWorkContext task, string worktreePath,
        ApplicationProfile profile, string[]? components = null, string? expectedProfileVersion = null)
    {
        var root = DemandContext(project, task, worktreePath, profile, expectedProfileVersion);
        var selected = ApplicationStartComposition.Resolve(profile, components);
        return Array.AsReadOnly(profile.Services.Select(service => Create(project, task, root, profile, service, selected)).ToArray());
    }

    public static ApplicationServiceLaunchRequest CaptureComponent(Project project, IProcessWorkContext owner, string worktreePath,
        ApplicationProfile profile, string componentName, string expectedProfileVersion)
    {
        var root = DemandContext(project, owner, worktreePath, profile, expectedProfileVersion);
        if (!profile.IndependentComponents) throw new InvalidOperationException("Сохранённый профиль пока поддерживает только единый запуск. Работающий экземпляр не изменён.");
        var component = profile.StartComponents!.SingleOrDefault(item => item.Name.Equals(componentName, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Неизвестный компонент сохранённого профиля.");
        var service = profile.Services.Single(item => item.Name == component.Name);
        return Create(project, owner, root, profile, service, [component.Name]) with { ComponentName = component.Name };
    }

    private static ApplicationServiceLaunchRequest Create(Project project, IProcessWorkContext owner, string root,
        ApplicationProfile profile, ApplicationServiceProfile service, string[]? selected)
    {
        if (string.IsNullOrWhiteSpace(service.ScriptPath))
            throw new InvalidOperationException("Сохраните проектные скрипты перед передачей запуска плагину.");
        _ = TaskApplicationRuntime.ResolveDirectory(root, service.Directory);
        _ = ApplicationProfileStore.GetScriptPath(project, service);
        return new(project.Id, owner.Id, TaskApplicationRuntime.TaskLabel(owner), root, profile.Version, service.Name,
            service.Directory, service.ScriptPath, Array.AsReadOnly(service.Ports.ToArray()), selected is null ? null : Array.AsReadOnly(selected.ToArray()));
    }

    private static string DemandContext(Project project, IProcessWorkContext task, string worktreePath, ApplicationProfile profile, string? expectedProfileVersion)
    {
        if (task is RepositoryWorkspace workspace)
        {
            if (workspace.ProjectId != project.Id || workspace.WorktreePath is null ||
                !WorktreeApplicationAddress.Same(workspace.WorktreePath, worktreePath)) throw new ArgumentException("Контекст worktree не принадлежит этому проекту/адресу.");
        }
        else if (task is not ProjectTask || !project.Tasks.Any(item => item.Id == task.Id)) throw new ArgumentException("Задача не принадлежит проекту.");
        if (task.IsArchived) throw new InvalidOperationException("Для запуска восстановите задачу из архива.");
        if (!Path.IsPathFullyQualified(worktreePath)) throw new ArgumentException("Передайте абсолютный путь worktree задачи.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktreePath));
        if (root.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.FullPath)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Основная копия проекта не является worktree запуска задачи.");
        if (!System.IO.Directory.Exists(root)) throw new DirectoryNotFoundException("Папка worktree задачи не найдена.");
        if (string.IsNullOrWhiteSpace(profile.Version) || expectedProfileVersion is not null && profile.Version != expectedProfileVersion)
            throw new InvalidOperationException("Профиль запуска изменился или не сохранён. Перечитайте его перед запуском.");
        ApplicationProfileStore.Validate(profile);
        return root;
    }
}
