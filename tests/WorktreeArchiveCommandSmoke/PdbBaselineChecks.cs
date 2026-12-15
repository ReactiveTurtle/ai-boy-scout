using System.Reflection.Metadata;
using System.Text.Json;

internal static class PdbBaselineChecks
{
    internal static void Compare(string previous, string next, bool recoveryOnly = false, bool recoveryActions = false, bool backupLifecycle = false)
    {
        var old = Documents(previous); var current = Documents(next);
        var changed = old.Keys.Union(current.Keys).Where(path => old.GetValueOrDefault(path) != current.GetValueOrDefault(path))
            .Select(path => new { path, previous = old.GetValueOrDefault(path), next = current.GetValueOrDefault(path) }).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(changed, new JsonSerializerOptions { WriteIndented = true }));
        if (recoveryOnly && changed.Any(document => !document.path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) &&
            Path.GetFileName(document.path) is not ("RemovalRecovery.cs" or "RemovalQueueStore.cs") &&
            !(recoveryActions && Path.GetFileName(document.path) is "WorktreesPlugin.cs" or "ArchiveCommands.FailedAttempts.cs") &&
            !(backupLifecycle && Path.GetFileName(document.path) is "WorktreeBackups.cs" or "ArchivedRemoval.Backup.cs" or "ArchivedRemoval.cs" or "RemovalQueue.cs" or "UnavailableWorktree.cs" or "WorktreeJson.cs" or "WorktreeRemoval.cs" or "ArchiveCommands.cs" or "ArchiveCommands.Restore.cs" or "ArchiveAvailability.cs" or "ArchiveRetention.cs")))
            throw new InvalidOperationException("Prepared package contains unrelated backend source changes. Do not publish it.");
    }
    private static Dictionary<string, string> Documents(string path)
    {
        using var stream = File.OpenRead(path); using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
        var reader = provider.GetMetadataReader(); return reader.Documents.Select(handle => reader.GetDocument(handle))
            .ToDictionary(document => reader.GetString(document.Name), document => Convert.ToHexString(reader.GetBlobBytes(document.Hash)));
    }
}
