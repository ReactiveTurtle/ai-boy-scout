using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace TodoGraph.TasksPlugin;

// Domain-owned bounded snapshots, not a second database/schema in the host.
internal sealed class TaskStore
{
    internal string Root { get; }
    public TaskStore(IConfiguration configuration)
    {
        Root = Path.Combine(configuration["Plugins:DataDirectory"] ?? throw new InvalidOperationException("Host не настроил каталог данных плагинов."), "tasks");
        Plain(Root); Directory.CreateDirectory(Root);
    }
    internal bool HasBoard { get { var file = FileName(null); Plain(file); return File.Exists(file); } }
    internal T Read<T>(Guid? project, Func<ProjectState, T> action) => Locked(project, () => action(Load(project)));
    // Worktree actions retain their real project admission but use the shared Jira registry.
    internal T ReadBoard<T>(Guid project, Func<ProjectState, T> action) => Locked(null, () => HasBoard ? action(Load(null)) : Read(project, action));
    internal T ChangeBoard<T>(Guid project, Func<ProjectState, (ProjectState State, T Result)> action) => Locked(null, () => HasBoard ? Change(null, action) : Change(project, action));
    internal T Change<T>(Guid? project, Func<ProjectState, (ProjectState State, T Result)> action) => Locked(project, () =>
    {
        var (state, result) = action(Load(project));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, TaskJson.Default.ProjectState);
        if (bytes.Length > 8 * 1024 * 1024) throw new InvalidOperationException("Данные проекта превысили 8 МиБ. Прежние данные сохранены.");
        var file = FileName(project); var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
            Plain(file); File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return result;
    });
    private string FileName(Guid? project) => Path.Combine(Root, project is { } id ? id.ToString("N") + ".json" : "jira-board.json");
    internal void InitializeBoard(Guid? source) => Locked(null, () =>
    {
        if (HasBoard) return true;
        var state = source is { } project ? Read(project, state => state) : new ProjectState([], null, []);
        var monitor = state.Monitor is not { } prior ? null : prior with { Items = prior.Items.Select(row => row.Worktree is null ? row : row with { Worktree = row.Worktree with { ProjectId = row.Worktree.ProjectId ?? source } }).ToList() };
        // Original project snapshot remains an intact historical source. Local tasks are not Jira.
        var board = state with { Items = [], Receipts = state.Receipts.Where(row => row.Kind is not ("create" or "link")).Select(row => row.Kind is "jiraLink" or "ownerUiTrack" or "creationReply" or "creationResume" or "creationRetry" ? row with { NativeProjectId = row.NativeProjectId ?? source } : row).ToList(), Monitor = monitor,
            Creations = state.Creations?.Select(row => row with { ProjectId = row.ProjectId ?? source }).ToList(), MigrationSourceProjectId = source };
        return Change(null, _ => (board, true));
    });
    internal IEnumerable<Guid> Projects()
    {
        Plain(Root);
        foreach (var file in Directory.EnumerateFiles(Root, "*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var project)) yield return project;
    }
    private ProjectState Load(Guid? project)
    {
        var file = FileName(project); Plain(file);
        if (!File.Exists(file)) return new([], null, []);
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > 8 * 1024 * 1024) throw new IOException("Данные задач больше 8 МиБ; неполный список не используется.");
            var state = JsonSerializer.Deserialize(stream, TaskJson.Default.ProjectState) ?? throw new IOException("Данные задач повреждены.");
            if (state.Items is null || state.Receipts is null || state.Items.Count > 1000 || state.Receipts.Count > 4000 ||
                state.Items.Any(item => item is null || item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Title) || item.Description is null || item.Revision < 1) ||
                state.Jira is { SetupCompleted: true } configured && (string.IsNullOrWhiteSpace(configured.SourceUrl) || configured.SourceUrl.Length > 2048) ||
                state.Receipts.Any(item => item is null || item.RequestId == Guid.Empty || string.IsNullOrEmpty(item.Digest)) ||
                state.Items.Select(item => item.Id).Distinct().Count() != state.Items.Count ||
                state.Receipts.Select(item => item.RequestId).Distinct().Count() != state.Receipts.Count ||
                state.Statuses is { } statuses && !JiraStatuses.Valid(statuses) ||
                state.Creations is { } creations && (creations.Count > 128 || creations.Any(row => row is null || row.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(row.IssueId)) || creations.Select(row => row.RequestId).Distinct().Count() != creations.Count) ||
                state.Searches is { } searches && (searches.Count > 128 || searches.Any(row => row is null || row.RequestId == Guid.Empty || row.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(row.IssueId) || row.Trees?.Count > 256 || row.Candidates?.Count > 5) || searches.Select(row => row.RequestId).Distinct().Count() != searches.Count) ||
                state.MrRecoveries is { } recoveries && (recoveries.Count > 128 || recoveries.Any(row => row is null || row.RequestId == Guid.Empty || row.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(row.IssueId) || row.Target is null || row.Account is null || row.ExpectedRevision < 0 || row.Message is null || row.Message.Length > 4096 || row.Target.Stage is not ("links" or "candidates" or "verify") || row.State is not ("WaitingDecision" or "Ready" or "Deferred" or "Canceled" or "Blocked")) || recoveries.Select(row => row.RequestId).Distinct().Count() != recoveries.Count) ||
                state.Monitor is { } monitor && (monitor.Revision < 1 || monitor.Items is null || monitor.Items.Count > 2000 ||
                    monitor.Phase is not ("discover" or "refresh") || monitor.Cursor < 0 || monitor.Cursor > 10050 ||
                    monitor.Loading is { } loading && !JiraLoading.Valid(loading) ||
                    monitor.Items.Any(item => item is null || item.Issue is null || string.IsNullOrWhiteSpace(item.Issue.Id) || item.WorktreeRevision < 0 ||
                        item.Issue.Sprints is { } sprints && (sprints.Items is null || sprints.Items.Count > 64 || sprints.Error?.Length > 512 ||
                            sprints.Items.Any(sprint => sprint is null || sprint.Id <= 0 || string.IsNullOrWhiteSpace(sprint.Name) || sprint.Name.Length > 512 || sprint.State is not ("active" or "future" or "closed")) ||
                            sprints.Items.Select(sprint => sprint.Id).Distinct().Count() != sprints.Items.Count)) ||
                    monitor.Items.Select(item => item.Issue.Id).Distinct().Count() != monitor.Items.Count))
                throw new IOException("Данные задач повреждены; записи не заменены пустым списком.");
            return state;
        }
        catch (JsonException) { throw new IOException("Данные задач повреждены; восстановите сохранённый файл, не создавая новый список поверх него."); }
    }
    private T Locked<T>(Guid? project, Func<T> action)
    {
        if (project == Guid.Empty) throw new ArgumentException("Выберите проект.");
        var key = OperatingSystem.IsWindows() ? FileName(project).ToUpperInvariant() : FileName(project);
        using var mutex = new Mutex(false, (OperatingSystem.IsWindows() ? @"Global\" : "") + "TodoGraph.Tasks." + Digest(key));
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Данные задач сейчас заняты. Повторите чтение исходного запроса.");
            Plain(Root); return action();
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    internal static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static void Plain(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
            if ((File.Exists(item) || Directory.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Каталог данных задач содержит junction/symlink. Требуется обычный каталог, обход не выполняется.");
    }
    internal static Receipt? Prior(ProjectState state, Guid request, string kind, string digest)
    {
        if (request == Guid.Empty) throw new ArgumentException("RequestId обязателен.");
        if ((state.Searches ?? []).Any(row => row.RequestId == request)) throw new InvalidOperationException("RequestId уже связан с поиском worktree.");
        if (state.Receipts.SingleOrDefault(item => item.RequestId == request) is { } prior)
        {
            if (prior.Kind != kind || prior.Digest != digest) throw new InvalidOperationException("RequestId уже связан с другим действием. Проверьте исходную квитанцию.");
            return prior;
        }
        if (state.Receipts.Count >= 4000) throw new InvalidOperationException("Достигнут предел 4000 квитанций проекта; история не удалялась. Требуется отдельное решение по архивированию.");
        return null;
    }
    internal static TaskReceipt View(Receipt receipt) => new(receipt.RequestId, "Completed", receipt.Task, receipt.SettingsRevision, receipt.MonitorRevision, receipt.StatusRevision, receipt.JiraWorktree);
}
