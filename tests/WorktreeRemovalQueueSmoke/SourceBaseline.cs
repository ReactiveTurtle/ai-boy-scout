using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text.Json;

internal static class SourceBaseline
{
    internal static void Read(string pdb, string[]? allowed = null)
    {
        using var stream = File.OpenRead(pdb);
        using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
        var metadata = provider.GetMetadataReader();
        var documents = metadata.Documents.Select(handle =>
        {
            var doc = metadata.GetDocument(handle); var path = metadata.GetString(doc.Name);
            var expected = Convert.ToHexString(metadata.GetBlobBytes(doc.Hash));
            var actual = File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null;
            return new { path, expected, actual, matches = actual == expected };
        }).Where(doc => doc.path.Contains("GitWorktrees", StringComparison.OrdinalIgnoreCase) && !doc.path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).ToArray();
        string[] changed = ["ArchivedRemoval.cs", "RemovalQueue.cs", "RemovalQueueStore.cs", "RemovalRecovery.cs", "UnavailableWorktree.cs", "WorktreeRemoval.cs", "WorktreesPlugin.cs"];
        var unexpected = documents.Where(doc => !doc.matches && !(allowed ?? changed).Contains(Path.GetFileName(doc.path), StringComparer.Ordinal)).ToArray();
        if (unexpected.Length != 0) throw new InvalidOperationException("Unrelated backend source differs from the original: " + string.Join(", ", unexpected.Select(doc => doc.path)));
        Console.WriteLine(JsonSerializer.Serialize(documents, new JsonSerializerOptions { WriteIndented = true }));
    }
}
