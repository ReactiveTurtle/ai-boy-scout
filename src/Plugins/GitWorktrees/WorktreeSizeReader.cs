using TodoGraph.PluginSupport;
using System.IO.Enumeration;

namespace TodoGraph.GitWorktreesPlugin;

/// <summary>Logical file lengths, including ignored files. Never follows reparse points or reads file contents.</summary>
public class WorktreeSizeReader
{
    public virtual Task<(long Bytes, long SkippedLinks)> ReadAsync(string directory, CancellationToken token, IReadOnlyList<string>? excludedWorktrees = null) => Task.Run(() =>
    {
        directory = PluginGit.Address(directory);
        PluginGit.DemandPlain(directory);
        long bytes = 0, links = 0;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var excluded = new HashSet<string>((excludedWorktrees ?? []).Select(PluginGit.Address), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        // Use the metadata already returned by the OS enumerator. Walking every
        // directory's full ancestor chain and allocating FileInfo per file turns
        // a large dependency tree into millions of redundant metadata requests.
        var entries = new FileSystemEnumerable<(long Length, bool Link)>(directory, (ref FileSystemEntry entry) =>
        {
            token.ThrowIfCancellationRequested();
            var link = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
            return (entry.IsDirectory || link ? 0 : entry.Length, link);
        }, options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                token.ThrowIfCancellationRequested();
                return !entry.FileName.Equals(".git".AsSpan(), comparison);
            },
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
            {
                token.ThrowIfCancellationRequested();
                return (entry.Attributes & FileAttributes.ReparsePoint) == 0 && !entry.FileName.Equals(".git".AsSpan(), comparison)
                    && (excluded.Count == 0 || !excluded.Contains(entry.ToFullPath()));
            }
        };
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Link) links++;
            else bytes = checked(bytes + entry.Length);
        }
        token.ThrowIfCancellationRequested();
        return (bytes, links);
    }, token);
}
