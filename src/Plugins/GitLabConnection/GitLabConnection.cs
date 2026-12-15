using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveConnectionRequest(string ServerUrl, string? Token, string ExpectedRevision, bool? AllowWrites = null, bool? AllowDeleteOwnNotes = null, bool? AllowResolveDiscussions = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DisconnectConnectionRequest(string ExpectedRevision);
public sealed record ConnectionView(string? ServerUrl, bool Configured, bool Authenticated, bool ReadOnly,
    string Source, string Revision, DateTimeOffset? VerifiedAt, string? Error, bool CanSave)
{
    public bool AllowDeleteOwnNotes { get; init; }
    public bool AllowResolveDiscussions { get; init; }
}

/// <summary>Project-owned settings; secrets never enter views, snapshots or agent contexts.</summary>
public sealed class GitLabConnection(IConfiguration configuration) : IDisposable
{
    private readonly object protectionGate = new();
    private IDataProtectionProvider? protection;
    // Environment/configuration fallback is a startup snapshot, changed only by
    // restarting the process. It cannot mix a reloaded token with an old request.
    private readonly GitLabAccess environment = new(GitLabAccess.NormalizeServer(configuration["GitLabComments:ServerUrl"]),
        configuration["GitLabComments:Token"], "environment", "Environment", allowWrites: bool.TryParse(configuration["GitLabComments:AllowWrites"], out var enabled) && enabled,
        allowDeleteOwnNotes: bool.TryParse(configuration["GitLabComments:AllowDeleteOwnNotes"], out var deleting) && deleting,
        allowResolveDiscussions: bool.TryParse(configuration["GitLabComments:AllowResolveDiscussions"], out var resolving) && resolving);
    internal sealed record Saved(string? ServerUrl, string? ProtectedToken, string Revision, DateTimeOffset? VerifiedAt, bool AllowWrites = false, bool AllowDeleteOwnNotes = false, bool AllowResolveDiscussions = false);
    private static readonly JsonSerializerOptions Json = ConnectionJson.Default.Options;
    public GitLabAccess Capture(Guid? projectId)
    {
        var saved = projectId is { } id ? Read(id) : null;
        if (saved is null) return environment;
        var server = GitLabAccess.NormalizeServer(saved.ServerUrl);
        var secret = saved.ProtectedToken is null ? null : Unprotect(projectId!.Value, server!, saved.ProtectedToken);
        return new(server, secret, saved.Revision, server is null ? "Disconnected" : "Project", saved.VerifiedAt, saved.AllowWrites, saved.AllowDeleteOwnNotes, saved.AllowResolveDiscussions);
    }
    public ConnectionView View(Guid? projectId)
    {
        try
        {
            var access = Capture(projectId);
            return new(access.Server?.AbsoluteUri, access.Server is not null, !string.IsNullOrWhiteSpace(access.Token), !access.AllowWrites,
                access.Source, access.Revision, access.VerifiedAt, null, OperatingSystem.IsWindows()) { AllowDeleteOwnNotes = access.AllowDeleteOwnNotes, AllowResolveDiscussions = access.AllowResolveDiscussions };
        }
        catch (InvalidOperationException error)
        {
            var saved = projectId is { } id ? Read(id) : null;
            return new(saved?.ServerUrl, false, false, true, "Project", saved?.Revision ?? "environment", saved?.VerifiedAt,
                error.Message, OperatingSystem.IsWindows());
        }
    }
    public void DemandRevision(Guid projectId, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected) || (Read(projectId)?.Revision ?? "environment") != expected)
            throw new InvalidOperationException("Подключение GitLab изменилось. Перечитайте настройку; прежний результат не применён.");
    }
    public async Task<ConnectionView> SaveAsync(Guid projectId, SaveConnectionRequest request,
        Func<GitLabAccess, CancellationToken, Task> verify, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Безопасное сохранение токена через DPAPI доступно только в Windows. Используйте конфигурацию процесса.");
        var server = GitLabAccess.NormalizeServer(request.ServerUrl) ?? throw new ArgumentException("Укажите сервер GitLab.");
        if (request.Token is not null && (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 4096 || request.Token.Any(char.IsWhiteSpace) || request.Token.Any(char.IsControl)))
            throw new ArgumentException("Введите непустой токен GitLab без пробелов и управляющих символов.");
        using var lease = Lease(projectId);
        DemandRevision(projectId, request.ExpectedRevision);
        var secret = request.Token;
        if (secret is null)
        {
            var previous = Capture(projectId);
            if (previous.Server != server) throw new ArgumentException("Для другого сервера введите новый токен. Прежний токен туда не отправляется.");
            secret = previous.Token;
        }
        if (string.IsNullOrWhiteSpace(secret)) throw new ArgumentException("Введите личный токен GitLab: read_api для чтения, api для ответов.");
        await verify(new(server, secret, request.ExpectedRevision, "Project"), token);
        var protectedToken = Protect(projectId, server, secret);
        await Write(projectId, new(server.AbsoluteUri, protectedToken, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow,
            request.AllowWrites ?? (Capture(projectId).Server == server && Capture(projectId).AllowWrites),
            request.AllowDeleteOwnNotes ?? (Capture(projectId).Server == server && Capture(projectId).AllowDeleteOwnNotes),
            request.AllowResolveDiscussions ?? (Capture(projectId).Server == server && Capture(projectId).AllowResolveDiscussions)), token);
        return View(projectId);
    }
    public async Task<ConnectionView> DisconnectAsync(Guid projectId, string expectedRevision, CancellationToken token)
    {
        using var lease = Lease(projectId); DemandRevision(projectId, expectedRevision);
        // Persist a tombstone, never silently reactivate environment credentials.
        await Write(projectId, new(null, null, Guid.NewGuid().ToString("N"), null), token);
        return View(projectId);
    }
    internal string Folder { get; } = Path.Combine(SnapshotFiles.ResolveRoot(configuration), "connections");
    private string FileFor(Guid id) => Path.Combine(Folder, id.ToString("N") + ".json");
    private Saved? Read(Guid id)
    {
        var file = FileFor(id); PluginGit.DemandPlain(file);
        try
        {
            var value = JsonSerializer.Deserialize<Saved>(SnapshotFiles.ReadSnapshot(file, 32768, "Файл подключения GitLab больше допустимого. Настройка не используется."), Json);
            if (value is null || !Guid.TryParseExact(value.Revision, "N", out _) || (value.ServerUrl is null) != (value.ProtectedToken is null)) throw new JsonException();
            return value;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (JsonException) { throw new IOException("Настройка GitLab повреждена; fallback и перезапись запрещены."); }
    }
    private FileStream Lease(Guid id)
    {
        PluginGit.DemandPlain(Folder); Directory.CreateDirectory(Folder);
        var file = FileFor(id) + ".lock"; PluginGit.DemandPlain(file);
        try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Настройка GitLab уже сохраняется. Дождитесь завершения и перечитайте её."); }
    }
    private async Task Write(Guid id, Saved saved, CancellationToken token)
    {
        var file = FileFor(id); PluginGit.DemandPlain(file); var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(saved, Json), token); stream.Flush(true); }
            SnapshotFiles.PublishSnapshot(temporary, file);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private IDataProtector Protector(Guid id, Uri server)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Сохранённый токен требует Windows DPAPI исходного пользователя.");
        var keys = Path.Combine(Folder, "keys"); PluginGit.DemandPlain(keys); Directory.CreateDirectory(keys);
        foreach (var file in Directory.EnumerateFiles(keys)) PluginGit.DemandPlain(file);
        lock (protectionGate)
        {
            protection ??= DataProtectionProvider.Create(new DirectoryInfo(keys), builder =>
            {
                if (!OperatingSystem.IsWindows()) throw new IOException("Windows DPAPI недоступен.");
                builder.SetApplicationName("TodoGraph.GitLabComments").ProtectKeysWithDpapi();
            });
            return protection.CreateProtector("GitLabComments.ProjectToken.v1", id.ToString("N"), server.AbsoluteUri);
        }
    }
    private string Protect(Guid id, Uri server, string token)
    {
        try { return Protector(id, server).Protect(token); }
        catch (CryptographicException) { throw new InvalidOperationException("Не удалось защитить токен. Настройка не сохранена."); }
    }
    private string Unprotect(Guid id, Uri server, string value)
    {
        try { return Protector(id, server).Unprotect(value); }
        catch (CryptographicException) { throw new InvalidOperationException("Не удалось прочитать сохранённый токен. Введите его заново под текущей учётной записью Windows."); }
    }
    public void Dispose() { lock (protectionGate) { (protection as IDisposable)?.Dispose(); protection = null; } }
}


public sealed class GitLabAccess(Uri? server, string? token, string revision, string source, DateTimeOffset? verifiedAt = null, bool allowWrites = false, bool allowDeleteOwnNotes = false, bool allowResolveDiscussions = false) : GitLabAddress(server)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Token { get; } = token;
    public string Revision { get; } = revision;
    public string Source { get; } = source;
    public DateTimeOffset? VerifiedAt { get; } = verifiedAt;
    public bool AllowWrites { get; } = allowWrites;
    public bool AllowDeleteOwnNotes { get; } = allowDeleteOwnNotes;
    public bool AllowResolveDiscussions { get; } = allowResolveDiscussions;
    public override string ToString() => $"GitLab access ({Source}, {Revision})";
}
