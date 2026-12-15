namespace ModuleContracts.Plugins;

/// <summary>Host-owned resolution of a script in a loaded installed package, never in authoring sources.
/// Validates effective project availability and plain package-relative .ps1 paths. Resolving a path is not execution permission.
/// Trusted in-process callers remain responsible for explicit user admission and their workflow; pluginId is not authentication.</summary>
public interface IPluginPackageScripts
{
    Task<string> ResolveAsync(string pluginId, Guid projectId, string relativePath, CancellationToken token);
}
