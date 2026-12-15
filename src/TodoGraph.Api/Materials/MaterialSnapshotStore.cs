using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Compression;

namespace TodoGraph.Api.Materials;

/// <summary>Persistent queue and immutable snapshot files, outside build/publish outputs.</summary>
public sealed class MaterialSnapshotStore(string root)
{
    private readonly SemaphoreSlim gate = new(1);
    public string Root { get; } = Path.GetFullPath(root);
    public async Task<IDisposable> LockCleanupAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        return new GateLease(gate);
    }
    private sealed class GateLease(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }
    public string DirectoryFor(Guid project, Guid task, Guid id) => Path.Combine(Root, project.ToString("N"), task.ToString("N"), id.ToString("N"));
    public async Task<MaterialsSettings> SettingsAsync(CancellationToken ct) =>
        File.Exists(Path.Combine(Root, "settings.json"))
            ? JsonSerializer.Deserialize<MaterialsSettings>(await File.ReadAllTextAsync(Path.Combine(Root, "settings.json"), ct), MaterialsJson.Options)!
            : new(7);
    public async Task<MaterialSnapshot> QueueAsync(TaskMaterialsDocument document, string profile, bool automatic, CancellationToken ct)
    {
        if (profile is not ("index" or "analysis" or "forensic")) throw new ArgumentException("Профиль: index, analysis или forensic.");
        await gate.WaitAsync(ct);
        try
        {
            if (automatic)
            {
                var existing = (await ListAsync(document.ProjectId, document.TaskId, ct)).LastOrDefault(s => s.Automatic &&
                    s.RunId == document.CurrentRunId && s.Status is "queued" or "collecting" or "complete");
                if (existing is not null && (existing.Status != "complete" || await VerifyAsync(existing, ct))) return existing;
                var recentFailure = (await ListAsync(document.ProjectId, document.TaskId, ct)).LastOrDefault(s => s.Automatic &&
                    s.RunId == document.CurrentRunId && s.Status is "partial" or "failed");
                if (recentFailure?.CompletedAt > DateTimeOffset.UtcNow.AddMinutes(-15)) return recentFailure;
            }
            var value = new MaterialSnapshot(Guid.NewGuid(), document.ProjectId, document.TaskId, document.CurrentRunId,
                profile, "queued", DateTimeOffset.UtcNow, null, automatic, [], []);
            await SaveAsync(value, ct);
            return value;
        }
        finally { gate.Release(); }
    }
    public Task SaveAsync(MaterialSnapshot value, CancellationToken ct) => AtomicAsync(
        Path.Combine(DirectoryFor(value.ProjectId, value.TaskId, value.Id), "manifest.json"),
        JsonSerializer.SerializeToUtf8Bytes(value, MaterialsJson.Options), ct);

    public async Task<MaterialSnapshot?> GetAsync(Guid project, Guid task, Guid id, CancellationToken ct)
    {
        var path = Path.Combine(DirectoryFor(project, task, id), "manifest.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<MaterialSnapshot>(await File.ReadAllTextAsync(path, ct), MaterialsJson.Options) : null;
    }
    public async Task<IReadOnlyList<MaterialSnapshot>> ListAsync(Guid project, Guid task, CancellationToken ct)
    {
        var directory = Path.Combine(Root, project.ToString("N"), task.ToString("N"));
        if (!Directory.Exists(directory)) return [];
        var result = new List<MaterialSnapshot>();
        foreach (var child in Directory.EnumerateDirectories(directory))
            if (Guid.TryParseExact(Path.GetFileName(child), "N", out var id) && await GetAsync(project, task, id, ct) is { } value) result.Add(value);
        return result.OrderBy(v => v.CreatedAt).ToArray();
    }
    public async Task<IReadOnlyList<MaterialSnapshot>> PendingAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Root)) return [];
        var result = new List<MaterialSnapshot>();
        foreach (var project in Directory.EnumerateDirectories(Root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(project), "N", out var p)) continue;
            foreach (var task in Directory.EnumerateDirectories(project))
                if (Guid.TryParseExact(Path.GetFileName(task), "N", out var t))
                    result.AddRange((await ListAsync(p, t, ct)).Where(v => v.Status is "queued" or "collecting"));
        }
        return result.OrderBy(v => v.CreatedAt).ToArray();
    }
    public async Task<MaterialFile> WriteAsync(MaterialSnapshot snapshot, string relative, byte[] bytes, CancellationToken ct)
    {
        // Internal callers supply constant/generated relative names, never user paths or artifact filenames.
        var file = Path.Combine(DirectoryFor(snapshot.ProjectId, snapshot.TaskId, snapshot.Id), relative.Replace('/', Path.DirectorySeparatorChar));
        await AtomicAsync(file, bytes, ct);
        return new(relative, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)));
    }
    public Task<MaterialFile> WriteJsonAsync(MaterialSnapshot snapshot, string relative, JsonNode value, CancellationToken ct) =>
        WriteAsync(snapshot, relative, JsonSerializer.SerializeToUtf8Bytes(MaterialsRedaction.Sanitize(value), MaterialsJson.Options), ct);

    public async Task<byte[]?> ReadFileAsync(MaterialSnapshot snapshot, string name, CancellationToken ct)
    {
        var entry = snapshot.Files.SingleOrDefault(f => f.Path == name);
        if (entry is null) return null;
        var path = Path.Combine(DirectoryFor(snapshot.ProjectId, snapshot.TaskId, snapshot.Id), name.Replace('/', Path.DirectorySeparatorChar));
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (bytes.LongLength != entry.Bytes || Convert.ToHexString(SHA256.HashData(bytes)) != entry.Sha256)
            throw new InvalidDataException("Snapshot integrity check failed.");
        return bytes;
    }
    public async Task<bool> VerifyAsync(MaterialSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.Status != "complete" || snapshot.Files.Count == 0) return false;
        try
        {
            foreach (var file in snapshot.Files) await ReadFileAsync(snapshot, file.Path, ct);
            await using var zip = await OpenDownloadAsync(snapshot, ct);
            return zip is not null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException) { return false; }
    }
    public async Task<MaterialSnapshot> BuildDownloadAsync(MaterialSnapshot snapshot, CancellationToken ct)
    {
        var path = Path.Combine(DirectoryFor(snapshot.ProjectId, snapshot.TaskId, snapshot.Id), "download.zip");
        var temporary = path + ".tmp";
        try
        {
            // ZIP finalization is synchronous even for some async entry streams. The background job
            // writes to a local file, never synchronously to Kestrel's response stream.
            await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using var zip = new ZipArchive(output, ZipArchiveMode.Create, true);
                await using (var entry = zip.CreateEntry("manifest.json").Open())
                    await JsonSerializer.SerializeAsync(entry, snapshot, MaterialsJson.Options, ct);
                foreach (var file in snapshot.Files)
                {
                    var bytes = await ReadFileAsync(snapshot, file.Path, ct) ?? throw new InvalidDataException();
                    await using var entry = zip.CreateEntry(file.Path, CompressionLevel.Fastest).Open();
                    await entry.WriteAsync(bytes, ct);
                }
            }
            File.Move(temporary, path, true);
            await using var input = File.OpenRead(path);
            return snapshot with { ArchiveBytes = input.Length, ArchiveSha256 = Convert.ToHexString(await SHA256.HashDataAsync(input, ct)) };
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public async Task<FileStream?> OpenDownloadAsync(MaterialSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.ArchiveSha256 is null) return null;
        var input = new FileStream(Path.Combine(DirectoryFor(snapshot.ProjectId, snapshot.TaskId, snapshot.Id), "download.zip"),
            FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (input.Length != snapshot.ArchiveBytes || Convert.ToHexString(await SHA256.HashDataAsync(input, ct)) != snapshot.ArchiveSha256)
                throw new InvalidDataException("ZIP integrity check failed.");
            input.Position = 0;
            return input;
        }
        catch { await input.DisposeAsync(); throw; }
    }
    public async Task<bool> DeleteAsync(Guid project, Guid task, Guid id, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var value = await GetAsync(project, task, id, ct);
            if (value is null) return false;
            if (value.Status is "queued" or "collecting") throw new InvalidOperationException("Сбор снимка ещё выполняется.");
            // Only the exact validated snapshot directory; explicit DELETE is required.
            Directory.Delete(DirectoryFor(project, task, id), true);
            return true;
        }
        finally { gate.Release(); }
    }
    private static async Task AtomicAsync(string file, byte[] bytes, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllBytesAsync(temporary, bytes, ct); File.Move(temporary, file, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
