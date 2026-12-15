using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

internal sealed class PluginPackageScripts(PluginCatalog catalog, IPluginProjectSettings settings) : IPluginPackageScripts
{
    public async Task<string> ResolveAsync(string pluginId, Guid projectId, string relativePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || string.IsNullOrWhiteSpace(pluginId)) throw new ArgumentException("Укажите проект и установленный пакет скрипта.");
        var state = (await catalog.ProjectCatalog(projectId, settings, token)).Plugins.SingleOrDefault(item => item.Id == pluginId);
        if (state?.Enabled != true) throw new InvalidOperationException("Пакет скрипта недоступен для проекта. Проверьте явную установку, принадлежность, включение и зависимости; source-путь не является заменой.");
        token.ThrowIfCancellationRequested();
        return catalog.PackageScript(pluginId, relativePath);
    }
}

public sealed partial class PluginCatalog
{
    internal string PackageScript(string pluginId, string relativePath)
    {
        var package = loaded.SingleOrDefault(item => item.Manifest.Id == pluginId) ?? throw new KeyNotFoundException("Пакет не загружен host.");
        var script = Child(package.Directory, relativePath);
        if (!script.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || !File.Exists(script))
            throw new ArgumentException("Нужен существующий относительный .ps1 внутри установленного пакета.");
        return script;
    }
}
