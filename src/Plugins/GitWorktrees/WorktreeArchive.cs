using System.IO.Compression;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using TodoGraph.PluginSupport;
using System.Text.Json.Nodes;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record WorktreeArchive(Guid Id, string? Path, DateTimeOffset CreatedAt, DateTimeOffset KeepUntil, bool Complete, string SnapshotToken, IReadOnlyList<string> Warnings,
    ArchiveFileStamp? FileStamp = null, ArchiveCleanupProgress? Cleanup = null,
    IReadOnlyList<ArchiveCommand>? Commands = null, DateTimeOffset? RestoredAt = null, bool ContainsLinks = false,
    ArchiveBranchHistory? History = null, DateTimeOffset? BranchRestoredAt = null);
public sealed record ArchiveBranchHistory(string Hash, long Length, string Head, string Branch);
internal static class WorktreeArchives
{
    internal sealed record StagedPatch(string Hash, long Length);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = WorktreeJsonContext.Default };
    private static async Task<StagedPatch> ExportStaged(ZipArchive zip, QueuedRemoval job, UnavailableSnapshot snapshot, string temporary, CancellationToken token)
    {
        if (await PluginGit.HasOutput(job.Repository, ["--git-dir=" + snapshot.Admin, "ls-files", "--unmerged", "-z"], token)) throw new IOException("Индекс содержит неразрешённые конфликты; staged-версии не удалось сохранить полностью.");
        // The index alone is not a backup of staged bytes: unreachable staged
        // blobs may later be GC'd in the common object store. A full binary patch
        // against the preserved HEAD reconstructs the staged tree without filters.
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git.exe" : "git") { WorkingDirectory = job.Repository, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var value in new[] { "--no-pager", "--no-optional-locks", "-c", "core.fsmonitor=false", "-c", "gc.auto=0", "-c", "maintenance.auto=false", "--git-dir=" + snapshot.Admin, "--work-tree=" + snapshot.Directory,
            "diff", "--cached", "--binary", "--full-index", "--no-ext-diff", "--no-textconv", "--no-renames", "--no-color", "--no-relative", "--src-prefix=a/", "--dst-prefix=b/", job.Request.ExpectedHead!, "--" }) start.ArgumentList.Add(value);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; start.Environment["LC_ALL"] = "C";
        start.Environment.Remove("GIT_INDEX_FILE"); start.Environment.Remove("GIT_COMMON_DIR");
        using var process = Process.Start(start) ?? throw new IOException("Не удалось сохранить staged-версию."); process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync(token);
        try
        {
            await using var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous);
            var budget = 20L * 1024 * 1024 * 1024 - snapshot.Entries.Where(entry => entry.Hash is not null).Sum(entry => entry.Length);
            var buffer = new byte[65536]; int size;
            while ((size = await process.StandardOutput.BaseStream.ReadAsync(buffer, token)) > 0)
            {
                if (file.Length + size > budget) throw new IOException("Staged patch превысил оставшийся лимит архива 20 ГиБ.");
                await file.WriteAsync(buffer.AsMemory(0, size), token);
            }
            await process.WaitForExitAsync(token); var stderr = await error;
            if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(stderr)) throw new IOException("Staged-версия не сохранена: " + stderr.Trim());
            await file.FlushAsync(token); file.Position = 0;
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(file, token)); file.Position = 0;
            await using var output = zip.CreateEntry("git-staged.patch", CompressionLevel.Fastest).Open(); await file.CopyToAsync(output, token);
            return new(digest, file.Length);
        }
        finally
        {
            if (!process.HasExited) { try { process.Kill(true); } catch (InvalidOperationException) { } }
            await process.WaitForExitAsync(CancellationToken.None);
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    internal static async Task<WorktreeArchive> Create(RemovalQueueStore store, QueuedRemoval job, UnavailableSnapshot snapshot, int days, CancellationToken token, bool saveHistory = false)
    {
        var id = Guid.NewGuid(); var created = DateTimeOffset.UtcNow; var warnings = snapshot.Warnings.ToList();
        var directory = System.IO.Path.Combine(store.DataDirectory, "archives", job.ProjectId.ToString("N"));
        var path = System.IO.Path.Combine(directory, id.ToString("N") + ".zip"); var temporary = path + ".tmp"; StagedPatch? stagedPatch = null; ArchiveBranchHistory? history = null;
        try
        {
            UnavailableWorktree.Plain(directory); Directory.CreateDirectory(directory); UnavailableWorktree.Plain(directory);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    try { stagedPatch = await ExportStaged(zip, job, snapshot, temporary + ".staged", token); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Add("Не удалось сохранить staged-версию: " + error.Message); }
                    if (saveHistory)
                    {
                        try { history = await ArchiveBranches.Export(job, zip, 20L * 1024 * 1024 * 1024 - snapshot.Entries.Where(entry => entry.Hash is not null).Sum(entry => entry.Length) - (stagedPatch?.Length ?? 0), token); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { Add("Не удалось сохранить историю ветки: " + error.Message); }
                    }
                    foreach (var file in snapshot.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        if (file.Link || !file.Directory && file.Hash is null) continue;
                        var entry = zip.CreateEntry(file.Name + (file.Directory ? "/" : ""), CompressionLevel.Fastest);
                        if (file.Directory) continue;
                        try
                        {
                            await using var input = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                            await using var output = entry.Open(); using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                            var buffer = new byte[65536]; int size;
                            while ((size = await input.ReadAsync(buffer, token)) > 0) { hash.AppendData(buffer.AsSpan(0, size)); await output.WriteAsync(buffer.AsMemory(0, size), token); }
                            if (Convert.ToHexString(hash.GetHashAndReset()) != file.Hash) Add(file.Name + ": файл изменился при архивации.");
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Add(file.Name + ": " + error.Message); }
                    }
                    await using var manifest = zip.CreateEntry("manifest.json", CompressionLevel.Fastest).Open();
                    await JsonSerializer.SerializeAsync(manifest, new JsonObject { ["projectId"] = job.ProjectId, ["directory"] = job.Request.Directory, ["expectedHead"] = job.Request.ExpectedHead,
                        ["expectedBranch"] = job.Request.ExpectedBranch, ["createdAt"] = created, ["keepUntil"] = created.AddDays(days), ["token"] = snapshot.Token,
                        ["entries"] = WorktreeJson.Node(snapshot.Entries), ["stagedPatch"] = WorktreeJson.Node(stagedPatch), ["warnings"] = WorktreeJson.Node(warnings), ["gitHistory"] = WorktreeJson.Node(history) }, Json, token);
                }
                await stream.FlushAsync(token); stream.Flush(true);
            }
            File.Move(temporary, path);
            // Verify the bytes read back from the finished ZIP, not just the successful copy call.
            using var verified = ZipFile.OpenRead(path);
            foreach (var file in snapshot.Entries.Where(entry => !entry.Directory && !entry.Link && entry.Hash is not null))
            {
                var entry = verified.GetEntry(file.Name);
                if (entry is null) { Add(file.Name + ": отсутствует в ZIP."); continue; }
                await using var input = entry.Open();
                if (Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != file.Hash) Add(file.Name + ": проверка содержимого ZIP не пройдена.");
            }
            if (stagedPatch is not null)
            {
                await using var input = verified.GetEntry("git-staged.patch")!.Open();
                if (Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != stagedPatch.Hash) Add("Staged patch не прошёл проверку ZIP.");
            }
            if (history is not null && !await ArchiveBranches.Verify(verified, history, token)) Add("История ветки не прошла проверку ZIP.");
            return new(id, path, created, created.AddDays(days), warnings.Count == 0, snapshot.Token, warnings, await ArchiveFileStamp.Read(path, token), ContainsLinks: snapshot.Entries.Any(entry => entry.Link), History: history);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Add("Архив не удалось полностью создать/проверить: " + error.Message);
            ArchiveFileStamp? stamp = null;
            try { if (File.Exists(path)) stamp = await ArchiveFileStamp.Read(path, token); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException) { Add("Не сохранён отпечаток ZIP для автоочистки: " + failure.Message); }
            return new(id, File.Exists(path) ? path : null, created, created.AddDays(days), false, snapshot.Token, warnings, stamp, ContainsLinks: snapshot.Entries.Any(entry => entry.Link), History: history);
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        void Add(string message) { if (warnings.Count < 100) warnings.Add(message.Length <= 2000 ? message : message[..2000] + "…"); }
    }
    internal static async Task<bool> Verify(WorktreeArchive archive, UnavailableSnapshot snapshot, CancellationToken token)
    {
        if (archive.Path is null) return false;
        try
        {
            UnavailableWorktree.Plain(archive.Path); using var zip = ZipFile.OpenRead(archive.Path);
            var manifestEntry = zip.GetEntry("manifest.json"); if (manifestEntry is null) return false;
            await using (var input = manifestEntry.Open())
            {
                using var manifest = await JsonDocument.ParseAsync(input, cancellationToken: token);
                if (manifest.RootElement.GetProperty("token").GetString() != archive.SnapshotToken || !manifest.RootElement.TryGetProperty("stagedPatch", out var saved) || saved.ValueKind != JsonValueKind.Object) return false;
                var entries = manifest.RootElement.GetProperty("entries").Deserialize<ArchivedEntry[]>(Json);
                if (entries is null || !entries.SequenceEqual(snapshot.Entries) || entries.Any(entry => entry.Link && string.IsNullOrWhiteSpace(entry.LinkTarget)) ||
                    archive.ContainsLinks != entries.Any(entry => entry.Link)) return false;
                if (archive.History is not null && (!manifest.RootElement.TryGetProperty("gitHistory", out var savedHistory) ||
                    savedHistory.Deserialize<ArchiveBranchHistory>(Json) != archive.History || !await ArchiveBranches.Verify(zip, archive.History, token))) return false;
                var staged = saved.Deserialize<StagedPatch>(Json); var entry = zip.GetEntry("git-staged.patch");
                if (staged is null || entry is null || entry.Length != staged.Length) return false;
                await using var bytes = entry.Open(); if (Convert.ToHexString(await SHA256.HashDataAsync(bytes, token)) != staged.Hash) return false;
            }
            foreach (var file in snapshot.Entries.Where(entry => !entry.Directory && !entry.Link && entry.Hash is not null))
            {
                var entry = zip.GetEntry(file.Name); if (entry is null) return false;
                await using var input = entry.Open(); if (Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != file.Hash) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
    }
}
