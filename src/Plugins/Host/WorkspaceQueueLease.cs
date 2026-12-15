using System.Globalization;
using System.Text.Json;

namespace TodoGraph.Plugins.Host;

internal sealed record WorkspaceQueueWait(int Position, int Total, string Owner);

// The same Windows file-sharing/FIFO wire protocol as scripts/workspace-lock.ps1.
// Host owns these handles; a pipe/client disconnect cannot release them.
internal sealed class WorkspaceQueueLease(FileStream stream) : IDisposable
{
    public void Dispose() => stream.Dispose();

    internal static async Task<WorkspaceQueueLease> AcquireAsync(string path, string session, string command, bool shared,
        Action<WorkspaceQueueWait> waiting, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Workspace deployment admission requires Windows file-sharing semantics.");
        PluginCatalog.DemandPlain(path); Directory.CreateDirectory(path + ".queue");
        FileStream? ticket = null; FileStream? owned = null; string? ticketPath = null;
        WorkspaceQueueWait? last = null;
        try
        {
            while (owned is null)
            {
                token.ThrowIfCancellationRequested();
                using (var guard = TryOpen(path + ".queue.lock", FileMode.OpenOrCreate, FileShare.None))
                {
                    if (guard is not null)
                    {
                        var tickets = new List<string>();
                        foreach (var candidate in Directory.GetFiles(path + ".queue", "*.json").Order(StringComparer.Ordinal))
                        {
                            using var probe = TryOpen(candidate, FileMode.Open, FileShare.None);
                            if (probe is null) tickets.Add(candidate); else { probe.Dispose(); File.Delete(candidate); }
                        }
                        if (ticket is null)
                        {
                            var sequence = DateTime.UtcNow.Ticks;
                            if (tickets.Count > 0) sequence = Math.Max(sequence, checked(long.Parse(Path.GetFileName(tickets[^1]).Split('-')[0], CultureInfo.InvariantCulture) + 1));
                            ticketPath = Path.Combine(path + ".queue", sequence.ToString("D20", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".json");
                            ticket = new FileStream(ticketPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
                            Write(ticket, new { requestId = Path.GetFileNameWithoutExtension(ticketPath), sessionId = session, processId = Environment.ProcessId,
                                hostName = Environment.MachineName, queuedAt = DateTimeOffset.UtcNow.ToString("o"), command });
                            tickets.Add(ticketPath);
                        }
                        var position = tickets.IndexOf(ticketPath!) + 1;
                        if (position == 1) owned = TryOpen(path, FileMode.OpenOrCreate, shared ? FileShare.ReadWrite : FileShare.Read);
                        if (owned is not null)
                        {
                            Write(owned, new { sessionId = session, processId = Environment.ProcessId, hostName = Environment.MachineName,
                                startedAt = DateTimeOffset.UtcNow.ToString("o"), command, mode = shared ? "Shared" : "Exclusive" });
                            ticket.Dispose(); File.Delete(ticketPath!); ticket = null;
                        }
                        else
                        {
                            var wait = new WorkspaceQueueWait(position, tickets.Count, Owner(path));
                            if (wait != last) { waiting(wait); last = wait; }
                        }
                    }
                }
                if (owned is null) await Task.Delay(100, token);
            }
            var result = new WorkspaceQueueLease(owned); owned = null; return result;
        }
        finally { owned?.Dispose(); ticket?.Dispose(); } // Abandoned tickets are cleaned only under the next queue guard.
    }

    private static FileStream? TryOpen(string path, FileMode mode, FileShare share)
    {
        PluginCatalog.DemandPlain(path);
        try { return new FileStream(path, mode, FileAccess.ReadWrite, share); }
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33) { return null; }
    }
    private static void Write(FileStream file, object value)
    { file.SetLength(0); file.Position = 0; JsonSerializer.Serialize(file, value); file.Flush(flushToDisk: true); }
    private static string Owner(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(file); var buffer = new char[4096]; var count = reader.ReadBlock(buffer, 0, buffer.Length);
            return new string(buffer, 0, count) + (count == buffer.Length ? " [owner metadata truncated]" : "");
        }
        catch (IOException) { return "Owner metadata is temporarily unavailable; file handle remains authoritative."; }
    }
}
