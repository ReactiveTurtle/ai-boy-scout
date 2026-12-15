using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace TodoGraph.BoyScoutPlugin;

// Owner-local durable snapshots. No host schema, DB connection, scheduler or session registry.
internal sealed class ScoutStore : IDisposable
{
    internal const int MaximumBytes = 32 * 1024 * 1024;
    internal string Root { get; }
    private readonly SemaphoreSlim snapshots = new(1, 1);
    private int snapshotRequests;
    public void Dispose() => snapshots.Dispose();
    public ScoutStore(IConfiguration configuration)
    {
        Root = Path.Combine(configuration["Plugins:DataDirectory"] ?? throw new InvalidOperationException("Не настроен каталог данных плагинов."), "boy-scout");
        Plain(Root); Directory.CreateDirectory(Root);
    }
    internal IEnumerable<Guid> Projects() => Directory.EnumerateFiles(Root, "*.json").Select(Path.GetFileNameWithoutExtension)
        .Where(name => Guid.TryParseExact(name, "N", out _)).Select(name => Guid.ParseExact(name!, "N")).ToArray();
    internal T Read<T>(Guid project, Func<ProjectState, T> action) => Locked(project, () => action(Load(project)));
    internal T Change<T>(Guid project, Func<ProjectState, (ProjectState State, T Result)> action) => Locked(project, () =>
    {
        var original = Load(project); var (state, result) = action(original);
        if (state != original) Save(project, state); return result;
    });
    internal JsonObject Command(Guid project, Guid request, string digest, Func<ProjectState, (ProjectState State, JsonObject Result)> action) => Change(project, state =>
    {
        if (request == Guid.Empty) throw new ArgumentException("Нужен непустой requestId.");
        if (state.Receipts.SingleOrDefault(receipt => receipt.RequestId == request) is { } prior)
        {
            if (prior.Digest != digest) throw new InvalidOperationException("Этот requestId уже использован для другого запроса.");
            return (state, Envelope(prior));
        }
        if (state.Receipts.Count >= 32000) throw new InvalidOperationException("Достигнут предел квитанций. История сохранена; требуется согласовать архивирование.");
        var (changed, result) = action(state); var receipt = new Receipt(request, digest, result);
        return (changed with { Receipts = [.. changed.Receipts, receipt] }, Envelope(receipt));
    });
    internal JsonObject? Receipt(Guid project, Guid request) => Read(project, state => state.Receipts.SingleOrDefault(row => row.RequestId == request) is { } row ? Envelope(row) : null);
    internal static JsonObject Envelope(Receipt receipt) => new() { ["requestId"] = receipt.RequestId.ToString(), ["state"] = "Completed", ["result"] = receipt.Result.DeepClone() };
    internal static JsonObject View(Observation item)
    {
        var value = JsonSerializer.SerializeToNode(item, ScoutJson.Default.Observation)!.AsObject();
        value.Remove("observationText"); return value;
    }
    internal static JsonObject View(Processing value) => new() { ["enabled"] = value.Enabled, ["revision"] = value.Revision,
        ["error"] = value.Error, ["decisionExternalId"] = value.DecisionExternalId, ["decisionId"] = value.DecisionId, ["decisionStatus"] = value.DecisionStatus };
    internal static string Now() => DateTimeOffset.UtcNow.ToString("O");
    internal static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static string PathKey(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    internal static bool SamePath(string a, string b) => string.Equals(PathKey(a), PathKey(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    internal static void Plain(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
            if ((File.Exists(item) || Directory.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Путь содержит symlink/junction. Выберите обычный каталог; обход не выполняется.");
    }
    private string FileName(Guid project) => Path.Combine(Root, project.ToString("N") + ".json");
    private ProjectState Load(Guid project)
    {
        var file = FileName(project); Plain(file);
        if (!File.Exists(file)) return new(1, 1, [], new(false, 0, null, null, null, null), [], []);
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > MaximumBytes) throw new IOException("Данные больше 32 МиБ; неполный снимок не используется.");
            var state = JsonSerializer.Deserialize(stream, ScoutJson.Default.ProjectState) ?? throw new IOException("Пустой снимок Boy Scout.");
            if (state.Version != 1 || state.Items is null || state.Receipts is null || state.Imports is null || state.Processing is null ||
                state.NextSequence < 1 || state.Items.Any(item => item is null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrWhiteSpace(item.ObservationText) || string.IsNullOrWhiteSpace(item.Project) ||
                    item.History is null || item.Reviews is null || item.Sequence < 1 || !ScoutService.ValidStatus(item.Status) ||
                    item.Reviews.Any(review => review is null || review.Id == Guid.Empty || string.IsNullOrWhiteSpace(review.State) || review.Context is null) ||
                    item.Reviews.Select(review => review.Id).Distinct().Count() != item.Reviews.Count) ||
                state.Items.Select(item => item.Id).Distinct().Count() != state.Items.Count || state.Items.Select(item => item.Sequence).Distinct().Count() != state.Items.Count ||
                state.NextSequence <= state.Items.Select(item => item.Sequence).DefaultIfEmpty().Max() ||
                state.Receipts.Any(row => row is null || row.RequestId == Guid.Empty || row.Result is null) || state.Receipts.Select(row => row.RequestId).Distinct().Count() != state.Receipts.Count)
                throw new IOException("Некорректный снимок Boy Scout. Он не заменён пустыми данными.");
            return state;
        }
        catch (JsonException error) { throw new IOException("Данные Boy Scout повреждены; восстановите сохранённый снимок.", error); }
    }
    private void Save(Guid project, ProjectState state)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, ScoutJson.Default.ProjectState);
        if (bytes.Length > MaximumBytes) throw new IOException("Достигнут предел 32 МиБ проекта; прежние данные сохранены. Требуется отдельное архивирование.");
        var file = FileName(project); var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
            Plain(file); File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private T Locked<T>(Guid project, Func<T> action)
    {
        if (project == Guid.Empty) throw new ArgumentException("Выберите проект.");
        // Bound both parsing work and synchronous waiters across all projects. Normal
        // polling/import can wait briefly behind the worker instead of spuriously failing.
        if (Interlocked.Increment(ref snapshotRequests) > 17)
        { Interlocked.Decrement(ref snapshotRequests); throw new IOException("Очередь снимков Boy Scout заполнена. Повторите чтение/сверьте прежнюю квитанцию; новая запись не принята."); }
        try
        {
            if (!snapshots.Wait(TimeSpan.FromSeconds(5))) throw new IOException("Истекло ожидание снимка Boy Scout. Исходные данные и requestId сохранены.");
            try { return FileLocked(project, action); }
            finally { snapshots.Release(); }
        }
        finally { Interlocked.Decrement(ref snapshotRequests); }
    }
    private T FileLocked<T>(Guid project, Func<T> action)
    {
        var key = OperatingSystem.IsWindows() ? FileName(project).ToUpperInvariant() : FileName(project);
        using var mutex = new Mutex(false, (OperatingSystem.IsWindows() ? @"Global\" : "") + "TodoGraph.BoyScout." + Digest(key));
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Снимок Boy Scout занят. Повторите чтение исходного запроса.");
            Plain(Root); return action();
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
}
