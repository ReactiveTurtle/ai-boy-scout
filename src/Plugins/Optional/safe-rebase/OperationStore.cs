using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TodoGraph.PluginSupport;

namespace TodoGraph.SafeRebase;

public sealed record PlanInput(Guid RequestId, string Directory, string Text, string Model, string? Variant);
public sealed record Confirmation(Guid RequestId, string ExpectedToken, bool Confirmed, bool ResolveConflicts);
public sealed record RefTip(string Reference, string Sha);
public sealed record ProjectRule(string Path, string? Text);
public sealed record RebaseSnapshot(string Directory, string Common, string GitDirectory, string Head, string Branch,
    string Tracking, string Status, RefTip[] Refs, string Worktrees, string Graph, string Reflog, ProjectRule[] Rules, string Token);
public sealed record RebasePlan(string BaseRef, string BaseSha, string OldBaseSha, string Reason);
public sealed record ConflictTurn(Guid RequestId, string Commit, string[] Paths, string Fingerprint, Guid? RunId,
    long? AssignmentId = null, string? AssignmentState = null, string? IndexFingerprint = null,
    string? Summary = null, string? Evidence = null);
public sealed record InboxReplyInput(Guid RequestId, int ExpectedRevision, long InboxId, string Kind, string Value);
public sealed record InboxReplyIntent(InboxReplyInput Input, bool Confirmed = false);
public sealed record RebaseOperation(Guid Id, Guid ProjectId, PlanInput Input, string State, DateTimeOffset CreatedAt,
    RebaseSnapshot? Snapshot = null, Guid? ChatId = null, bool ChatCreationStarted = false, bool InputStarted = false,
    RebasePlan? Plan = null, string? Question = null, Confirmation? Confirmation = null, string? BackupRef = null,
    ConflictTurn? Conflict = null, int Cycle = 0, string? Message = null, string? RangeDiff = null, string? FinalHead = null,
    string? WaitingPhase = null, long? InboxId = null, string? DeliveryError = null, int Revision = 1,
    ControlInput? ReceivedControl = null, CheckReport? ReceivedReport = null, InboxReplyIntent[]? InboxReplies = null);

// Own workflow journal only. Session identities/messages remain in SessionManagement.
public sealed class OperationStore(IConfiguration configuration)
{
    public static readonly JsonSerializerOptions Json = new(RebaseJson.Default.Options);
    private string Root
    {
        get
        {
            var db = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
            var data = string.IsNullOrWhiteSpace(db)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2")
                : Path.GetDirectoryName(Path.GetFullPath(db))!;
            var configured = Path.GetFullPath(configuration["SafeRebase:DataDirectory"] ?? Path.Combine(data, "plugins", "safe-rebase"));
            // A server-selected data root can be relocated. No client path is resolved this way.
            var current = Path.GetPathRoot(configured)!;
            foreach (var part in Path.GetRelativePath(current, configured).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (part == ".") continue;
                current = Path.Combine(current, part);
                if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    current = new DirectoryInfo(current).ResolveLinkTarget(true)?.FullName ?? throw new IOException("Каталог журнала недоступен.");
            }
            PluginGit.DemandPlain(current); Directory.CreateDirectory(current); return current;
        }
    }
    private T Locked<T>(Func<string, T> action)
    {
        var root = Root;
        using var mutex = new Mutex(false, "TodoGraph.SafeRebase." + PluginGit.Digest(OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root));
        var taken = false;
        try
        {
            try { taken = mutex.WaitOne(TimeSpan.FromSeconds(10)); } catch (AbandonedMutexException) { taken = true; }
            if (!taken) throw new IOException("Журнал занят. Повторите чтение позже.");
            return action(root);
        }
        finally { if (taken) mutex.ReleaseMutex(); }
    }
    private static List<RebaseOperation> ReadAt(string root)
    {
        var file = Path.Combine(root, "operations.json"); PluginGit.DemandPlain(file);
        if (!File.Exists(file)) return [];
        if (new FileInfo(file).Length > 16 * 1024 * 1024) throw new IOException("Журнал больше 16 МиБ; данные не усечены.");
        return JsonSerializer.Deserialize<List<RebaseOperation>>(File.ReadAllText(file), Json) ?? throw new IOException("Журнал повреждён.");
    }
    public IReadOnlyList<RebaseOperation> Read() => Locked(root => ReadAt(root).ToArray());
    public RebaseOperation Get(Guid projectId, Guid id) => Read().SingleOrDefault(x => x.ProjectId == projectId && x.Id == id) ?? throw new KeyNotFoundException();
    public T Change<T>(Func<List<RebaseOperation>, T> action) => Locked(root =>
    {
        var items = ReadAt(root); var result = action(items);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(items, Json);
        if (bytes.Length > 16 * 1024 * 1024) throw new IOException("Журнал заполнен; прежние данные сохранены.");
        var file = Path.Combine(root, "operations.json"); PluginGit.DemandPlain(file);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return result;
    });
    public RebaseOperation Save(RebaseOperation operation) => Change(items =>
    {
        var i = items.FindIndex(x => x.Id == operation.Id && x.ProjectId == operation.ProjectId);
        if (i < 0 || items[i].Revision != operation.Revision) throw new InvalidOperationException("Операция изменилась. Обновите состояние.");
        return items[i] = operation with { Revision = operation.Revision + 1 };
    });
    public FileStream Lease(Guid id)
    {
        var file = Path.Combine(Root, id.ToString("N") + ".lock"); PluginGit.DemandPlain(file);
        return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    public static bool Terminal(string state) => state is "Completed" or "Cancelled" or "Declined" or "Deferred" or "Failed" or "Stale";
}
