using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TodoGraph.Domain.RuleReviews;

namespace TodoGraph.Infrastructure.RuleReviews;

/// <summary>Read-only local Git capture. Declared roots are operator-approved; no guessed base or network access.</summary>
public static class RuleReviewInputs
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(text))).ToLowerInvariant();

    public static string Relative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':') || path.Contains('\\'))
            throw new ArgumentException("Нужен относительный путь с прямыми слешами.");
        if (path == ".") return path;
        var parts = path.Split('/');
        if (parts.Any(part => part is "" or "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Путь содержит запрещённый или служебный сегмент.");
        return path;
    }

    public static async Task<RuleSource[]> SourcesAsync(string directory, IReadOnlyList<string> paths, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count is < 1 or > 50 || paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Count)
            throw new ArgumentException("Выберите 1–50 уникальных источников.");
        var sources = new List<RuleSource>();
        foreach (var path in paths)
        {
            var content = await ReadAsync(directory, Relative(path), token);
            sources.Add(new(path, content, Hash(content)));
        }
        return sources.ToArray();
    }

    public static async Task<bool> SourcesCurrentAsync(string directory, IReadOnlyList<RuleSource> sources, CancellationToken token)
    {
        foreach (var source in sources)
            if (Hash(await ReadAsync(directory, Relative(source.Path), token)) != source.Sha256) return false;
        return true;
    }

    public static async Task<ReviewInputSnapshot> CaptureAsync(string directory, string baseRef, IReadOnlyList<string> roots,
        IReadOnlyList<RuleSource> sources, IReadOnlyList<ReviewInputFile> documents, string model, string? variant, CancellationToken token)
    {
        directory = Path.GetFullPath(directory);
        if (roots.Count is < 1 or > 100) throw new ArgumentException("Подтвердите 1–100 путей входного кода.");
        foreach (var path in roots) Relative(path);
        if (string.IsNullOrWhiteSpace(baseRef)) throw new InvalidOperationException("Нужна подтверждённая непосредственная база задачи (ParentBranch).");
        var top = (await GitAsync(directory, ["rev-parse", "--show-toplevel"], token)).Trim();
        if (!Path.GetFullPath(top).Equals(directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Рабочий каталог должен быть корнем выбранного Git worktree.");
        var baseCommit = (await GitAsync(directory, ["rev-parse", "--verify", "--end-of-options", baseRef + "^{commit}"], token)).Trim();
        if (baseCommit.Length != 40 && baseCommit.Length != 64) throw new InvalidDataException("Не удалось закрепить базовый commit.");
        await GitAsync(directory, ["merge-base", "--is-ancestor", baseCommit, "HEAD"], token);
        var index = await GitAsync(directory, ["ls-files", "--stage", "-z"], token);
        var inventory = (await GitAsync(directory, ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], token))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var changed = (await GitAsync(directory, ["diff", "--no-ext-diff", "--no-textconv", "--name-only", "--no-renames", "-z", baseCommit, "--"], token))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Concat((await GitAsync(directory, ["diff", "--cached", "--no-ext-diff", "--no-textconv", "--name-only", "--no-renames", "-z", baseCommit, "--"], token)).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        bool Included(string path) => roots.Any(root => root == "." || path == root || path.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal));
        var outside = changed.Where(path => !Included(path)).ToArray();
        if (outside.Length > 0) throw new InvalidOperationException("Изменения вне утверждённых входов: " + string.Join(", ", outside.Take(10)));
        if (index.Split('\0', StringSplitOptions.RemoveEmptyEntries).Any(entry => entry.StartsWith("160000 ", StringComparison.Ordinal)))
            throw new InvalidOperationException("Вложенные Git submodules требуют отдельного подтверждённого сборщика; этот снимок их не поддерживает.");
        var files = new List<ReviewInputFile>();
        void Add(string path, string content)
        {
            if (files.Count >= 5000 || files.Sum(file => (long)file.Content.Length) + content.Length > 16 * 1024 * 1024)
                throw new InvalidOperationException("Снимок превышает 5000 файлов/16 млн символов. Требуется уточнить границу входов, данные не обрезаны.");
            files.Add(new(path, content, Hash(content)));
        }
        foreach (var path in inventory.Where(Included))
        {
            Relative(path);
            var full = SafePath(directory, path);
            if (File.Exists(full)) Add("after/" + path, await ReadAsync(directory, path, token));
        }
        foreach (var path in changed)
        {
            Relative(path);
            var before = await TryGitAsync(directory, ["show", "--no-ext-diff", "--no-textconv", baseCommit + ":" + path], token);
            if (before.ExitCode == 0) { ValidateText(before.Output); Add("before/" + path, before.Output); }
            else if (!(await GitAsync(directory, ["ls-tree", baseCommit, "--", path], token)).Equals("", StringComparison.Ordinal))
                throw new InvalidOperationException("Не удалось прочитать базовую версию: " + path);
        }
        Add("git/changed-paths.txt", string.Join("\n", changed));
        Add("git/index.txt", index);
        foreach (var source in sources) Add("rules/" + source.Path, source.Content);
        foreach (var document in documents) Add("documents/" + document.Path, document.Content);
        // Re-read the live inputs after collection, rather than declaring a mixed-time tree immutable.
        foreach (var file in files.Where(file => file.Path.StartsWith("after/", StringComparison.Ordinal)))
            if (Hash(await ReadAsync(directory, file.Path[6..], token)) != file.Sha256)
                throw new InvalidOperationException("Код изменился во время формирования снимка. Повторите сверку.");
        if (await GitAsync(directory, ["ls-files", "--stage", "-z"], token) != index)
            throw new InvalidOperationException("Git index изменился во время формирования снимка.");
        var ordered = files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        var fingerprint = Hash(directory + "\n" + baseCommit + "\n" + model + "\n" + variant + "\n" + ProjectReviewRules.CheckerContractVersion + "\n" + string.Join("\n", ordered.Select(file => file.Path + "\0" + file.Sha256)));
        return new(directory, baseCommit, fingerprint, ordered, model, variant, ProjectReviewRules.CheckerContractVersion);
    }

    private static string SafePath(string directory, string relative)
    {
        var root = Path.GetFullPath(directory); var current = root;
        foreach (var segment in relative.Split('/'))
        {
            current = Path.Combine(current, segment);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Символические ссылки/reparse points не входят в разрешённый снимок: " + relative);
        }
        return current;
    }
    private static async Task<string> ReadAsync(string directory, string relative, CancellationToken token)
    {
        var name = Path.GetFileName(relative);
        if (name.StartsWith(".env", StringComparison.OrdinalIgnoreCase) || name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
            new[] { ".pfx", ".p12", ".pem", ".key" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Источник похож на хранилище секретов и не импортируется: " + relative);
        var file = SafePath(directory, relative);
        if (!File.Exists(file)) throw new InvalidOperationException("Входной файл отсутствует: " + relative);
        if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidOperationException("Файл превышает 1 МБ: " + relative);
        var content = Utf8.GetString(await File.ReadAllBytesAsync(file, token)); ValidateText(content); return content;
    }
    private static void ValidateText(string text)
    { if (text.Contains('\0')) throw new InvalidOperationException("Бинарный материал требует отдельного сборщика; он не был пропущен молча."); }
    private static async Task<string> GitAsync(string directory, string[] args, CancellationToken token)
    {
        var result = await TryGitAsync(directory, args, token);
        if (result.ExitCode != 0) throw new InvalidOperationException("Не удалось прочитать локальный Git: " + args[0]);
        return result.Output;
    }
    private static async Task<(int ExitCode, string Output)> TryGitAsync(string directory, string[] args, CancellationToken token)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Utf8, CreateNoWindow = true };
        start.ArgumentList.Add("--no-pager"); start.ArgumentList.Add("-c"); start.ArgumentList.Add("core.fsmonitor=false");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Git не запущен.");
        using var cancel = token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync(token); var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token); await error;
        return (process.ExitCode, await output);
    }
}
