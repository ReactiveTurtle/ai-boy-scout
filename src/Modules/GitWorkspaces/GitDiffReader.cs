using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed class GitDiffReader(IGitStatusReader git, ILogger<GitDiffReader>? logger = null) : IGitDiffReader
{
    private const int MaxFiles = 500;
    private const int MaxPatchBytes = 2 * 1024 * 1024;
    private const int MaxFilePatchBytes = 256 * 1024;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public async Task<GitDiffSnapshot> ReadAsync(string repository, string? directory, string? parentBranch, bool fetchOrigin, CancellationToken token)
    {
        var status = await git.ReadAsync(repository, directory, parentBranch, fetchOrigin, token);
        return await ReadSnapshotAsync(status, fetchOrigin, token);
    }

    internal async Task<GitDiffSnapshot> ReadSnapshotAsync(GitStatusSnapshot status, bool fetchOrigin, CancellationToken token, string comparison = "Base", string? selectedFileId = null)
    {
        var staged = comparison == "Staged";
        var parent = comparison == "Parent";
        var local = comparison != "Base" && !parent;
        var baseRef = parent ? null : local ? staged ? "HEAD → индекс" : "Индекс → рабочее дерево" : status.OriginBaseRef;
        var origin = !local && !parent;
        string? capturedHead = null;
        GitParentBranchDetector.Resolution? parentResolution = null;
        GitDiffSnapshot Unavailable(string state, string message) =>
            new(state, message, origin ? status.OriginError : null, baseRef, null, origin ? status.OriginFetchedAt : null, DateTimeOffset.UtcNow, [])
            { Comparison = comparison, HeadCommit = capturedHead, ParentTip = parentResolution?.Tip, ParentDetection = parentResolution?.Method, ParentCandidates = parentResolution?.Candidates ?? [] };
        if (status.State != "Ready") return Unavailable(status.State, status.Message ?? "Рабочая папка недоступна.");
        if (origin && (status.OriginBaseRef is null || status.Ahead is null)) return Unavailable("MissingBase", status.OriginError ?? "Удалённая базовая ветка не найдена.");
        if (fetchOrigin && status.OriginError is not null) return Unavailable("OriginUnavailable", status.OriginError);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        try
        {
            var root = status.WorktreePath!;
            var reference = "refs/remotes/" + status.OriginBaseRef;
            var headRead = await GitStatusReader.GitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
            if (parent && headRead.ExitCode != 0) return Unavailable("NoHead", "HEAD ещё не существует. Сравнение с его родителем недоступно; Staged/Unstaged остаются доступны.");
            var head = headRead.ExitCode == 0 ? headRead.Output : local ? null : throw new InvalidOperationException("HEAD недоступен.");
            if (parent) capturedHead = head;
            var baseCommit = local ? staged ? head : null : parent ? null : await Required(root, ["rev-parse", "--verify", reference], ct);
            if (parent)
            {
                parentResolution = await GitParentBranchDetector.DetectAsync(root, head!, ct);
                baseRef = parentResolution.Reference;
                if (parentResolution.State != "Ready") return Unavailable(parentResolution.State, parentResolution.Message!);
                baseCommit = parentResolution.BaseCommit;
            }
            var versionScope = local || parent ? Scope(root) + '\0' + comparison : Scope(root);
            var raw = await Raw(root, baseCommit, ct, comparison);
            var untracked = staged ? "" : await Untracked(root, ct);
            var entries = Entries(raw).Concat(untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(path => new Entry(path, null, "Added", true))).ToArray();
            if (selectedFileId is not null)
                // Keep both envelopes for a deleted/recreated path until reconciliation below.
                entries = entries.Where(entry => "untracked:" + entry.Path == selectedFileId || "tracked:" + entry.Path == selectedFileId).ToArray();
            if (entries.Length > MaxFiles) return Unavailable("TooManyFiles", $"Изменено файлов: {entries.Length}. Лимит просмотра — {MaxFiles}; Diff не был молча усечён.");
            if (!staged && entries.Any(entry => !SafePath(root, entry.Path) || entry.OldPath is { } old && !SafePath(root, old)))
                return Unavailable("UnsafePath", "Обнаружен путь вне worktree или через связанную папку. Просмотр Diff отключён, чтобы не читать посторонние файлы.");
            var fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in entries.SelectMany(entry => entry.OldPath is null ? new[] { entry.Path } : new[] { entry.Path, entry.OldPath }).Distinct(StringComparer.Ordinal))
                fingerprints[path] = staged ? "index:" + string.Join('\0', entries.Where(x => x.Path == path || x.OldPath == path).Select(x => x.Metadata).Order(StringComparer.Ordinal)) : await Fingerprint(root, path, ct);

            // An index deletion and an untracked recreation can describe the SAME physical path.
            // Compare those paths through a private baseline index, never through the user's index.
            var untrackedPaths = untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var recreatedPaths = entries.Where(entry => !local && !entry.Untracked && entry.Status == "Deleted" && untrackedPaths.Contains(entry.Path))
                .Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
            using var comparisonIndex = recreatedPaths.Count == 0 ? null : await TemporaryDiffIndex.CreateAsync(root, baseCommit!, ct);
            var recreatedRaw = new Dictionary<string, string>(StringComparer.Ordinal);
            if (comparisonIndex is not null)
            {
                var reconciled = entries.Where(entry => !recreatedPaths.Contains(entry.Path)).ToList();
                foreach (var path in recreatedPaths.Order(StringComparer.Ordinal))
                {
                    var result = await RawWithIndex(root, baseCommit!, path, comparisonIndex.Environment, ct);
                    recreatedRaw[path] = result;
                    reconciled.AddRange(Entries(result).Select(entry => entry with { Untracked = true, Recreated = true }));
                }
                entries = reconciled.ToArray();
            }

            if (selectedFileId is not null)
                entries = entries.Where(entry => (entry.Untracked ? "untracked:" : "tracked:") + entry.Path == selectedFileId).ToArray();
            var files = new List<GitDiffFile>();
            var usedBytes = 0;
            // The original tracked patch still contains the deleted envelopes; retain its original
            // inventory for grouping and discard those envelopes only when selecting reconciled files.
            var selectedPaths = selectedFileId is null ? null : entries.SelectMany(entry => new[] { entry.Path, entry.OldPath }).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var tracked = Entries(raw).Where(entry => selectedPaths is null || selectedPaths.Contains(entry.Path, StringComparer.Ordinal)).ToArray();
            string[]? patches = null;
            string? trackedFailure = null;
            if (tracked.Length > 0)
            {
                try
                {
                    // Restrict expensive patch generation, but retain global raw rename detection above.
                    // A path-limited rename must agree with that inventory before using its envelope.
                    if (selectedPaths is not null)
                    {
                        var selectedRaw = Entries(await Required(root, [.. DiffArguments(baseCommit, false, comparison), .. selectedPaths], ct)).ToArray();
                        if (!selectedRaw.SequenceEqual(tracked)) return Unavailable("ChangedDuringRead", "Адресный Diff не совпал с составом изменений. Перечитайте файл.");
                    }
                    var patch = await GitStatusReader.GitAsync(root, [.. DiffArguments(baseCommit, true, comparison), .. selectedPaths ?? []], ct, MaxPatchBytes, true);
                    if (patch.ExitCode != 0) throw new InvalidOperationException("Git diff failed.");
                    if (Encoding.UTF8.GetByteCount(patch.Output) > MaxPatchBytes) throw new GitStatusReader.OutputLimitException();
                    // Git's file envelope, not a unified-diff parser. Each code line has a
                    // context/add/remove prefix; path newlines are quoted by Git.
                    var envelopes = SplitFileEnvelopes(patch.Output);
                    if (envelopes.Length == tracked.Length) patches = envelopes;
                    else if (envelopes.Length == tracked.Length + tracked.Count(entry => entry.Status == "TypeChanged"))
                    {
                        // Git emits a delete/create pair for a file-type change.
                        var grouped = new List<string>();
                        var offset = 0;
                        foreach (var entry in tracked)
                        {
                            var count = entry.Status == "TypeChanged" ? 2 : 1;
                            grouped.Add(string.Concat(envelopes.Skip(offset).Take(count))); offset += count;
                        }
                        patches = grouped.ToArray();
                    }
                    else return Unavailable("ChangedDuringRead", "Состав Diff изменился во время чтения. Обновите просмотр.");
                }
                catch (GitStatusReader.OutputLimitException) { trackedFailure = "Совокупный Diff отслеживаемых файлов превышает 2 МиБ. Код не усечён: показан список файлов без содержимого."; }
                catch (DecoderFallbackException) { trackedFailure = "Diff содержит текст не в UTF-8. Список файлов доступен, но код не преобразуется с потерей символов."; }
            }
            var trackedIndexes = tracked.Select((entry, index) => (entry.Path, index)).ToDictionary(item => item.Path, item => item.index, StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                string? patch = null, message = null;
                var kind = "Text";
                if (!entry.Untracked)
                {
                    patch = patches?[trackedIndexes[entry.Path]];
                    if (trackedFailure is not null) { kind = "Unavailable"; message = trackedFailure; }
                }
                else if (new FileInfo(FullPath(root, entry.Path)) is { LinkTarget: null, Length: > MaxPatchBytes })
                {
                    kind = "Unavailable";
                    message = entry.Recreated ? "Восстановленный файл больше лимита просмотра 2 МиБ; текстовый Diff не загружен." :
                        "Новый файл больше лимита просмотра 2 МиБ; содержимое не читалось.";
                }
                else if (usedBytes >= MaxPatchBytes)
                { kind = "Unavailable"; message = "Достигнут общий лимит Diff 2 МиБ."; }
                else
                {
                    try
                    {
                        string[] arguments = entry.Recreated ? [.. TemporaryDiffIndex.Options, .. DiffArguments(baseCommit, true), entry.Path] :
                            ["diff", "--no-index", "--no-color", "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/", "--unified=3", "--", "/dev/null", entry.Path];
                        var result = await GitStatusReader.GitAsync(root, arguments,
                            ct, Math.Min(MaxFilePatchBytes, MaxPatchBytes - usedBytes), true, entry.Recreated ? comparisonIndex!.Environment : null);
                        if (result.ExitCode is not (0 or 1)) throw new IOException("Untracked diff failed.");
                        patch = result.Output;
                    }
                    catch (GitStatusReader.OutputLimitException) { kind = "Unavailable"; message = "Diff файла превышает лимит просмотра 256 КиБ или оставшийся общий лимит."; }
                    catch (DecoderFallbackException) { kind = "Unavailable"; message = "Текст не в UTF-8; преобразование с потерей символов не выполняется."; }
                }
                var patchEvidence = patch;
                if (patch is not null)
                {
                    var bytes = Encoding.UTF8.GetByteCount(patch);
                    if (bytes > MaxFilePatchBytes || usedBytes + bytes > MaxPatchBytes)
                    { patch = null; kind = "Unavailable"; message = "Diff файла превышает лимит просмотра 256 КиБ или общий лимит 2 МиБ."; }
                    else
                    {
                        usedBytes += bytes;
                        if (patch.Split('\n').Any(line => line.StartsWith("Binary files ", StringComparison.Ordinal) || line == "GIT binary patch"))
                        { kind = "Binary"; message = "Бинарный файл: текстовый Diff отсутствует."; patch = null; }
                    }
                }
                var fingerprint = fingerprints[entry.Path];
                var oldFingerprint = entry.OldPath is { } oldPath ? fingerprints[oldPath] : null;
                var submodule = staged && entry.Metadata?.Split(' ').Take(2).Any(mode => mode.TrimStart(':') == "160000") == true;
                var versionKind = !submodule && IsContentFingerprint(fingerprint) && (oldFingerprint is null || IsContentFingerprint(oldFingerprint))
                    ? "ContentFingerprint" : "MetadataOnly";
                files.Add(new((entry.Untracked ? "untracked:" : "tracked:") + entry.Path, entry.Path, entry.OldPath,
                    entry.Status, entry.Untracked ? "Untracked" : "Tracked", kind, message, patch)
                {
                    Version = Version(versionKind, "git-diff-file-v1", versionScope, baseRef, baseCommit,
                        entry.Path, entry.OldPath, entry.Status, entry.Untracked, entry.Metadata, fingerprint, oldFingerprint, kind, patchEvidence),
                });
            }
            foreach (var (path, fingerprint) in fingerprints.Where(_ => !staged))
                if (!SafePath(root, path) || await Fingerprint(root, path, ct) != fingerprint)
                    return Unavailable("ChangedDuringRead", "Файлы изменились во время чтения. Обновите Diff, чтобы не смешивать разные состояния.");
            foreach (var (path, observed) in recreatedRaw)
                if (observed != await RawWithIndex(root, baseCommit!, path, comparisonIndex!.Environment, ct))
                    return Unavailable("ChangedDuringRead", "Восстановленные файлы изменились во время чтения. Обновите Diff.");
            var finalHead = await GitStatusReader.GitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
            if (headRead.Output != finalHead.Output || headRead.ExitCode != finalHead.ExitCode || origin && baseCommit != await Required(root, ["rev-parse", "--verify", reference], ct) ||
                parentResolution is not null && !await GitParentBranchDetector.StillCurrentAsync(root, parentResolution, ct) ||
                raw != await Raw(root, baseCommit, ct, comparison) || !staged && untracked != await Untracked(root, ct))
                return Unavailable("ChangedDuringRead", "Ветка, база или состав файлов изменились во время чтения. Обновите Diff.");
            var warning = files.Any(file => file.Kind == "Unavailable") ? "Не всё содержимое доступно: ограничения указаны у соответствующих файлов." : null;
            if (origin && status.OriginError is not null) warning = status.OriginError + (warning is null ? "" : " " + warning);
            return new("Ready", null, warning, baseRef, baseCommit, origin ? status.OriginFetchedAt : null, DateTimeOffset.UtcNow, files)
            {
                Comparison = comparison,
                HeadCommit = capturedHead,
                ParentTip = parentResolution?.Tip,
                ParentDetection = parentResolution?.Method,
                ParentCandidates = parentResolution?.Candidates ?? [],
                Version = Version(files.All(file => file.Version!.Kind == "ContentFingerprint") ? "ContentFingerprint" : "MetadataOnly",
                    selectedFileId is null ? "git-diff-snapshot-v1" : "git-diff-selection-v1", versionScope, baseRef, baseCommit, head,
                    files.OrderBy(file => file.Id, StringComparer.Ordinal).Select(file => file.Version).ToArray()),
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Unavailable("Unavailable", "Чтение Diff не завершилось за 30 секунд. HEAD, index и файлы не изменялись."); }
        catch (GitStatusReader.OutputLimitException) { return Unavailable("TooManyFiles", "Список файлов превышает лимит чтения; неполный Diff не показывается."); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            logger?.LogWarning(exception, "Could not read the Git diff snapshot.");
            return Unavailable("Unavailable", "Не удалось прочитать Diff. Проверьте доступ к файлам и Git; предыдущий снимок не обновлён.");
        }
    }

    internal async Task<GitFileContext> ExpandContextAsync(string root, GitDiffSnapshot snapshot, GitDiffFile file, int contextLines, CancellationToken token)
    {
        if (file.Source == "Untracked" && file.Status == "Added") return new(snapshot.Comparison, file.Id, file.Version!, contextLines, file.Patch!, true);
        var recreated = file.Source == "Untracked" && snapshot.Comparison == "Parent";
        using var index = recreated ? await TemporaryDiffIndex.CreateAsync(root, snapshot.BaseCommit!, token) : null;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["GIT_LITERAL_PATHSPECS"] = "1" };
        if (index is not null) foreach (var value in index.Environment) environment[value.Key] = value.Value;
        async Task<string> Read(int lines)
        {
            var arguments = DiffArguments(snapshot.BaseCommit, true, recreated ? "Base" : snapshot.Comparison)
                .Select(argument => argument == "--unified=3" ? "--unified=" + lines.ToString(System.Globalization.CultureInfo.InvariantCulture) : argument).ToArray();
            var paths = new[] { file.Path, file.OldPath }.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var result = await GitStatusReader.GitAsync(root, [.. recreated ? TemporaryDiffIndex.Options : [], .. arguments, .. paths], token, MaxFilePatchBytes, true, environment);
            if (result.ExitCode != 0) throw new InvalidOperationException("Git не смог прочитать контекст файла; старый Diff сохранён.");
            return result.Output;
        }
        try
        {
            var patch = await Read(contextLines);
            if (patch.Count(character => character == '\n') > 5000) throw new InvalidOperationException("Раскрытый контекст больше 5000 строк. Выберите меньший шаг; прежний Diff не обрезан.");
            var complete = false;
            try { complete = patch == await Read(contextLines + 1); }
            catch (GitStatusReader.OutputLimitException) { /* A further line exceeds the byte budget; the requested context remains complete as returned, not whole-file. */ }
            return new(snapshot.Comparison, file.Id, file.Version!, contextLines, patch, complete);
        }
        catch (GitStatusReader.OutputLimitException) { throw new InvalidOperationException("Раскрытый контекст превышает 256 КиБ. Выберите меньший шаг; прежний Diff сохранён без усечения."); }
        catch (DecoderFallbackException) { throw new InvalidOperationException("Контекст не в UTF-8; преобразование с потерей символов не выполняется."); }
    }

    private static string[] DiffArguments(string? baseCommit, bool patch, string comparison = "Base") =>
        ["diff", .. comparison == "Staged" ? new[] { "--cached" } : [], .. patch ? new[] { "--patch", "--no-color", "--src-prefix=a/", "--dst-prefix=b/", "--unified=3" } : ["--raw", "-z"],
         "--no-abbrev", "--find-renames", "--no-ext-diff", "--no-textconv", "--no-relative", "--submodule=short", .. baseCommit is null ? Array.Empty<string>() : [baseCommit], "--"];
    private static Task<string> Raw(string root, string? baseCommit, CancellationToken token, string comparison = "Base") => Required(root, DiffArguments(baseCommit, false, comparison), token);
    private static Task<string> Untracked(string root, CancellationToken token) => Required(root, ["ls-files", "--others", "--exclude-standard", "-z", "--"], token);
    private static async Task<string> RawWithIndex(string root, string baseCommit, string path, IReadOnlyDictionary<string, string> environment, CancellationToken token)
    {
        var result = await GitStatusReader.GitAsync(root, [.. TemporaryDiffIndex.Options, .. DiffArguments(baseCommit, false), path], token, environment: environment);
        if (result.ExitCode != 0) throw new IOException("Could not compare a recreated file with its baseline.");
        return result.Output;
    }
    private static async Task<string> Required(string root, string[] arguments, CancellationToken token)
    {
        var result = await GitStatusReader.GitAsync(root, arguments, token);
        if (result.ExitCode != 0) throw new InvalidOperationException($"Git {arguments[0]} failed (exit {result.ExitCode}).");
        return result.Output;
    }
    private static GitDiffVersion Version(string kind, params object?[] values) =>
        new("v1:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Kind = kind, Values = values }))), kind);
    private static bool IsContentFingerprint(string fingerprint) =>
        !fingerprint.StartsWith("large:", StringComparison.Ordinal) && !fingerprint.StartsWith("directory:", StringComparison.Ordinal);
    private static string Scope(string root)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    }
    private sealed record Entry(string Path, string? OldPath, string Status, bool Untracked, string? Metadata = null, bool Recreated = false);
    private static IEnumerable<Entry> Entries(string raw)
    {
        var parts = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < parts.Length;)
        {
            var fields = parts[index++].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 5 || !fields[0].StartsWith(':') || index >= parts.Length) throw new IOException("Invalid Git raw output.");
            var code = fields[4][0];
            var path = parts[index++];
            string? old = null;
            if (code is 'R' or 'C') { old = path; if (index >= parts.Length) throw new IOException("Invalid Git rename."); path = parts[index++]; }
            yield return new(path, old, code switch { 'A' => "Added", 'D' => "Deleted", 'R' => "Renamed", 'C' => "Copied", 'T' => "TypeChanged", 'U' => "Conflicted", _ => "Modified" }, false, string.Join(' ', fields));
        }
    }
    private static string[] SplitFileEnvelopes(string patch)
    {
        if (patch.Length == 0) return [];
        if (!patch.StartsWith("diff --git ", StringComparison.Ordinal)) throw new IOException("Unexpected Git diff envelope.");
        return patch.Split("\ndiff --git ", StringSplitOptions.None)
            .Select((part, index) => (index == 0 ? "" : "diff --git ") + part + (part.EndsWith('\n') ? "" : "\n")).ToArray();
    }
    private static string FullPath(string root, string path) => Path.GetFullPath(Path.Combine(root, path));
    private static bool SafePath(string root, string relative)
    {
        if (Path.IsPathFullyQualified(relative)) return false;
        var full = FullPath(root, relative);
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, PathComparison)) return false;
        for (var parent = Path.GetDirectoryName(full); parent is not null && !parent.Equals(root, PathComparison); parent = Path.GetDirectoryName(parent))
            if (Directory.Exists(parent) && (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }
    private static async Task<string> Fingerprint(string root, string relative, CancellationToken token)
    {
        var info = new FileInfo(FullPath(root, relative));
        try { if (info.LinkTarget is { } target) return "link:" + target; }
        catch (FileNotFoundException) { return "missing"; }
        catch (DirectoryNotFoundException) { return "missing"; }
        if (Directory.Exists(info.FullName)) return "directory:" + Directory.GetLastWriteTimeUtc(info.FullName).Ticks;
        if (!info.Exists) return "missing";
        if (info.Length > MaxPatchBytes) return $"large:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        await using var file = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, token));
    }

    private sealed class TemporaryDiffIndex(string directory) : IDisposable
    {
        public static readonly string[] Options = ["-c", "core.hooksPath=/dev/null", "-c", "core.splitIndex=false",
            "-c", "core.sparseCheckout=false", "-c", "index.sparse=false", "-c", "core.ignorestat=false"];
        public IReadOnlyDictionary<string, string> Environment { get; } = new Dictionary<string, string>
        { ["GIT_INDEX_FILE"] = Path.Combine(directory, "index") };

        public static async Task<TemporaryDiffIndex> CreateAsync(string root, string baseCommit, CancellationToken token)
        {
            var index = new TemporaryDiffIndex(Directory.CreateTempSubdirectory("todograph-diff-").FullName);
            try
            {
                var result = await GitStatusReader.GitAsync(root,
                    [.. Options, "read-tree", baseCommit],
                    token, environment: index.Environment);
                if (result.ExitCode != 0) throw new IOException("Could not prepare a private baseline index.");
                return index;
            }
            catch { index.Dispose(); throw; }
        }

        public void Dispose() => Directory.Delete(directory, recursive: true); // Only this read's freshly created private temp directory.
    }
}
