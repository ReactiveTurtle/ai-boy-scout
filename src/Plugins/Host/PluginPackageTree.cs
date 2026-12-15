using System.Security.Cryptography;
using System.Text.Json;

namespace TodoGraph.Plugins.Host;

// Bounded, read-only inventory. No package configuration, MSBuild, JS or DLL is executed.
internal sealed record PluginTreeEntry(string Path, long Length, string? Sha256);
internal sealed record PluginPackageTree(string Root, PluginTreeEntry[] Entries, string Fingerprint)
{
    internal static PluginPackageTree Read(string directory)
    {
        var root = System.IO.Path.GetFullPath(directory).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        PluginCatalog.DemandPlain(root);
        if (!Directory.Exists(root)) throw new IOException("Package directory is missing: " + root);
        var entries = new List<PluginTreeEntry>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(); pending.Push(root); long bytes = 0;
        while (pending.TryPop(out var current))
            foreach (var path in Directory.EnumerateFileSystemEntries(current))
            {
                PluginCatalog.DemandPlain(path);
                var relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
                if (!names.Add(relative) || relative.Split('/').Any(part => part is "" or "." or ".." || part.Contains(':')))
                    throw new InvalidDataException("Ambiguous package path: " + relative);
                if (entries.Count >= 4096) throw new InvalidDataException("Package has more than 4096 entries.");
                if (Directory.Exists(path)) { entries.Add(new(relative, 0, null)); pending.Push(path); }
                else
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    bytes = checked(bytes + stream.Length);
                    if (bytes > 268435456) throw new InvalidDataException("Package is larger than 256 MiB.");
                    entries.Add(new(relative, stream.Length, Convert.ToHexString(SHA256.HashData(stream))));
                }
            }
        var ordered = entries.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray();
        return new(root, ordered, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ordered))));
    }

    internal void CopyTo(string target)
    {
        PluginCatalog.DemandPlain(target);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("Snapshot destination already exists.");
        Directory.CreateDirectory(target);
        foreach (var entry in Entries)
        {
            var destination = System.IO.Path.Combine(target, entry.Path);
            if (entry.Sha256 is null) Directory.CreateDirectory(destination);
            else
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
                using var input = new FileStream(System.IO.Path.Combine(Root, entry.Path), FileMode.Open, FileAccess.Read, FileShare.Read);
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output); output.Flush(flushToDisk: true);
            }
        }
        if (Read(target).Fingerprint != Fingerprint || Read(Root).Fingerprint != Fingerprint)
            throw new IOException("Package changed while snapshotting; nothing was published.");
    }
}
