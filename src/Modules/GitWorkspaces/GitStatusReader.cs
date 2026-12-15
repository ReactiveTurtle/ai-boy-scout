using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed class GitStatusReader : IGitStatusReader
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new(PathComparer);
    private readonly ConcurrentDictionary<string, OriginRefresh> refreshes = new(StringComparer.Ordinal);

    public Task<GitStatusSnapshot> ReadAsync(string repositoryPath, string? directory, string? parentBranch,
        bool fetchOrigin, CancellationToken token) => ReadCoreAsync(repositoryPath, directory, parentBranch, fetchOrigin, false, token);

    internal Task<GitStatusSnapshot> ReadWorktreeAsync(string repositoryPath, string directory, string? parentBranch,
        bool fetchOrigin, CancellationToken token) => ReadCoreAsync(repositoryPath, directory, parentBranch, fetchOrigin, true, token);

    private async Task<GitStatusSnapshot> ReadCoreAsync(string repositoryPath, string? directory, string? parentBranch,
        bool fetchOrigin, bool allowPrimary, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(directory)) return Unavailable("NoDirectory", "Рабочая папка ещё не указана.");
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            return Unavailable("MissingDirectory", "Рабочая папка недоступна.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(fetchOrigin ? 60 : 15));
        try
        {
            var ct = timeout.Token;
            var taskRoot = await GitAsync(directory, ["rev-parse", "--show-toplevel"], ct);
            if (taskRoot.ExitCode != 0) return Unavailable("NotGit", "Рабочая папка не является Git-репозиторием.");
            var root = NormalizePath(taskRoot.Output);
            var projectRootRead = RequiredGitAsync(repositoryPath, ["rev-parse", "--show-toplevel"], ct);
            var commonRead = RequiredGitAsync(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], ct);
            await Task.WhenAll(projectRootRead, commonRead);
            var projectRoot = NormalizePath(await projectRootRead);
            var common = NormalizePath(await commonRead);
            var projectCommon = NormalizePath(await RequiredGitAsync(projectRoot, ["rev-parse", "--path-format=absolute", "--git-common-dir"], ct));
            if (!PathComparer.Equals(common, projectCommon))
                return Unavailable("WrongRepository", "Рабочая папка относится к другому репозиторию.");
            if (allowPrimary && !PathComparer.Equals(root, NormalizePath(directory)))
                return Unavailable("NotWorktree", "Выберите корневой каталог зарегистрированного worktree, не вложенную папку.");
            if (!allowPrimary && PathComparer.Equals(root, projectRoot))
                return Unavailable("ProjectCheckout", "Процесс использует основную рабочую копию проекта, не отдельный worktree задачи.");

            var gate = gates.GetOrAdd(common, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                var registered = (await RequiredGitAsync(projectRoot, ["worktree", "list", "--porcelain", "-z"], ct))
                    .Split('\0').Where(line => line.StartsWith("worktree ", StringComparison.Ordinal))
                    .Any(line => PathComparer.Equals(NormalizePath(line[9..]), root));
                if (!registered) return Unavailable("NotWorktree", "Рабочая папка не зарегистрирована как worktree проекта.");

                var baseName = NormalizeBase(parentBranch);
                var reference = baseName is null ? null : "refs/remotes/origin/" + baseName;
                string? baseError = null;
                if (reference is null) baseError = "Базовая ветка не указана. Сравнение с main автоматически не выполняется.";
                else if ((await GitAsync(root, ["check-ref-format", reference], ct)).ExitCode != 0)
                {
                    baseError = "Указана недопустимая базовая ветка.";
                    reference = null;
                }

                var key = (OperatingSystem.IsWindows() ? common.ToUpperInvariant() : common) + '\0' + reference;
                if (fetchOrigin && reference is not null)
                {
                    var fetch = await GitAsync(root, ["fetch", "--no-tags", "--no-recurse-submodules", "--no-auto-maintenance", "--no-write-fetch-head",
                        "origin", $"+refs/heads/{baseName}:{reference}"], ct);
                    if (fetch.ExitCode == 0)
                    {
                        var fetchedHead = await RequiredGitAsync(root, ["rev-parse", "--verify", reference], ct);
                        refreshes[key] = new(fetchedHead, DateTimeOffset.UtcNow, null);
                    }
                    else
                    {
                        refreshes.TryGetValue(key, out var previous);
                        refreshes[key] = new(previous?.Head, previous?.FetchedAt,
                            $"Не удалось обновить origin/{baseName}. Проверьте доступ к origin и наличие базовой ветки. Локальная копия не считается актуальной.");
                    }
                }

                // Fixed-size read-only groups avoid paying process-start latency serially.
                // Fetch stays above these reads, under the same common-directory gate.
                var headRead = GitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
                var branchRead = GitAsync(root, ["symbolic-ref", "--quiet", "--short", "HEAD"], ct);
                var gitDirectoryRead = RequiredGitAsync(root, ["rev-parse", "--absolute-git-dir"], ct);
                var originRead = reference is null ? null : GitAsync(root, ["rev-parse", "--verify", reference], ct);
                await Task.WhenAll(headRead, branchRead, gitDirectoryRead, (Task?)originRead ?? Task.CompletedTask);
                var headResult = await headRead;
                var head = headResult.ExitCode == 0 ? headResult.Output : allowPrimary ? null : throw new InvalidOperationException("HEAD недоступен.");
                var branch = await branchRead;
                if (branch.ExitCode is not (0 or 1)) throw new InvalidOperationException("Не удалось определить текущую ветку.");
                var origin = originRead is null ? null : await originRead;
                var statusRead = RequiredGitAsync(root, ["status", "--porcelain=v1", "-z", "--untracked-files=normal", "--ignore-submodules=none"], ct);
                var conflictsRead = RequiredGitAsync(root, ["diff", "--name-only", "--diff-filter=U", "-z", "--ignore-submodules=none"], ct);
                var countsRead = origin is { ExitCode: 0 } && head is not null
                    ? RequiredGitAsync(root, ["rev-list", "--left-right", "--count", origin.Output + "..." + head], ct) : Task.FromResult("");
                await Task.WhenAll(statusRead, conflictsRead, countsRead);
                var status = await statusRead;
                var conflicts = await conflictsRead;
                var gitDirectory = NormalizePath(await gitDirectoryRead);
                var operation = Directory.Exists(Path.Combine(gitDirectory, "rebase-merge")) || Directory.Exists(Path.Combine(gitDirectory, "rebase-apply")) ? "Rebase"
                    : File.Exists(Path.Combine(gitDirectory, "MERGE_HEAD")) ? "Merge"
                    : File.Exists(Path.Combine(gitDirectory, "CHERRY_PICK_HEAD")) ? "CherryPick"
                    : File.Exists(Path.Combine(gitDirectory, "REVERT_HEAD")) ? "Revert" : null;

                long? ahead = null, behind = null;
                DateTimeOffset? fetchedAt = null;
                if (origin is not null)
                {
                    if (origin.ExitCode != 0) baseError = $"Локальной копии origin/{baseName} нет. Обновите базу из origin.";
                    else if (head is not null)
                    {
                        var counts = (await countsRead)
                            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        behind = long.Parse(counts[0], CultureInfo.InvariantCulture);
                        ahead = long.Parse(counts[1], CultureInfo.InvariantCulture);
                        if (refreshes.TryGetValue(key, out var refresh) && refresh.Head == origin.Output) fetchedAt = refresh.FetchedAt;
                    }
                    if (refreshes.TryGetValue(key, out var latest) && latest.Error is not null) baseError = latest.Error;
                }
                // Do not join a branch label from one HEAD with counters from another.
                var finalHeadRead = GitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
                var finalBranchRead = GitAsync(root, ["symbolic-ref", "--quiet", "--short", "HEAD"], ct);
                await Task.WhenAll(finalHeadRead, finalBranchRead);
                var finalHead = await finalHeadRead;
                var finalBranch = await finalBranchRead;
                if (headResult.Output != finalHead.Output || headResult.ExitCode != finalHead.ExitCode || branch.Output != finalBranch.Output || branch.ExitCode != finalBranch.ExitCode)
                    return Unavailable("ChangedDuringRead", "Ветка изменилась во время чтения. Обновите Git-состояние.");
                return new("Ready", null, root, branch.ExitCode == 0 ? branch.Output : null, branch.ExitCode == 1,
                    status.Length > 0, conflicts.Length > 0, operation, reference is null ? null : "origin/" + baseName,
                    ahead, behind, fetchedAt, baseError, DateTimeOffset.UtcNow);
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return Unavailable("Unavailable", "Git-операция не завершилась вовремя. Состояние рабочей ветки не менялось; обновление origin могло завершиться."); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or DecoderFallbackException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return Unavailable("Unavailable", "Не удалось прочитать Git-состояние. Проверьте рабочую папку и доступность Git."); }
    }

    private static string? NormalizeBase(string? value)
    {
        var branch = value?.Trim();
        if (string.IsNullOrEmpty(branch)) return null;
        foreach (var prefix in new[] { "refs/remotes/origin/", "refs/heads/", "origin/" })
            if (branch.StartsWith(prefix, StringComparison.Ordinal)) return branch[prefix.Length..];
        return branch;
    }

    private static GitStatusSnapshot Unavailable(string state, string message) =>
        new(state, message, null, null, false, false, false, null, null, null, null, null, null, DateTimeOffset.UtcNow);
    private static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private sealed record OriginRefresh(string? Head, DateTimeOffset? FetchedAt, string? Error);

    internal sealed record GitResult(int ExitCode, string Output, string Error);
    internal sealed class OutputLimitException() : IOException("Git output limit exceeded.") { }

    private static async Task<string> RequiredGitAsync(string directory, string[] arguments, CancellationToken token)
    {
        var result = await GitAsync(directory, arguments, token);
        if (result.ExitCode != 0) throw new InvalidOperationException($"git {arguments[0]}: {result.ExitCode}");
        return result.Output;
    }

    internal static async Task<GitResult> GitAsync(string directory, string[] arguments, CancellationToken token,
        int outputLimit = 1024 * 1024, bool preserveNewlines = false, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git.exe" : "git")
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false, true),
        };
        // Raw inventories, patches and context must agree on long Windows paths without writing config.
        foreach (var argument in new[] { "--no-pager", "--no-optional-locks", "--literal-pathspecs", "-c", "core.fsmonitor=false", "-c", "core.longpaths=true", "-c", "gc.auto=0", "-c", "maintenance.auto=false", "-c", "diff.suppressBlankEmpty=false" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "Never";
        start.Environment["LC_ALL"] = "C";
        if (environment is not null)
            foreach (var (name, value) in environment) start.Environment[name] = value;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Git не запущен.");
        try
        {
            var output = ReadLimitedAsync(process.StandardOutput, outputLimit, token);
            var errors = ReadLimitedAsync(process.StandardError, 1024 * 1024, token);
            var streams = Task.WhenAll(output, errors);
            var exit = process.WaitForExitAsync(token);
            await Task.WhenAny(streams, exit);
            if (streams.IsFaulted) await streams;
            await Task.WhenAll(streams, exit);
            return new(process.ExitCode, preserveNewlines ? await output : (await output).TrimEnd('\r', '\n'), await errors);
        }
        catch
        {
            if (!process.HasExited) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) when (process.HasExited) { } }
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }

    private static async Task<string> ReadLimitedAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (text.Length + read > limit) throw new OutputLimitException();
            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }
}
