using System.Text.Json.Nodes;
using TodoGraph.Plugins.Host;

// Actual adapter and SM reader; only our own schema1 registrations/IPC, never business apps.
internal sealed class ObservationUiSource : IAsyncDisposable
{
    private readonly Dictionary<string, ObservationOwner> owners;
    private FileStream? locked;
    internal string PluginId { get; }
    internal ObservationUiSource(string packages, string repository, string directory, Guid project)
    {
        var source = Path.GetFullPath(Environment.GetEnvironmentVariable("LAUNCH_OBSERVATION_PACKAGE") ?? throw new Exception("Set the verified observation adapter package."));
        PluginId = JsonNode.Parse(File.ReadAllText(Path.Combine(source, "plugin.json")))!["id"]!.GetValue<string>();
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(packages, PluginId, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
        File.WriteAllText(Path.Combine(packages, PluginId, PluginInstallation.FileName), new JsonObject { ["projectId"] = project.ToString() }.ToJsonString());
        owners = new[] { "nginx", "ExtranetWeb", "ExtranetApi", "InternalApi", "PublicApi" }.ToDictionary(name => name,
            name => new ObservationOwner(repository, directory, project, Guid.NewGuid(), name));
        Restore();
    }
    internal void Restore() { foreach (var (name, owner) in owners) owner.Update(name == "ExtranetApi" ? "ready" : "stopped"); }
    internal bool Change(string mode)
    {
        switch (mode)
        {
            case "lock": locked ??= new FileStream(owners["ExtranetApi"].Manifest, FileMode.Open, FileAccess.Read, FileShare.None); break;
            case "unlock": locked?.Dispose(); locked = null; break;
            case "empty": foreach (var owner in owners.Values) File.Delete(owner.Manifest); break;
            case "restore": Restore(); break;
            default: return false;
        }
        return true;
    }
    public async ValueTask DisposeAsync() { locked?.Dispose(); foreach (var owner in owners.Values) await owner.DisposeAsync(); }
}
