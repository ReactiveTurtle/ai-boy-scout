using System.Text.Json.Nodes;
using System.Text.Json;
using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.PluginSupport;
namespace TodoGraph.GitWorktreesPlugin;
public sealed partial class WorktreeCatalog(IServiceScopeFactory scopes, IConfiguration configuration) : BackgroundReadCache(scopes, configuration, "git-worktrees")
{
    private readonly ConcurrentDictionary<string, string> activeSizes = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    protected override IReadOnlyList<string> Parts => ["catalog", "sizes"];
    private readonly TimeSpan sizeInterval = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("WorktreeSizes:IntervalSeconds", 1800), 2, 86400));
    protected override TimeSpan RefreshInterval(string part) => part == "sizes" ? sizeInterval : base.RefreshInterval(part);
    protected override bool PreserveRefreshSchedule(string part) => part == "sizes";
    private static string SizeKey(Guid project, string repository) => project.ToString("N") + "\n" + PluginGit.Address(repository);
    public JsonObject ObserveSizes(Guid project, string repository, bool refresh = false)
    {
        // A sizes-only caller also needs the owner-local inventory, never another full status read.
        Observe(project, repository, "", "catalog");
        var result = Observe(project, repository, "", "sizes", refresh);
        result["activePath"] = activeSizes.GetValueOrDefault(SizeKey(project, repository));
        MarkRequestedSizes(project, repository, result["snapshot"] as JsonObject);
        return result;
    }
    protected override bool ContinueReading(string part, JsonObject snapshot)
    {
        if (part == "catalog") return snapshot["worktrees"]!.AsArray().Any(row => row?["gitPending"]?.GetValue<bool>() == true);
        if (part != "sizes") return false;
        var requested = CompleteSizeRefresh(snapshot); // Called by the base only after successful persistence.
        return requested || snapshot["worktrees"]!.AsArray().Any(row => row!["pending"]!.GetValue<bool>());
    }
    protected override async Task<JsonObject> ReadAsync(IServiceProvider services, Guid project, string repository, string directory, string part, CancellationToken token)
    {
        if (part == "sizes")
        {
            JsonObject? inventory;
            while ((inventory = LastSnapshot(project, repository, "", "catalog")) is null)
                await Task.Delay(250, token);
            var previous = LastSnapshot(project, repository, "", "sizes");
            var previousRows = previous?["worktrees"]?.AsArray();
            var sizes = new JsonArray(inventory["worktrees"]!.AsArray().Select(tree =>
            {
                var path = tree!["path"]!.GetValue<string>();
                var last = previousRows?.OfType<JsonObject>().FirstOrDefault(row => PluginGit.Same(row["path"]!.GetValue<string>(), path));
                var row = last?.DeepClone().AsObject() ?? new JsonObject { ["path"] = path, ["bytes"] = null, ["observedAt"] = null, ["skippedLinks"] = null, ["error"] = null };
                row["pending"] = row["pending"]?.GetValue<bool>() ?? true;
                return (JsonNode)row;
            }).ToArray());
            var result = new JsonObject { ["repositoryPath"] = repository, ["worktrees"] = sizes };
            // Publish the queue first, before measuring even its first folder.
            if (previous is null || sizes.Count == 0) return result;
            var requested = NextSizeRefresh(project, repository, inventory);
            if (requested is null && !sizes.Any(row => row!["pending"]!.GetValue<bool>()))
                foreach (var row in sizes) row!["pending"] = true;
            var current = requested is null ? sizes.OfType<JsonObject>().First(row => row["pending"]!.GetValue<bool>())
                : sizes.OfType<JsonObject>().First(row => PluginGit.Same(row["path"]!.GetValue<string>(), requested.Path));
            var currentPath = current["path"]!.GetValue<string>();
            var currentEntry = inventory["worktrees"]!.AsArray().First(row => PluginGit.Same(row!["path"]!.GetValue<string>(), currentPath))!;
            var key = SizeKey(project, repository);
            activeSizes[key] = currentPath;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                if (!currentEntry["exists"]!.GetValue<bool>() || currentEntry["prunable"]!.GetValue<bool>()) throw new IOException("Папка worktree недоступна. Проверьте путь и регистрацию Git.");
                var prefix = Path.EndsInDirectorySeparator(currentPath) ? currentPath : currentPath + Path.DirectorySeparatorChar;
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                var nested = inventory["worktrees"]!.AsArray().Select(row => row!["path"]!.GetValue<string>())
                    .Where(path => path.Length > currentPath.Length && path.StartsWith(prefix, comparison)).ToArray();
                var size = await services.GetRequiredService<WorktreeSizeReader>().ReadAsync(currentPath, deadline.Token, nested);
                current["bytes"] = size.Bytes; current["skippedLinks"] = size.SkippedLinks;
                current["observedAt"] = DateTimeOffset.UtcNow; current["error"] = null;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { current["error"] = "Замер не завершился за 15 секунд. Повторите замер после завершения файловых операций."; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or OverflowException)
            { current["error"] = "Не удалось измерить папку: " + error.Message; }
            finally { activeSizes.TryRemove(key, out _); }
            current["pending"] = false;
            MarkRequestedSizes(project, repository, result, requested);
            completedSizeSnapshot = result;
            completedSizeRefresh = requested;
            completedSizeScope = (project, repository);
            return result;
        }
        return await ReadCatalogTurn(services, project, repository, token);
    }
}
