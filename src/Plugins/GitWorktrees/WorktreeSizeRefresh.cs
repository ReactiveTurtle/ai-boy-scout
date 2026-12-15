using System.Text.Json.Nodes;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed partial class WorktreeCatalog
{
    private sealed record SizeRefresh(Guid Project, string Repository, string Path, long Sequence);
    private readonly object sizeRefreshSync = new();
    private readonly Dictionary<string, SizeRefresh> sizeRefreshes = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private long sizeRefreshSequence;
    // One existing owner-wide sizes lane produces these references; no extra worker or scan.
    private JsonObject? completedSizeSnapshot;
    private SizeRefresh? completedSizeRefresh;
    private (Guid Project, string Repository) completedSizeScope;
    private static string RefreshKey(Guid project, string repository, string path) => SizeKey(project, repository) + "\n" + PluginGit.Address(path);

    public JsonObject RefreshSize(Guid project, string repository, string directory)
    {
        repository = PluginGit.Address(repository); directory = PluginGit.Address(directory);
        var inventory = LastSnapshot(project, repository, "", "catalog") ?? throw new InvalidOperationException("Список worktree ещё не получен. Нажмите «Обновить» над списком, затем повторите замер.");
        var tree = inventory["worktrees"]!.AsArray().FirstOrDefault(row => PluginGit.Same(row!["path"]!.GetValue<string>(), directory))
            ?? throw new ArgumentException("Путь не зарегистрирован в текущем списке worktree этого проекта.");
        if (!tree["exists"]!.GetValue<bool>() || tree["prunable"]!.GetValue<bool>() || tree["summary"]?["accessible"]?.GetValue<bool>() == false)
            throw new InvalidOperationException("Путь worktree недоступен. Восстановите путь и обновите список перед замером.");
        var key = RefreshKey(project, repository, directory); SizeRefresh request; var added = false;
        lock (sizeRefreshSync)
        {
            foreach (var stale in sizeRefreshes.Where(pair => pair.Value.Project == project && !PluginGit.Same(pair.Value.Repository, repository)).Select(pair => pair.Key).ToArray()) sizeRefreshes.Remove(stale);
            if (!sizeRefreshes.TryGetValue(key, out request!))
            {
                if (sizeRefreshes.Count >= 64) throw new InvalidOperationException("Очередь адресных замеров заполнена (64 папки). Дождитесь завершения текущих замеров и повторите запрос.");
                request = new(project, repository, directory, ++sizeRefreshSequence); sizeRefreshes.Add(key, request); added = true;
            }
        }
        // Never hold the owner request lock while entering the base cache lock.
        try
        {
            var result = ObserveSizes(project, repository);
            // An in-flight lane already continues through requested work. Forcing it
            // again would leave RefreshAgain and start a new whole pass afterwards.
            return result["updating"]!.GetValue<bool>() ? result : ObserveSizes(project, repository, true);
        }
        catch
        {
            lock (sizeRefreshSync) if (added && sizeRefreshes.GetValueOrDefault(key) == request) sizeRefreshes.Remove(key);
            throw;
        }
    }

    private SizeRefresh? NextSizeRefresh(Guid project, string repository, JsonObject inventory)
    {
        var paths = inventory["worktrees"]!.AsArray().Select(row => row!["path"]!.GetValue<string>()).ToArray();
        lock (sizeRefreshSync)
        {
            foreach (var stale in sizeRefreshes.Where(pair => pair.Value.Project == project &&
                (!PluginGit.Same(pair.Value.Repository, repository) || !paths.Any(path => PluginGit.Same(path, pair.Value.Path)))).Select(pair => pair.Key).ToArray()) sizeRefreshes.Remove(stale);
            return sizeRefreshes.Values.Where(item => item.Project == project && PluginGit.Same(item.Repository, repository)).OrderBy(item => item.Sequence).FirstOrDefault();
        }
    }

    private void MarkRequestedSizes(Guid project, string repository, JsonObject? snapshot, SizeRefresh? completing = null)
    {
        if (snapshot is null) return;
        lock (sizeRefreshSync)
            foreach (var request in sizeRefreshes.Values.Where(item => item.Project == project && PluginGit.Same(item.Repository, repository) && item != completing))
                foreach (var row in snapshot["worktrees"]!.AsArray().OfType<JsonObject>().Where(row => PluginGit.Same(row["path"]!.GetValue<string>(), request.Path))) row["pending"] = true;
    }

    private bool CompleteSizeRefresh(JsonObject snapshot)
    {
        if (!ReferenceEquals(snapshot, completedSizeSnapshot)) return false;
        if (completedSizeRefresh is { } request)
            lock (sizeRefreshSync)
            {
                var key = RefreshKey(request.Project, request.Repository, request.Path);
                if (sizeRefreshes.GetValueOrDefault(key) == request) sizeRefreshes.Remove(key);
            }
        completedSizeSnapshot = null; completedSizeRefresh = null;
        lock (sizeRefreshSync) return sizeRefreshes.Values.Any(item => item.Project == completedSizeScope.Project && PluginGit.Same(item.Repository, completedSizeScope.Repository));
    }

    public void ForgetWatch(Guid project, string part)
    {
        Forget(project, "", part);
        if (part == "sizes") lock (sizeRefreshSync)
            foreach (var key in sizeRefreshes.Where(pair => pair.Value.Project == project).Select(pair => pair.Key).ToArray()) sizeRefreshes.Remove(key);
    }
}
