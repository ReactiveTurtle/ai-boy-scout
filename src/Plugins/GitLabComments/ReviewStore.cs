using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

/// <summary>Plugin-owned immutable editions and version-bound human marks, outside TodoGraph's schema.</summary>
public sealed class ReviewStore(IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json = CommentsJson.Options;
    internal string Root { get; } = SnapshotFiles.ResolveRoot(configuration);
    public IReadOnlyList<Subscription> All()
    {
        PluginGit.DemandPlain(Root);
        if (!Directory.Exists(Root)) return [];
        string[] files = [];
        WithSnapshotLock(Path.Combine(Root, ".index"), () => files = Directory.GetFiles(Root, "*.json"));
        if (files.Length > 1000) throw new InvalidOperationException("Больше 1000 подключений GitLab; список не обрезан.");
        return files.Select(file => ReadFile(file)).ToArray();
    }
    public Subscription Read(Guid projectId, Guid id)
    {
        var value = ReadFile(FileFor(id));
        return value.ProjectId == projectId ? value : throw new KeyNotFoundException();
    }
    public async Task<Subscription> AddAsync(Guid projectId, string url, ReviewSnapshot snapshot, CancellationToken token)
    {
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(projectId.ToString("N") + "\0" + url)).AsSpan(0, 16));
        using var lease = Lease(id);
        if (File.Exists(FileFor(id)))
        {
            var existing = Read(projectId, id);
            if (existing.Url != url) throw new InvalidOperationException("Конфликт адреса подключения.");
            return existing;
        }
        if (All().Count >= 1000) throw new InvalidOperationException("Достигнут лимит подключений GitLab.");
        var value = new Subscription(id, projectId, url, true, snapshot.CapturedAt, snapshot.CapturedAt, null, [snapshot], []);
        await Write(value, token); return value;
    }
    public async Task<Subscription> ChangeAsync(Guid projectId, Guid id, Func<Subscription, Subscription> change, CancellationToken token)
    {
        using var lease = await ChangeLease(id, token);
        var value = change(Read(projectId, id)); await Write(value, token); return value;
    }
    private async Task<FileStream> ChangeLease(Guid id, CancellationToken token)
    {
        PluginGit.DemandPlain(Root); Directory.CreateDirectory(Root); var file = FileFor(id) + ".lock"; PluginGit.DemandPlain(file);
        var started = DateTimeOffset.UtcNow;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 && DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(10))
            { await Task.Delay(20, token); }
        }
    }
    public Subscription Merge(Subscription value, ReviewSnapshot snapshot)
    {
        if (value.Url != snapshot.Url) throw new InvalidOperationException("Снимок другого MR.");
        if (value.SynchronizedAt is { } synchronized && snapshot.CapturedAt < synchronized) return value;
        var latest = value.History.LastOrDefault();
        var changed = latest is null || JsonSerializer.Serialize(latest with { CapturedAt = default }, Json) !=
            JsonSerializer.Serialize(snapshot with { CapturedAt = default }, Json);
        if (changed && value.History.Count >= 1000) throw new InvalidOperationException("Достигнут лимит 1000 редакций MR; история сохранена, требуется архивация.");
        return value with { AttemptedAt = snapshot.CapturedAt, SynchronizedAt = snapshot.CapturedAt, Error = null,
            History = changed ? [.. value.History, snapshot] : value.History };
    }
    public Subscription Mark(Subscription value, MarkRequest request)
    {
        if (!DiscussionStatuses.Valid(request.State)) throw new ArgumentException("Неизвестная локальная отметка.");
        var old = value.Marks.GetValueOrDefault(request.DiscussionId);
        if (request.RequestId is { } requestId && old?.Revision == requestId.ToString("N"))
            return old.State == request.State && old.Version == request.ExpectedVersion ? value : throw new InvalidOperationException("RequestId связан с другой локальной отметкой.");
        if (request.ExpectedMarkRevision is not null && request.ExpectedMarkRevision != DiscussionStatuses.Revision(old))
            throw new InvalidOperationException("Локальная отметка изменилась. Перечитайте карточку перед закрытием; новая отметка не перезаписана.");
        if (value.Error is not null || value.SynchronizedAt is null || DateTimeOffset.UtcNow - value.SynchronizedAt > TimeSpan.FromMinutes(5))
            throw new InvalidOperationException("Сначала успешно обновите обсуждения; прежние данные могут быть устаревшими.");
        var discussion = value.History.LastOrDefault()?.Discussions.SingleOrDefault(item => item.Id == request.DiscussionId)
            ?? throw new KeyNotFoundException();
        if (discussion.Version != request.ExpectedVersion) throw new InvalidOperationException("Обсуждение изменилось. Перечитайте новую редакцию перед отметкой.");
        var binding = ReviewIdentity.Binding(value.History.Last());
        if (request.ExpectedBinding is not null && request.ExpectedBinding != binding) throw new InvalidOperationException("MR изменился. Перечитайте его перед локальной отметкой.");
        var marks = new Dictionary<string, LocalMark>(value.Marks, StringComparer.Ordinal)
            { [discussion.Id] = new(request.State, request.ExpectedVersion, DateTimeOffset.UtcNow, "Human", Binding: binding, Revision: (request.RequestId ?? Guid.NewGuid()).ToString("N")) };
        return value with { Marks = marks };
    }
    public static SubscriptionView View(Subscription value) => new(value.Id, value.ProjectId, value.Url, value.Enabled,
        value.AttemptedAt, value.SynchronizedAt, value.Error, value.History.LastOrDefault(), value.Marks.ToDictionary(p => p.Key, p => p.Value with { Revision = DiscussionStatuses.Revision(p.Value) }), value.History.Count,
        value.History.LastOrDefault() is { } snapshot ? ReviewIdentity.Binding(snapshot) : null,
        (value.Reviews ?? []).Select(job => ReviewIdentity.View(value, job)).ToArray()) { Replies = value.Replies ?? [], Deletions = value.Deletions ?? [], Resolutions = value.Resolutions ?? [],
            CodeRefresh = value.CodeRefresh ?? new Dictionary<string, CodeRefreshState>(),
            Batches = value.Batches ?? [],
            CodeContexts = (value.CodeContexts ?? new Dictionary<string, DiscussionCodeContext>()).ToDictionary(pair => pair.Key, pair => new CodeContextView(pair.Value, null, "Локальная актуальность снимка не подтверждена.")) };
    public FileStream ReviewLease(Guid subscriptionId, Guid requestId)
    {
        var directory = Path.Combine(Root, "review-leases"); PluginGit.DemandPlain(directory); Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, subscriptionId.ToString("N") + "." + requestId.ToString("N") + ".lock"); PluginGit.DemandPlain(file);
        return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    internal FileStream ReplyLease(Guid subscriptionId, Guid requestId)
    {
        var directory = Path.Combine(Root, "reply-leases"); PluginGit.DemandPlain(directory); Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, subscriptionId.ToString("N") + "." + requestId.ToString("N") + ".lock"); PluginGit.DemandPlain(file);
        try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Исходный ответ ещё отправляется. Дождитесь результата; новый ответ не создан."); }
    }
    internal FileStream DeleteLease(Guid subscriptionId, Guid requestId)
    {
        var directory = Path.Combine(Root, "delete-leases"); PluginGit.DemandPlain(directory); Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, subscriptionId.ToString("N") + "." + requestId.ToString("N") + ".lock"); PluginGit.DemandPlain(file);
        try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Исходное удаление ещё выполняется. Новый запрос не отправлен."); }
    }
    internal FileStream ResolutionLease(Guid subscriptionId, Guid requestId)
    {
        var directory = Path.Combine(Root, "resolution-leases"); PluginGit.DemandPlain(directory); Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, subscriptionId.ToString("N") + "." + requestId.ToString("N") + ".lock"); PluginGit.DemandPlain(file);
        try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Исходное действие с обсуждением ещё выполняется. Дождитесь результата; новый запрос не создан."); }
    }
    private string FileFor(Guid id) => Path.Combine(Root, id.ToString("N") + ".json");
    private Subscription ReadFile(string file)
    {
        PluginGit.DemandPlain(file);
        try { return JsonSerializer.Deserialize<Subscription>(ReadSnapshot(file, 64 * 1024 * 1024, "История MR больше 64 МиБ; неполные данные не используются."), Json) ?? throw new IOException("Пустая история GitLab."); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { throw new KeyNotFoundException(); }
        catch (JsonException) { throw new IOException("Повреждена история GitLab; данные не перезаписаны."); }
    }
    internal static string ReadSnapshot(string file, long maximum, string oversized) => SnapshotFiles.ReadSnapshot(file, maximum, oversized);
    internal static string SnapshotMutexName(string file) => SnapshotFiles.SnapshotMutexName(file);
    internal static void WithSnapshotLock(string file, Action action) => SnapshotFiles.WithSnapshotLock(file, action);
    internal static void PublishSnapshot(string temporary, string file) => SnapshotFiles.PublishSnapshot(temporary, file);
    private FileStream Lease(Guid id)
    {
        PluginGit.DemandPlain(Root); Directory.CreateDirectory(Root); var file = FileFor(id) + ".lock"; PluginGit.DemandPlain(file);
        try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Это обсуждение уже обновляется. Дождитесь завершения."); }
    }
    private async Task Write(Subscription value, CancellationToken token)
    {
        var file = FileFor(value.Id); PluginGit.DemandPlain(file);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > 64 * 1024 * 1024) throw new InvalidOperationException("История MR больше 64 МиБ; прежние данные сохранены.");
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await stream.WriteAsync(bytes, token); stream.Flush(true); }
            PublishSnapshot(temporary, file);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

