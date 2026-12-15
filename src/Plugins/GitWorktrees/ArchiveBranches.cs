using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

// Full portable history only when branch deletion was explicitly selected. One
// existing worker owns this bounded native process/stream; no new API hash lane.
internal static class ArchiveBranches
{
    internal const long Limit = 20L * 1024 * 1024 * 1024;
    private static string Header(ArchiveBranchHistory history) => $"# v2 git bundle\n{history.Head} refs/heads/{history.Branch}\n\n";
    internal static async Task<ArchiveBranchHistory> Export(QueuedRemoval job, ZipArchive zip, long budget, CancellationToken token)
    {
        if (job.Request.ExpectedBranch is not { } branch || job.Request.ExpectedHead is not { } head) throw new IOException("Для сохранения истории нужна именованная локальная ветка.");
        var start = new ProcessStartInfo("git") { WorkingDirectory = job.Repository, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var argument in new[] { "--no-pager", "-c", "core.hooksPath=/dev/null", "-c", "gc.auto=0", "-c", "maintenance.auto=false", "-c", "pack.threads=1", "-c", "pack.windowMemory=64m",
            "bundle", "create", "--version=2", "-", "refs/heads/" + branch }) start.ArgumentList.Add(argument);
        start.Environment["LC_ALL"] = "C"; start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment.Remove("GIT_INDEX_FILE"); start.Environment.Remove("GIT_COMMON_DIR"); start.Environment.Remove("GIT_DIR");
        using var process = Process.Start(start) ?? throw new IOException("Git bundle не запущен."); process.StandardInput.Close();
        var error = ReadError(process.StandardError, token);
        try
        {
            await using var target = zip.CreateEntry("git-history.bundle", CompressionLevel.NoCompression).Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); using var header = new MemoryStream();
            var buffer = new byte[65536]; long length = 0; int size; var headerEnd = -1;
            while ((size = await process.StandardOutput.BaseStream.ReadAsync(buffer, token)) > 0)
            {
                if (size > budget - length) throw new IOException("История ветки превысила оставшийся лимит ZIP20ГиБ.");
                if (headerEnd < 0)
                {
                    if (header.Length >= 65536) throw new IOException("Заголовок Git bundle слишком велик.");
                    header.Write(buffer, 0, Math.Min(size, 65536 - (int)header.Length));
                    headerEnd = header.GetBuffer().AsSpan(0, (int)header.Length).IndexOf("\n\n"u8);
                }
                hash.AppendData(buffer.AsSpan(0, size)); await target.WriteAsync(buffer.AsMemory(0, size), token); length += size;
            }
            await process.WaitForExitAsync(token); var stderr = await error;
            if (process.ExitCode != 0) throw new IOException("Git bundle не создан: " + stderr);
            var history = new ArchiveBranchHistory(Convert.ToHexString(hash.GetHashAndReset()), length, head, branch);
            if (headerEnd < 0 || Encoding.UTF8.GetString(header.GetBuffer(), 0, headerEnd + 2) != Header(history)) throw new IOException("Git bundle не подтверждает исходный HEAD и полную историю без prerequisites.");
            return history;
        }
        finally
        {
            if (!process.HasExited) { try { process.Kill(true); } catch (InvalidOperationException) { } }
            await process.WaitForExitAsync(CancellationToken.None);
            try { await error; } catch (Exception failure) when (failure is OperationCanceledException or IOException or ObjectDisposedException) { }
        }
    }
    private static async Task<string> ReadError(StreamReader reader, CancellationToken token)
    {
        var text = new StringBuilder(); var buffer = new char[4096]; int size; var truncated = false;
        while ((size = await reader.ReadAsync(buffer, token)) > 0)
        { var keep = Math.Min(size, 65536 - text.Length); text.Append(buffer, 0, keep); truncated |= keep < size; }
        return text + (truncated ? " [диагностика сокращена]" : "");
    }
    internal static async Task<bool> Verify(ZipArchive zip, ArchiveBranchHistory history, CancellationToken token)
    {
        var entry = zip.GetEntry("git-history.bundle");
        if (entry is null || history.Length <= 0 || history.Length > Limit || entry.Length != history.Length || history.Hash.Length != 64 || !history.Hash.All(char.IsAsciiHexDigit)) return false;
        await using (var stream = entry.Open()) if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token)) != history.Hash) return false;
        var expected = Encoding.UTF8.GetBytes(Header(history)); if (expected.Length > 65536) return false;
        await using var input = entry.Open(); var actual = new byte[expected.Length];
        try { await input.ReadExactlyAsync(actual, token); } catch (EndOfStreamException) { return false; }
        return actual.AsSpan().SequenceEqual(expected);
    }
    internal static async Task<bool> BranchExists(string root, string branch, CancellationToken token)
    {
        var result = await PluginGit.Run(root, ["show-ref", "--verify", "--quiet", "refs/heads/" + branch], token);
        if (result.Code is not (0 or 1)) throw new IOException("Не удалось проверить локальную ветку: " + result.Error); return result.Code == 0;
    }
    internal static async Task<bool> HasBranchConfig(string root, string branch, CancellationToken token)
    {
        var result = await PluginGit.Run(root, ["config", "--local", "--get-regexp", "^branch\\." + Regex.Escape(branch) + "\\.[^.]+$"], token);
        if (result.Code is not (0 or 1)) throw new IOException("Не удалось проверить настройки ветки: " + result.Error); return result.Code == 0;
    }
}
