using System.Text.Json;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopSourcePlugin(string Key, string OwnerId, string OwnerName, Guid ProjectId, string Repository,
    string Directory, string Id, string Name);

public sealed class WorkshopPluginCatalog(WorkshopOwners owners)
{
    internal async Task<IReadOnlyList<WorkshopOwner>> OwnersAsync(CancellationToken token) => await owners.ListAsync(token);
    public async Task<IReadOnlyList<WorkshopSourcePlugin>> PluginsAsync(CancellationToken token)
    {
        var result = new List<WorkshopSourcePlugin>();
        foreach (var owner in await owners.ListAsync(token))
        {
            if (owner.Directory is not { } root || owner.ProjectId is not { } projectId || owner.Error is not null || !Directory.Exists(root)) continue;
            PluginGit.DemandPlain(root);
            foreach (var container in Containers(owner))
            {
                if (!Directory.Exists(container)) continue;
                PluginGit.DemandPlain(container);
                foreach (var directory in Directory.GetDirectories(container))
                {
                    var relative = Path.GetRelativePath(root, directory).Replace('\\', '/');
                    if (owner.Id == "todograph" && (relative.Equals("src/Plugins/Host", StringComparison.OrdinalIgnoreCase) || relative.Equals("src/Plugins/Shared", StringComparison.OrdinalIgnoreCase))) continue;
                    var manifest = Path.Combine(directory, "plugin.json");
                    if (!File.Exists(manifest)) continue;
                    PluginGit.DemandPlain(manifest);
                    if (new FileInfo(manifest).Length > 65536) throw new InvalidOperationException("Source plugin.json больше 64 КиБ.");
                    using var json = JsonDocument.Parse(await File.ReadAllTextAsync(manifest, token));
                    var id = json.RootElement.GetProperty("id").GetString(); var name = json.RootElement.GetProperty("name").GetString();
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || json.RootElement.GetProperty("apiVersion").GetInt32() != 1)
                        throw new InvalidOperationException("Неверная идентичность source plugin.json.");
                    result.Add(new(Key(owner.Id, root, directory), owner.Id, owner.Name, projectId, root, PluginGit.Address(directory), id, name));
                    if (result.Count > 500) throw new InvalidOperationException("Больше 500 исходных плагинов; каталог не обрезан.");
                }
            }
        }
        return result;
    }
    internal static string Key(string ownerId, string repository, string directory) => PluginGit.Digest(ownerId + "\0" + Path.GetRelativePath(repository, directory).Replace('\\', '/'));
    internal static string NewContainer(WorkshopOwner owner) => PluginGit.Address(Path.Combine(owner.Directory!, owner.Id == "todograph" ? "src/Plugins/Optional" : ".todograph/plugins"));
    private static IEnumerable<string> Containers(WorkshopOwner owner) => owner.Id == "todograph"
        ? [Path.Combine(owner.Directory!, "src/Plugins"), Path.Combine(owner.Directory!, "src/Plugins/Optional")]
        : [Path.Combine(owner.Directory!, ".todograph/plugins"), Path.Combine(owner.Directory!, "plugins")];
}
