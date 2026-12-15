using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;

namespace TodoGraph.PluginSupport;

/// <summary>Owner-local bounded read snapshots. Never use for mutation validation.</summary>
public abstract class BackgroundReadCache : BackgroundService
{
    private sealed class Entry(Guid project, string repository, string directory, string part)
    {
        public Guid Project = project;
        public string Repository = repository, Directory = directory, Part = part;
        public JsonObject? Snapshot;
        public DateTimeOffset? UpdatedAt;
        public DateTimeOffset Due;
        public string? Error;
        public string? StorageError;
        public bool Restored;
        public bool Reading;
        public bool RefreshAgain;
        public CancellationTokenSource? ReadingCancellation;
    }
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly object sync = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly IServiceScopeFactory scopes;
    private readonly string owner, root;
    private readonly TimeSpan interval;
    private string? restoreError;
    private const int MaxBytes = 32 * 1024 * 1024, MaxEntries = 64;
    protected virtual IReadOnlyList<string> Parts => ["catalog"];
    protected BackgroundReadCache(IServiceScopeFactory scopes, IConfiguration configuration, string owner)
    {
        this.scopes = scopes; this.owner = owner;
        var db = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
        var data = string.IsNullOrWhiteSpace(db) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2") : Path.GetDirectoryName(Path.GetFullPath(db))!;
        root = Path.GetFullPath(Path.Combine(configuration["BackgroundReadCache:DataDirectory"] ?? configuration["Plugins:DataDirectory"] ?? Path.Combine(data, "plugins"), owner, "read-snapshots"));
        var replaceable = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)) + Path.DirectorySeparatorChar;
        if ((root + Path.DirectorySeparatorChar).StartsWith(replaceable, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("Durable read snapshots must be outside the replaceable application/package directory.");
        PluginGit.DemandPlain(root); System.IO.Directory.CreateDirectory(root);
        interval = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("BackgroundReadCache:IntervalSeconds", 30), 2, 300));
        foreach (var path in System.IO.Directory.EnumerateFiles(root, "*.json").Take(MaxEntries + 1))
        {
            try
            {
                PluginGit.DemandPlain(path);
                if (new FileInfo(path).Length > MaxBytes || entries.Count >= MaxEntries) throw new IOException("Превышен лимит сохранённых снимков.");
                var json = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new IOException("Некорректный снимок.");
                string Text(string name) => json[name]?.GetValue<string>() ?? throw new IOException("В снимке отсутствует " + name);
                var entry = new Entry(Guid.Parse(Text("projectId")), PluginGit.Address(Text("repository")), Text("directory"), Text("part"))
                { Snapshot = json["snapshot"]?.DeepClone().AsObject(), UpdatedAt = json["updatedAt"]?.GetValue<DateTimeOffset>(), Error = json["error"]?.GetValue<string>(), Restored = true };
                if (entry.Project == Guid.Empty || !Parts.Contains(entry.Part) || entry.Snapshot is not null && entry.UpdatedAt is null || Path.GetFileName(path) != Key(entry) + ".json") throw new IOException("Адрес или время снимка повреждены.");
                entries.Add(Key(entry), entry);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or FormatException or ArgumentException or System.Text.Json.JsonException)
            { restoreError = "Часть сохранённых снимков не прочитана. Повторите обновление нужного представления; исходные файлы оставлены."; }
        }
    }
    private static string Key(Entry e) => PluginGit.Digest(e.Project + "\n" + (OperatingSystem.IsWindows() ? e.Directory.ToUpperInvariant() : e.Directory) + "\n" + e.Part);
    // Unlike Observe, a worker's last-good lookup must never register/resurrect a forgotten context.
    protected JsonObject? LastSnapshot(Guid project, string repository, string directory, string part)
    {
        lock (sync)
        {
            var entry = entries.GetValueOrDefault(Key(new(project, repository, directory, part)));
            return entry is not null && PluginGit.Same(entry.Repository, repository) ? entry.Snapshot?.DeepClone().AsObject() : null;
        }
    }
    public JsonObject Observe(Guid project, string repository, string directory, string part, bool refresh = false)
    {
        if (project == Guid.Empty || !Parts.Contains(part) || directory is null || directory.Length > 32768) throw new ArgumentException("Некорректный адрес снимка.");
        repository = PluginGit.Address(repository); if (directory.Length > 0) directory = PluginGit.Address(directory);
        var candidate = new Entry(project, repository, directory, part);
        lock (sync)
        {
            if (!entries.TryGetValue(Key(candidate), out var entry))
            {
                if (entries.Count >= MaxEntries) throw new InvalidOperationException("Достигнут лимит 64 фоновых контекстов. Освободите ненужные контексты в форме ниже. Если они принадлежат другому проекту, откройте его список или Diff.");
                Save(candidate); entries.Add(Key(candidate), entry = candidate);
            }
            if (!PluginGit.Same(entry.Repository, repository))
            { entry.ReadingCancellation?.Cancel(); entry.Repository = repository; entry.Snapshot = null; entry.UpdatedAt = null; entry.Error = "Репозиторий проекта изменился; ожидается новый снимок."; entry.Restored = false; entry.Due = default; entry.RefreshAgain = entry.Reading; Save(entry); }
            ScheduleRestored(entry);
            if (refresh) { if (entry.Reading) entry.RefreshAgain = true; else entry.Due = default; }
            Signal();
            return new() { ["loaded"] = entry.Snapshot is not null, ["updating"] = entry.Reading || entry.Due <= DateTimeOffset.UtcNow,
                ["observedAt"] = entry.UpdatedAt, ["nextRefreshAt"] = NextRefreshAt(entry), ["contextLimitReached"] = entries.Count >= MaxEntries, ["error"] = entry.Error, ["storageError"] = entry.StorageError ?? restoreError, ["intervalSeconds"] = IntervalFor(entry.Part).TotalSeconds, ["snapshot"] = entry.Snapshot?.DeepClone() };
        }
    }
    public JsonObject Watches(Guid project)
    {
        lock (sync) return new() { ["items"] = new JsonArray(entries.Values.Where(e => e.Project == project).Select(e => (JsonNode)new JsonObject
        { ["directory"] = e.Directory, ["part"] = e.Part, ["updatedAt"] = e.UpdatedAt, ["nextRefreshAt"] = NextRefreshAt(e), ["updating"] = e.Reading || e.Due <= DateTimeOffset.UtcNow, ["error"] = e.Error }).ToArray()) };
    }
    private static DateTimeOffset? NextRefreshAt(Entry entry) => entry.Reading || entry.Due <= DateTimeOffset.UtcNow ? null : entry.Due;
    // Owner policy, not a host/API capability. Defaults for other owners stay unchanged.
    protected virtual TimeSpan RefreshInterval(string part) => interval;
    protected virtual bool PreserveRefreshSchedule(string part) => false;
    private TimeSpan IntervalFor(string part)
    {
        var value = RefreshInterval(part);
        if (value < TimeSpan.FromSeconds(2) || value > TimeSpan.FromDays(1)) throw new InvalidOperationException("Интервал фонового чтения должен быть от 2 секунд до суток.");
        return value;
    }
    private void ScheduleRestored(Entry entry)
    {
        if (!entry.Restored) return;
        // Runs only AFTER construction: virtual owner policy must not run in the base ctor.
        entry.Due = !PreserveRefreshSchedule(entry.Part) || entry.Snapshot is null || ContinueReading(entry.Part, entry.Snapshot) || entry.UpdatedAt is null
            ? default : entry.UpdatedAt.Value + IntervalFor(entry.Part);
        entry.Restored = false;
    }
    public void Forget(Guid project, string directory, string part)
    {
        if (directory.Length > 0) directory = PluginGit.Address(directory);
        lock (sync)
        {
            var key = Key(new(project, "", directory, part));
            if (entries.TryGetValue(key, out var entry))
            { var file = Path.Combine(root, key + ".json"); PluginGit.DemandPlain(file); File.Delete(file); entries.Remove(key); entry.ReadingCancellation?.Cancel(); }
        }
    }
    private void Signal() { if (wake.CurrentCount == 0) { try { wake.Release(); } catch (SemaphoreFullException) { } } }
    private void Save(Entry e)
    {
        try
        {
            var json = new JsonObject { ["projectId"] = e.Project.ToString(), ["repository"] = e.Repository, ["directory"] = e.Directory, ["part"] = e.Part,
                ["snapshot"] = e.Snapshot?.DeepClone(), ["updatedAt"] = e.UpdatedAt, ["error"] = e.Error };
            var bytes = Encoding.UTF8.GetBytes(json.ToJsonString());
            if (bytes.Length > MaxBytes) throw new IOException("Снимок превышает 32 МиБ; прежний результат сохранён.");
            var file = Path.Combine(root, Key(e) + ".json"); var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            PluginGit.DemandPlain(file);
            try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, file, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            e.StorageError = null; // Only this entry recovered; do not clear another context's failure.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        {
            e.StorageError = "Не удалось сохранить снимок: " + error.Message;
            throw;
        }
    }
    protected abstract Task<JsonObject> ReadAsync(IServiceProvider services, Guid project, string repository, string directory, string part, CancellationToken token);
    // Owner-local multi-step reads can persist one bounded result per turn. Using now,
    // not MinValue, keeps other already-due contexts ahead of this continuation.
    protected virtual bool ContinueReading(string part, JsonObject snapshot) => false;
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(Parts.Select(part => RunPartAsync(part, stoppingToken)));
    private async Task RunPartAsync(string part, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            Entry? entry;
            string expectedRepository;
            var readNext = false;
            lock (sync)
            {
                foreach (var restored in entries.Values.Where(e => e.Part == part && e.Restored)) ScheduleRestored(restored);
                entry = entries.Values.Where(e => e.Part == part && !e.Reading && e.Due <= DateTimeOffset.UtcNow).OrderBy(e => e.Due).FirstOrDefault();
                expectedRepository = entry?.Repository ?? "";
                if (entry is not null) { entry.Reading = true; entry.ReadingCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken); }
            }
            if (entry is null) { await wake.WaitAsync(TimeSpan.FromSeconds(1), stoppingToken); continue; }
            try
            {
                await using var scope = scopes.CreateAsyncScope(); var services = scope.ServiceProvider;
                var availability = services.GetRequiredService<IPluginProjectAvailability>();
                if (!await availability.EnabledAsync(owner, entry.Project, stoppingToken)) throw new InvalidOperationException("Плагин отключён для проекта; фон приостановлен. Включение — в настройках проекта.");
                var projects = services.GetRequiredService<IPluginProjectContext>(); var repository = await projects.RepositoryAsync(entry.Project, stoppingToken);
                if (!PluginGit.Same(repository, expectedRepository)) throw new InvalidOperationException("Путь проекта изменился. Откройте представление для проверки нового адреса.");
                var deadline = entry.ReadingCancellation!; deadline.CancelAfter(TimeSpan.FromSeconds(100));
                var snapshot = await ReadAsync(services, entry.Project, repository, entry.Directory, entry.Part, deadline.Token);
                if (!await availability.EnabledAsync(owner, entry.Project, stoppingToken) || !PluginGit.Same(repository, await projects.RepositoryAsync(entry.Project, stoppingToken))) throw new InvalidOperationException("Доступность или адрес изменились во время чтения; новый снимок не опубликован.");
                lock (sync)
                {
                    if (entries.GetValueOrDefault(Key(entry)) != entry || !PluginGit.Same(entry.Repository, expectedRepository) || deadline.IsCancellationRequested) continue;
                    var old = entry.Snapshot; var oldTime = entry.UpdatedAt;
                    entry.Snapshot = snapshot; entry.UpdatedAt = DateTimeOffset.UtcNow; entry.Error = null;
                    try { Save(entry); } catch { entry.Snapshot = old; entry.UpdatedAt = oldTime; throw; }
                    readNext = ContinueReading(entry.Part, snapshot);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                lock (sync)
                {
                    if (entries.GetValueOrDefault(Key(entry)) == entry && PluginGit.Same(entry.Repository, expectedRepository))
                    {
                        entry.Error = error is OperationCanceledException ? "Фоновое чтение не завершилось вовремя. Повторите обновление." : error.Message;
                        try { Save(entry); } catch { /* Save retains the exact failure on this entry, not a sticky owner-wide flag. */ }
                    }
                }
            }
            finally { lock (sync) { entry.ReadingCancellation?.Dispose(); entry.ReadingCancellation = null; entry.Reading = false; entry.Due = entry.RefreshAgain ? default : readNext ? DateTimeOffset.UtcNow : DateTimeOffset.UtcNow + IntervalFor(entry.Part); entry.RefreshAgain = false; } }
        }
    }
    public override void Dispose() { base.Dispose(); wake.Dispose(); }
}
