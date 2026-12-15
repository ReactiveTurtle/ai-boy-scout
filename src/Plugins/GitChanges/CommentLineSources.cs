using System.Text;
using System.Text.Json.Serialization;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitChangesPlugin;

// Display-only evidence. Nothing returned here admits an assignment or changes a saved anchor.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CommentLineSourceRequest(string Directory, string Comparison, string Path, string? OldPath, string Side, string? OriginalBaseBlob);
public sealed record CommentLineSourceResult(string State, string? Reason, string? OriginalBase, string? CurrentText, string? CurrentPath, DateTimeOffset ObservedAt);

public sealed class CommentLineSources(IPluginProjectContext projects, IGitWorktreeSummaryReader summaries, IGitWorktreeReader git, IGitParentDiffReader parentGit, IGitParentMetadataReader parentMetadata)
{
    private const int MaxBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public async Task<CommentLineSourceResult> ReadAsync(Guid projectId, CommentLineSourceRequest request, CancellationToken token)
    {
        if (request.Comparison is not ("Parent" or "Staged" or "Unstaged") || request.Side is not ("Old" or "New") ||
            !ValidPath(request.Path) || request.OldPath is not null && !ValidPath(request.OldPath) ||
            request.OriginalBaseBlob is { } blob && (blob.Length is < 4 or > 64 || !blob.All(Uri.IsHexDigit)))
            throw new ArgumentException("Укажите исходный blob, путь, сторону и сравнение замечания.");
        var callerToken = token;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(90)); token = deadline.Token;
        try
        {
            var before = await PluginGit.Observe(projects, summaries, projectId, request.Directory, token);
            var root = await projects.RepositoryAsync(projectId, token);
            var snapshot = request.Comparison == "Parent" ? await parentGit.ReadParentChangesAsync(root, before.Directory, token)
                : await git.ReadChangesAsync(root, before.Directory, request.Comparison, token);
            if (snapshot.State != "Ready") return Unknown("Текущее сравнение недоступно.");
            var candidates = snapshot.Files.Where(file => file.Path == request.Path || file.OldPath == request.Path ||
                request.OldPath is not null && file.OldPath == request.OldPath).ToArray();
            if (candidates.Length > 1) return Unknown("Переименование файла неоднозначно.");
            var file = candidates.SingleOrDefault();
            var path = request.Side == "New" ? file?.Path ?? request.Path : file?.OldPath ?? request.OldPath ?? request.Path;
            if (!ValidPath(path)) return Unknown("Текущий путь файла недоступен.");
            var originalBase = request.OriginalBaseBlob is null || request.OriginalBaseBlob.All(c => c == '0') ? "" : await Blob(before.Directory, request.OriginalBaseBlob, token);
            var tree = request.Side == "Old" && request.Comparison != "Unstaged" ? request.Comparison == "Parent" ? snapshot.BaseCommit : before.Head : null;
            var index = request.Comparison == "Staged" && request.Side == "New" || request.Comparison == "Unstaged" && request.Side == "Old";
            var working = request.Side == "New" && request.Comparison != "Staged";
            async Task<string?> Current()
            {
                if (working) return await Working(before.Directory, path, token);
                if (index) return await Index(before.Directory, path, token);
                if (tree is null) return null;
                var entry = await PluginGit.Run(before.Directory, ["ls-tree", "-z", tree, "--", path], token);
                if (entry.Code != 0) throw new IOException("Содержимое текущей базы не прочитано.");
                if (entry.Output.Length == 0) return null;
                var rows = entry.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (rows.Length != 1 || rows[0].Split('\t', 2) is not [var header, var name] || name != path || header.Split(' ') is not ["100644" or "100755", "blob", var hash])
                    throw new IOException("Текущая сторона не является обычным текстовым файлом.");
                return await Blob(before.Directory, hash, token);
            }
            var current = await Current();
            var after = await PluginGit.Observe(projects, summaries, projectId, before.Directory, token);
            if (before.Token != after.Token || current != await Current()) return Unknown("Файл или Git изменился во время проверки.");
            if (request.Comparison == "Parent")
            {
                // Revalidate history, not a second inventory/patch. Metadata uses the same
                // conservative parent detector; merge-base is checked separately (not in its DTO).
                var latest = await parentMetadata.ReadAsync(root, before.Directory, token);
                if (latest.State != "Ready" || latest.HeadCommit is null || latest.ParentTip is null ||
                    latest.HeadCommit != before.Head || latest.HeadCommit != snapshot.HeadCommit ||
                    latest.ParentRef != snapshot.BaseRef || latest.ParentTip != snapshot.ParentTip)
                    return Unknown("База сравнения изменилась во время проверки.");
                var merge = await PluginGit.Run(before.Directory, ["--no-replace-objects", "merge-base", "--all", latest.HeadCommit, latest.ParentTip], token);
                // Multiple/missing bases must not be accepted by picking the first output line.
                if (merge.Code != 0 || string.IsNullOrWhiteSpace(snapshot.BaseCommit) || merge.Output.TrimEnd('\r', '\n') != snapshot.BaseCommit)
                    return Unknown("База сравнения изменилась во время проверки.");
            }
            return new(current is null ? "Missing" : "Ready", current is null ? "Файл на этой стороне сравнения удалён." : null, originalBase, current, path, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested) { return Unknown("Проверка актуальности не завершилась вовремя."); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or DecoderFallbackException)
        { return Unknown("Не удалось подтвердить текст: исходный blob недоступен, файл нетекстовый, небезопасный или превышает лимит."); }
    }

    private static CommentLineSourceResult Unknown(string reason) => new("Unknown", reason, null, null, null, DateTimeOffset.UtcNow);
    private static bool ValidPath(string path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 32768 && !System.IO.Path.IsPathFullyQualified(path) &&
        !path.Contains('\\') && !path.Contains('\0') && !path.Split('/').Any(part => part is "" or "." or "..");
    private static string Text(string text)
    {
        if (Utf8.GetByteCount(text) > MaxBytes || text.Contains('\0') || text.Count(c => c == '\n') > 5000) throw new IOException("Текст превышает лимит или является бинарным.");
        return text;
    }
    private static async Task<string> Blob(string directory, string hash, CancellationToken token)
    {
        // Native patch index headers may contain abbreviations even with --no-abbrev.
        // Resolve exactly one repository object; ambiguity is never guessed away.
        var resolved = await PluginGit.Run(directory, ["rev-parse", "--disambiguate=" + hash], token);
        var ids = resolved.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (resolved.Code != 0 || ids.Length != 1 || ids[0].Length is not (40 or 64) || !ids[0].All(Uri.IsHexDigit)) throw new IOException("Исходный blob не найден однозначно.");
        hash = ids[0];
        var size = await PluginGit.Run(directory, ["cat-file", "-s", hash], token);
        if (size.Code != 0 || !long.TryParse(size.Output.Trim(), out var length) || length > MaxBytes) throw new IOException("Исходный blob недоступен или велик.");
        var blob = await PluginGit.Run(directory, ["cat-file", "blob", hash], token);
        if (blob.Code != 0) throw new IOException("Исходный blob недоступен.");
        return Text(blob.Output);
    }
    private static async Task<string?> Index(string directory, string path, CancellationToken token)
    {
        var entry = await PluginGit.Run(directory, ["ls-files", "--stage", "-z", "--", path], token);
        if (entry.Code != 0) throw new IOException("Индекс не прочитан.");
        if (entry.Output.Length == 0) return null;
        var rows = entry.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length != 1 || rows[0].Split('\t', 2) is not [var header, var name] || name != path || header.Split(' ') is not ["100644" or "100755", var hash, "0"])
            throw new IOException("Индекс содержит конфликт, ссылку или не обычный файл.");
        return await Blob(directory, hash, token);
    }
    private static async Task<string?> Working(string directory, string path, CancellationToken token)
    {
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, path));
        if (!full.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(directory) + System.IO.Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("Путь вне worktree.");
        PluginGit.DemandPlain(full);
        if (System.IO.Directory.Exists(full)) throw new IOException("Это не файл.");
        if (!File.Exists(full)) return null;
        if (new FileInfo(full).Length > MaxBytes) throw new IOException("Файл велик.");
        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[MaxBytes + 1]; var count = 0;
        while (count < bytes.Length)
        { var read = await stream.ReadAsync(bytes.AsMemory(count), token); if (read == 0) break; count += read; }
        if (count > MaxBytes) throw new IOException("Файл вырос сверх лимита.");
        PluginGit.DemandPlain(full);
        return Text(Utf8.GetString(bytes, 0, count));
    }
}
