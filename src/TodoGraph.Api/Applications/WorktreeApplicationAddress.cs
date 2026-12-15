namespace TodoGraph.Api.Applications;

internal static class WorktreeApplicationAddress
{
    internal static string Full(string directory) => !string.IsNullOrWhiteSpace(directory) && directory.Length <= 4096 && Path.IsPathFullyQualified(directory)
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) : throw new ArgumentException("Укажите абсолютный адрес worktree.");
    internal static bool Same(string left, string right) => string.Equals(Full(left), Full(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    internal static void DemandPlain(string directory)
    {
        for (string? current = Full(directory); current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse-пути не разрешены для запуска worktree.");
    }
}
