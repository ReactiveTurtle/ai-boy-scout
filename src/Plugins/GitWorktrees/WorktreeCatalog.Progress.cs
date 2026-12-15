using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed partial class WorktreeCatalog
{
    private readonly ConcurrentDictionary<string, string> activeCatalog = new(StringComparer.Ordinal);

    public JsonObject ObserveCatalog(Guid project, string repository, bool refresh = false)
    {
        var result = Observe(project, repository, "", "catalog", refresh);
        result["activePath"] = activeCatalog.GetValueOrDefault(SizeKey(project, repository));
        return result;
    }

    // The existing owner-wide catalog lane persists one result per turn. Its
    // continuation is requeued behind other due projects, never Task.WhenAll.
    private async Task<JsonObject> ReadCatalogTurn(IServiceProvider services, Guid project, string repository, CancellationToken token)
    {
        var previous = LastSnapshot(project, repository, "", "catalog");
        var oldRows = previous?["worktrees"]?.AsArray().OfType<JsonObject>().ToArray() ?? [];
        var continuing = oldRows.Any(row => row["gitPending"]?.GetValue<bool>() == true);
        string inventory;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            inventory = await PluginGit.Required(repository, ["worktree", "list", "--porcelain", "-z"], deadline.Token);
        }
        var trees = new JsonArray();
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var record in inventory.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var fields = record.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0 || !fields[0].StartsWith("worktree ", StringComparison.Ordinal) || trees.Count >= 2000)
                throw new InvalidDataException("Неполный список worktree; прежний список сохранён.");
            var path = PluginGit.Address(fields[0][9..]);
            if (!paths.Add(path)) throw new InvalidDataException("Повтор пути в списке worktree.");
            var head = fields.SingleOrDefault(field => field.StartsWith("HEAD ", StringComparison.Ordinal))?[5..];
            var branch = fields.SingleOrDefault(field => field.StartsWith("branch refs/heads/", StringComparison.Ordinal))?[18..];
            var old = oldRows.FirstOrDefault(row => PluginGit.Same(row["path"]!.GetValue<string>(), path));
            var same = old is not null && old["head"]?.GetValue<string>() == head && old["branch"]?.GetValue<string>() == branch;
            var exists = Directory.Exists(path);
            trees.Add(new JsonObject {
                ["path"] = path, ["exists"] = exists, ["head"] = head, ["branch"] = branch,
                ["isMainWorktree"] = trees.Count == 0,
                ["locked"] = fields.Any(field => field == "locked" || field.StartsWith("locked ", StringComparison.Ordinal)),
                ["prunable"] = fields.Any(field => field == "prunable" || field.StartsWith("prunable ", StringComparison.Ordinal)),
                ["missingConfirmed"] = !exists && MissingRegistration.AbsenceConfirmed(path),
                ["summary"] = same ? old!["summary"]?.DeepClone() : WorktreeJson.Node(new GitWorktreeSummary("Pending", null, null, null, null, null, null, "Unknown", null, null, null, DateTimeOffset.MinValue)),
                ["gitPending"] = !continuing || !same || old!["gitPending"]?.GetValue<bool>() != false,
                ["gitError"] = same ? old!["gitError"]?.DeepClone() : null
            });
        }
        if (trees.Count == 0) throw new InvalidDataException("Git не подтвердил ни одного worktree; прежний список сохранён.");
        var result = new JsonObject { ["repositoryPath"] = repository, ["observedAt"] = DateTimeOffset.UtcNow,
            ["worktrees"] = trees, ["canOpenFolder"] = OperatingSystem.IsWindows(), ["incrementalGit"] = true };
        // First publish registration metadata. A slow status cannot hold the first list.
        if (!continuing) return result;
        var current = trees.OfType<JsonObject>().FirstOrDefault(row => row["gitPending"]!.GetValue<bool>());
        if (current is null) return result;
        var directory = current["path"]!.GetValue<string>();
        var key = SizeKey(project, repository);
        activeCatalog[key] = directory;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var observed = await services.GetRequiredService<IGitWorktreeSummaryReader>().ReadWorktreeAsync(repository, directory, deadline.Token);
            if (!PluginGit.Same(observed.Path, directory)) throw new InvalidDataException("Проверка Git вернула другой worktree.");
            var fresh = WorktreeJson.Node(observed)!.AsObject();
            // A failed observation never overwrites a confirmed status or its time
            // for the same HEAD/branch. The visible row carries a separate error.
            var retain = observed.Exists && observed.Summary.State != "Ready" && current["head"]?.GetValue<string>() == observed.Head &&
                current["branch"]?.GetValue<string>() == observed.Branch && current["summary"]?["state"]?.GetValue<string>() == "Ready";
            if (retain) fresh["summary"] = current["summary"]?.DeepClone();
            fresh["missingConfirmed"] = !observed.Exists && MissingRegistration.AbsenceConfirmed(directory);
            fresh["gitError"] = observed.Summary.State == "Ready" ? null : observed.Summary.Message ?? "Git-статус этой копии пока не получен. Повторим при следующем обходе.";
            fresh["gitPending"] = false;
            trees[trees.IndexOf(current)] = fresh;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { current["gitError"] = "Проверка Git этой копии не завершилась за 20 секунд. Остальные копии проверяются независимо; повторим при следующем обходе."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { current["gitError"] = "Не удалось проверить Git этой копии: " + error.Message + " Повторим при следующем обходе."; }
        finally { activeCatalog.TryRemove(key, out _); }
        current["gitPending"] = false;
        return result;
    }
}
