using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Common.Processes;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;

namespace ApplicationLaunch.Runtime;

public sealed class ApplicationLaunchEngine(string pluginId, IServiceScopeFactory scopes, TimeProvider clock) : IApplicationLaunchEngine, IDisposable
{
    private readonly ConcurrentDictionary<Guid, ManagedApplicationProcess> processes = new();
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false });
    private readonly object gate = new();
    private readonly ConcurrencyLimiter starts = new(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 32, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });
    private bool disposed;
    public bool Supported => OperatingSystem.IsWindows();
    public bool SupportsPackageScripts => Supported;

    public Task<IManagedApplicationProcess> StartAsync(ApplicationProcessRequest request, CancellationToken token) => StartCoreAsync(request, null, token);
    public Task<IManagedApplicationProcess> StartPackageScriptAsync(string pluginId, ApplicationProcessRequest request, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        return StartCoreAsync(request, pluginId, token);
    }
    private async Task<IManagedApplicationProcess> StartCoreAsync(ApplicationProcessRequest request, string? scriptPluginId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate) ObjectDisposedException.ThrowIf(disposed, this);
        using var admission = await starts.AcquireAsync(1, token);
        if (!admission.IsAcquired) throw new InvalidOperationException("Очередь проверки запуска заполнена. Дождитесь завершения текущих запросов; новая команда не выполнялась.");
        return await StartOwnedAsync(request, scriptPluginId, token);
    }
    private async Task<IManagedApplicationProcess> StartOwnedAsync(ApplicationProcessRequest request, string? scriptPluginId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        lock (gate) ObjectDisposedException.ThrowIf(disposed, this);
        if (!Supported) throw new PlatformNotSupportedException("Движок запуска приложений поддерживает только Windows.");
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Ports = request.Ports?.ToArray() ?? throw new ArgumentException("Передайте TCP-порты запуска."),
            Environment = request.Environment is null ? null : new Dictionary<string, string>(request.Environment) };
        if (request.ProjectId == Guid.Empty || request.OwnerId == Guid.Empty || request.Ports is null || request.Ports.Length > 16 ||
            request.Ports.Any(port => port is < 1 or > 65535) || request.Ports.Distinct().Count() != request.Ports.Length)
            throw new ArgumentException("Передайте проект, владельца запуска и до 16 уникальных TCP-портов.");
        if (!Path.IsPathFullyQualified(request.WorktreePath)) throw new ArgumentException("Передайте абсолютный путь worktree.");
        await using var scope = scopes.CreateAsyncScope();
        if (!scope.ServiceProvider.GetRequiredService<IPluginProjectScope>().Allows(pluginId, request.ProjectId) ||
            (await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().DisabledAsync(request.ProjectId, token)).Contains(pluginId))
            throw new InvalidOperationException("Плагин запуска недоступен для этого проекта. Старый запуск не является обходом отключения.");
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().RepositoryAsync(request.ProjectId, token)));
        var worktree = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.WorktreePath));
        var status = await scope.ServiceProvider.GetRequiredService<IGitWorktreeIdentityReader>().ReadAsync(project, worktree, token);
        if (status.State != "Ready") throw new InvalidOperationException("Worktree не принадлежит доступному репозиторию проекта.");
        if (string.IsNullOrWhiteSpace(request.Directory) || Path.IsPathRooted(request.Directory)) throw new ArgumentException("Папка запуска должна быть относительной внутри worktree.");
        var directory = Path.GetFullPath(Path.Combine(worktree, request.Directory));
        if (!Inside(worktree, directory) || !Directory.Exists(directory)) throw new ArgumentException("Папка запуска отсутствует или находится вне worktree.");
        if (string.IsNullOrWhiteSpace(request.ScriptPath) || Path.IsPathRooted(request.ScriptPath)) throw new ArgumentException("Передайте относительный путь проектного скрипта.");
        string script;
        if (scriptPluginId is null)
        {
            script = Path.GetFullPath(Path.Combine(project, request.ScriptPath));
            var scripts = Path.Combine(project, ".todograph", "launch");
            if (!Inside(scripts, script) || !script.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || !File.Exists(script))
                throw new ArgumentException("Скрипт должен находиться в .todograph/launch проекта.");
            Plain(project, script);
        }
        else
        {
            // Host owns installed identity/path and effective consumer dependencies.
            // Never accept source paths or derive a package root from caller input.
            var availability = scope.ServiceProvider.GetRequiredService<IPluginProjectAvailability>();
            if (!await availability.EnabledAsync(pluginId, request.ProjectId, token))
                throw new InvalidOperationException("Движок недоступен для проекта; новый запуск не выполнен.");
            var packages = scope.ServiceProvider.GetService<IPluginPackageScripts>() ?? throw new NotSupportedException("Host не предоставляет проверку установленного пакета. Обновите TodoGraph; source/shell fallback запрещён.");
            script = await packages.ResolveAsync(scriptPluginId, request.ProjectId, request.ScriptPath, token);
        }
        Plain(worktree, directory);
        var environment = request.Environment is null ? new Dictionary<string, string>() : new Dictionary<string, string>(request.Environment);
        environment["TODOGRAPH_PROJECT_ID"] = request.ProjectId.ToString();
        environment["TODOGRAPH_TASK_ID"] = request.OwnerId.ToString(); // Existing project scripts keep their owner key; no task is created.
        environment["TODOGRAPH_TASK_WORKTREE"] = worktree;
        if (scriptPluginId is not null) environment["TODOGRAPH_PLUGIN_ID"] = scriptPluginId;
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var process = new WindowsApplicationProcess(directory, "& '" + script.Replace("'", "''") + "'", environment);
            var handle = new ManagedApplicationProcess(process, request with { WorktreePath = worktree }, http, clock,
                id => processes.TryRemove(id, out _));
            processes[handle.Id] = handle;
            return handle;
        }
    }
    private static bool Inside(string root, string path) => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static void Plain(string root, string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse-point в пути запуска запрещён.");
            if (current.Equals(root, StringComparison.OrdinalIgnoreCase)) return;
        }
        throw new ArgumentException("Путь вне разрешённой папки.");
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var process in processes.Values) process.Dispose();
            processes.Clear(); http.Dispose();
        }
        starts.Dispose();
    }
}
