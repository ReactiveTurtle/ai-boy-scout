using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    private sealed record PortStopEntry(ApplicationPortStopTarget View, Guid? ManagedTaskId, Service? ManagedService,
        ApplicationProcessIdentity? ManualProcess);
    private sealed record PortStopConfirmation(Guid ProjectId, Guid TaskId, string ProfileVersion,
        (int Port, int Pid)[] Owners, int[] Ports, DateTimeOffset ExpiresAt, PortStopEntry[] Entries);
    private readonly Dictionary<Guid, PortStopConfirmation> portStopConfirmations = [];

    public ApplicationPortStopPlan PreviewPortStop(Project project, ProjectTask task, IReadOnlyCollection<string> projectDirectories)
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var key in portStopConfirmations.Where(pair => pair.Value.ExpiresAt <= now ||
                pair.Value.ProjectId == project.Id && pair.Value.TaskId == task.Id).Select(pair => pair.Key).ToArray())
                portStopConfirmations.Remove(key);
            var profile = profiles.Read(project);
            var ports = profile.Services.SelectMany(service => service.Ports).Distinct().ToArray();
            var listeners = WindowsTcpListeners.Read(ports);
            var roots = projectDirectories.Append(project.FullPath).Concat(instances.Values.Where(instance => instance.ProjectId == project.Id)
                .Select(instance => instance.WorktreePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var managed = new Dictionary<int, (Guid TaskId, Instance Instance, Service Service)>();
            foreach (var owner in instances)
                foreach (var service in owner.Value.Services)
                    foreach (var pid in service.ProcessIds()) managed[pid] = (owner.Key, owner.Value, service);
            var entries = new Dictionary<string, PortStopEntry>();
            var blocked = new List<ApplicationPortStopBlocked>();
            foreach (var group in listeners.SelectMany(port => port.Value.Select(owner => (Port: port.Key, Owner: owner))).GroupBy(item => item.Owner.Pid))
            {
                var pid = group.Key;
                var occupiedPorts = group.Select(item => item.Port).Distinct().Order().ToArray();
                if (managed.TryGetValue(pid, out var owner))
                {
                    if (owner.Instance.ProjectId == project.Id && owner.TaskId == task.Id) continue;
                    if (owner.Instance.ProjectId == project.Id)
                    {
                        var key = owner.Service.Id.ToString("N");
                        if (entries.TryGetValue(key, out var prior))
                        {
                            entries[key] = prior with { View = prior.View with { Ports = prior.View.Ports.Concat(occupiedPorts).Distinct().Order().ToArray() } };
                        }
                        else
                        {
                            var label = project.Tasks.SingleOrDefault(item => item.Id == owner.TaskId) is { } ownerTask ? TaskLabel(ownerTask) : owner.TaskId.ToString();
                            var view = new ApplicationPortStopTarget(key, "Managed", owner.Service.Profile.Name, occupiedPorts,
                                owner.Service.ProcessIds(), owner.TaskId, label, owner.Instance.WorktreePath,
                                ApplicationProfileStore.GetScriptPath(project, owner.Service.Profile));
                            entries[key] = new PortStopEntry(view, owner.TaskId, owner.Service, null);
                        }
                        continue;
                    }
                }
                else if (WindowsApplicationIdentity.Inspect(pid, roots) is { } identity)
                {
                    var key = $"process:{pid}:{identity.CreationTime}";
                    var view = new ApplicationPortStopTarget(key, "Manual", Path.GetFileName(identity.ApplicationPath), occupiedPorts,
                        [pid], null, null, identity.WorkingDirectory, identity.ApplicationPath);
                    entries[key] = new PortStopEntry(view, null, null, identity);
                    continue;
                }
                foreach (var item in group)
                    blocked.Add(new ApplicationPortStopBlocked(item.Port, pid, item.Owner.Name,
                        managed.ContainsKey(pid) ? "Экземпляр другого проекта." : "Принадлежность приложения этому проекту не подтверждена."));
            }
            var id = Guid.NewGuid();
            var expires = now.AddMinutes(2);
            if (entries.Count > 0)
                portStopConfirmations[id] = new PortStopConfirmation(project.Id, task.Id, profile.Version, OwnerSet(listeners), ports, expires, entries.Values.ToArray());
            return new ApplicationPortStopPlan(id, expires,
                "Будут принудительно остановлены перечисленные процессы приложения. Текущие запросы прервутся. Для запуска TodoGraph завершится всё дерево указанного сервиса, в том числе если он используется другой задачей; для ручного запуска — перечисленные процессы-владельцы портов. Новый экземпляр автоматически не запускается.",
                entries.Values.Select(entry => entry.View).ToArray(), blocked.ToArray());
        }
    }

    public TaskApplicationStatus ConfirmPortStop(Project project, ProjectTask task, string? worktreePath,
        IReadOnlyCollection<string> projectDirectories, ConfirmApplicationPortStop request)
    {
        if (!request.Confirmed) throw new ArgumentException("Для остановки требуется явное подтверждение предупреждения.");
        lock (gate)
        {
            if (!portStopConfirmations.Remove(request.ConfirmationId, out var plan) || plan.ProjectId != project.Id ||
                plan.TaskId != task.Id || plan.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new InvalidOperationException("Подтверждение остановки устарело. Проверьте занятые порты ещё раз.");
            if (profiles.Read(project).Version != plan.ProfileVersion ||
                !OwnerSet(WindowsTcpListeners.Read(plan.Ports)).SequenceEqual(plan.Owners))
                throw new InvalidOperationException("Владельцы портов или скрипты проекта изменились. Проверьте их и подтвердите остановку заново.");
            var roots = projectDirectories.Append(project.FullPath).Concat(instances.Values.Where(instance => instance.ProjectId == project.Id)
                .Select(instance => instance.WorktreePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var verified = new List<WindowsApplicationIdentity.VerifiedProcess>();
            try
            {
                // Validate every target before the first side effect. Keep native manual-process handles until termination.
                foreach (var entry in plan.Entries)
                {
                    if (entry.ManagedService is { } service)
                    {
                        if (entry.ManagedTaskId is not { } ownerTask || !instances.TryGetValue(ownerTask, out var owner) || owner.ProjectId != project.Id ||
                            !owner.Services.Any(current => current.Id == service.Id && ReferenceEquals(current.Process, service.Process) && ReferenceEquals(current.Managed, service.Managed)) ||
                            service.ProcessIds().Length == 0)
                            throw new InvalidOperationException("Экземпляр приложения сменился. Подтвердите актуальный запуск заново.");
                    }
                    else if (entry.ManualProcess is { } identity && WindowsApplicationIdentity.OpenForStop(identity, roots) is { } process)
                        verified.Add(process);
                    else throw new InvalidOperationException("Процесс или его принадлежность проекту изменились. Остановка отменена.");
                }
                foreach (var entry in plan.Entries) entry.ManagedService?.Stop();
                foreach (var process in verified) process.Stop();
            }
            finally { foreach (var process in verified) process.Dispose(); }
            return Snapshot(project, task, worktreePath);
        }
    }

    private static (int Port, int Pid)[] OwnerSet(Dictionary<int, ApplicationPortOwner[]> listeners) => listeners
        .SelectMany(port => port.Value.Select(owner => (Port: port.Key, Pid: owner.Pid))).OrderBy(item => item.Port).ThenBy(item => item.Pid).ToArray();
}
