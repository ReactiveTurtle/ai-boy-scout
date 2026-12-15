using Microsoft.Extensions.Logging;

namespace TodoGraph.Plugins.Host;

// Retirement evidence is never a single-package journal or an execution permit.
internal static class PluginRetirementStartupFence
{
    internal const string Message = "Обнаружено незавершённое согласованное переключение пакетов. Сохраните свидетельства retirement; одиночное восстановление пакета не снимает блокировку.";

    internal static HashSet<string> Read(string pluginDirectory, ILogger? logger = null)
    {
        var evidence = PluginRetirementEvidence.Read(pluginDirectory);
        var blocked = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var observation in evidence.Observations)
        {
            blocked.Add(observation.RetiredId);
            blocked.Add(observation.ReplacementId);
        }
        var unaddressed = 0;
        foreach (var diagnostic in evidence.Diagnostics)
        {
            blocked.UnionWith(diagnostic.KnownIds);
            if (diagnostic.KnownIds.Count == 0) unaddressed++;
        }
        if (unaddressed != 0)
            logger?.LogWarning("Retirement evidence has {Count} diagnostics without an addressable plugin ID. Inspect the catalog's .retirements store; only known IDs are fenced.", unaddressed);
        return blocked;
    }

    internal static bool Matches(HashSet<string> blocked, string id, string? folder) =>
        blocked.Contains(id) || folder is not null && blocked.Contains(Path.GetFileName(folder));

    internal static void DemandClear(string pluginDirectory, string id, string? folder)
    {
        if (Matches(Read(pluginDirectory), id, folder)) throw new InvalidOperationException(Message);
    }
}
