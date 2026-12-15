using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

internal static class SnapshotFiles
{
    internal static string ResolveRoot(IConfiguration configuration)
    {
        var database = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
        var data = string.IsNullOrWhiteSpace(database)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2")
            : Path.GetDirectoryName(Path.GetFullPath(database))!;
        var configured = Path.GetFullPath(configuration["GitLabComments:DataDirectory"] ?? Path.Combine(data, "plugins", "gitlab-comments"));
        // The server-selected data root can legitimately be relocated by a junction.
        // Resolve that trusted address once, before accepting any state filenames.
        // Reparse points subsequently introduced inside it remain denied.
        var current = Path.GetPathRoot(configured)!;
        foreach (var part in Path.GetRelativePath(current, configured).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part == ".") continue;
            current = Path.Combine(current, part);
            if (File.Exists(current)) throw new IOException("Каталог данных GitLab указывает на файл.");
            if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                current = new DirectoryInfo(current).ResolveLinkTarget(true)?.FullName
                    ?? throw new IOException("Не удалось разрешить адрес каталога данных GitLab.");
        }
        PluginGit.DemandPlain(current);
        return current;
    }
    internal static string ReadSnapshot(string file, long maximum, string oversized)
    {
        var text = "";
        WithSnapshotLock(file, () =>
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
            if (stream.Length > maximum) throw new InvalidOperationException(oversized);
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            text = reader.ReadToEnd();
        });
        return text;
    }
    internal static string SnapshotMutexName(string file) => (OperatingSystem.IsWindows() ? @"Global\" : "") + "TodoGraph.GitLabComments.State." +
        PluginGit.Digest(OperatingSystem.IsWindows() ? Path.GetFullPath(file).ToUpperInvariant() : Path.GetFullPath(file));
    // Mutex ownership never spans await: only synchronous open/read or publish
    // happens here. OS abandonment releases a crashed process's ownership.
    internal static void WithSnapshotLock(string file, Action action)
    {
        using var mutex = new Mutex(false, SnapshotMutexName(file)); var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { acquired = true; } // We now own it; the caller still validates the complete file.
            if (!acquired) throw new IOException("Истекло ожидание доступа к состоянию GitLab; действие не подтверждено.");
            PluginGit.DemandPlain(file); action();
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    internal static void PublishSnapshot(string temporary, string file)
    {
        // Directory enumeration must not observe an intermediate replacement.
        WithSnapshotLock(Path.Combine(Path.GetDirectoryName(file)!, ".index"), () =>
            WithSnapshotLock(file, () => File.Move(temporary, file, true)));
    }
}
