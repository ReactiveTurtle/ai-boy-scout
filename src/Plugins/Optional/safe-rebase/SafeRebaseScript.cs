using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.SafeRebase;

// Deterministic script: only typed, validated Git arguments. Never executes model text.
public sealed class SafeRebaseScript(IPluginProjectContext projects, IGitWorktreeSummaryReader summaries)
{
    public static bool Sha(string? value) => value is not null && Regex.IsMatch(value, "^(?:[a-f0-9]{40}|[a-f0-9]{64})$");
    public static string[] Paths(string text) => text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    public static void SafePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains('\\') || path.Contains(':') ||
            path.Split('/').Any(x => x is "" or "." or ".." || x.Equals(".git", StringComparison.OrdinalIgnoreCase)) || path.Any(char.IsControl))
            throw new InvalidOperationException("Небезопасный путь конфликта; нужен ручной разбор.");
    }
    public async Task<RebaseSnapshot> Capture(Guid project, string directory, CancellationToken ct)
    {
        PluginGit.DemandPlain(directory);
        var state = await PluginGit.Observe(projects, summaries, project, directory, ct);
        if (state.Head is null || state.Branch is null) throw new InvalidOperationException("Нужна существующая локальная ветка, не detached/unborn HEAD.");
        PluginGit.DemandPlain(state.Common); PluginGit.DemandPlain(state.GitDirectory);
        await Clean(state.Directory, state.GitDirectory, ct);
        if (await Git(directory, ["rev-parse", "--is-shallow-repository"], ct) != "false")
            throw new InvalidOperationException("Shallow history: сначала отдельно подготовьте полную историю.");
        var refs = (await Git(directory, ["for-each-ref", "--sort=refname", "--format=%(refname)%00%(objectname)", "refs/heads/", "refs/remotes/"], ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimEnd('\r').Split('\0')).Where(x => x.Length == 2 && !x[0].EndsWith("/HEAD", StringComparison.Ordinal))
            .Select(x => new RefTip(x[0], x[1])).ToArray();
        if (refs.Length > 256) throw new InvalidOperationException("Больше 256 refs; автоматический выбор не использует усечённый каталог.");
        var tracking = await Tracking(directory, state.Branch, ct);
        var merge = await Config(directory, "branch." + state.Branch[11..] + ".merge", ct);
        if (merge.Length > 0 && merge != state.Branch) throw new InvalidOperationException("Tracking указывает не на собственную ветку: " + merge + ". Исправление требует отдельного решения; rebase не меняет upstream.");
        var root = PluginGit.Address(await projects.RepositoryAsync(project, ct));
        var rules = new List<ProjectRule>();
        foreach (var source in new[] { root, directory }.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        foreach (var relative in new[] { "AGENTS.md", ".gear/START.md", "docs/development/rules.md" })
        {
            var path = Path.Combine(source, relative); PluginGit.DemandPlain(path);
            if (!File.Exists(path)) { rules.Add(new(path, null)); continue; }
            if (new FileInfo(path).Length > 65536) throw new InvalidOperationException("Правила больше 64 КиБ: " + path + ". Они не обрезаны.");
            rules.Add(new(path, await File.ReadAllTextAsync(path, new UTF8Encoding(false, true), ct)));
        }
        var snapshot = new RebaseSnapshot(directory, state.Common, state.GitDirectory, state.Head, state.Branch, tracking,
            await Git(directory, ["status", "--porcelain=v2", "--branch", "--untracked-files=all"], ct), refs,
            await Git(directory, ["worktree", "list", "--porcelain", "-z"], ct),
            await Git(directory, ["log", "--all", "--graph", "--oneline", "--decorate", "-80"], ct),
            await Git(directory, ["reflog", "show", "--format=%H %gs", "-100", state.Branch], ct), rules.ToArray(), "");
        var text = JsonSerializer.Serialize(snapshot, RebaseJson.Default.RebaseSnapshot);
        if (Encoding.UTF8.GetByteCount(text) > 96 * 1024) throw new InvalidOperationException("Контекст больше 96 КиБ; он не обрезан, ИИ не запущен.");
        if (await Git(directory, ["rev-parse", "HEAD"], ct) != state.Head || await Git(directory, ["symbolic-ref", "HEAD"], ct) != state.Branch)
            throw new InvalidOperationException("HEAD изменился во время подготовки контекста.");
        return snapshot with { Token = PluginGit.Digest(text) };
    }
    public static RebasePlan ParsePlan(string answer, RebaseSnapshot snapshot)
    {
        using var doc = JsonDocument.Parse(answer); var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "baseRef", "baseSha", "oldBaseSha", "reason" }.Order()))
            throw new InvalidOperationException("ИИ должен вернуть точные поля baseRef/baseSha/oldBaseSha/reason либо вопрос.");
        string Text(string name) => root.GetProperty(name).GetString() is { Length: > 0 and <= 4000 } x && !x.Contains('\0') ? x : throw new InvalidOperationException("Некорректное поле плана: " + name);
        var plan = new RebasePlan(Text("baseRef"), Text("baseSha"), Text("oldBaseSha"), Text("reason"));
        if (!Sha(plan.BaseSha) || !Sha(plan.OldBaseSha) || plan.BaseRef == snapshot.Branch || !snapshot.Refs.Any(x => x.Reference == plan.BaseRef && x.Sha == plan.BaseSha))
            throw new InvalidOperationException("База ИИ не совпадает с наблюдённым ref/SHA или совпадает с переносимой веткой.");
        return plan;
    }
    public async Task ValidatePlan(RebaseOperation operation, CancellationToken ct)
    {
        var s = operation.Snapshot!; var p = operation.Plan!;
        if (!Sha(p.BaseSha) || !Sha(p.OldBaseSha)) throw new InvalidOperationException("Неполные SHA плана.");
        if (!await Ancestor(s.Directory, p.OldBaseSha, s.Head, ct)) throw new InvalidOperationException("Старая база не является предком исходного HEAD.");
        if (await Git(s.Directory, ["rev-parse", "--verify", p.OldBaseSha + "^{commit}"], ct) != p.OldBaseSha) throw new InvalidOperationException("Старая база не является commit.");
        if (await Git(s.Directory, ["rev-list", "--merges", p.OldBaseSha + ".." + s.Head], ct) != "")
            throw new InvalidOperationException("Диапазон содержит merge commits: нужен отдельный согласованный план, автоматическое распрямление запрещено.");
        var commits = Paths((await Git(s.Directory, ["log", "--format=%H%x00", p.OldBaseSha + ".." + s.Head], ct)).Replace("\n", ""));
        if (commits.Length is 0 or > 200) throw new InvalidOperationException("Нужно от 1 до 200 собственных коммитов. Пустая ветка/восстановление revert требуют отдельного плана.");
        var affected = Paths(await Git(s.Directory, ["ls-tree", "-r", "--name-only", "-z", p.BaseSha], ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var commit in commits)
        {
            if (!Sha(commit)) throw new InvalidOperationException("Список коммитов не подтверждён.");
            if (await Ancestor(s.Directory, commit, p.BaseSha, ct)) throw new InvalidOperationException("Собственный коммит уже входит в новую базу: " + commit + ". Проверьте revert и согласуйте восстановление отдельно.");
            // Include intermediate adds/deletes/renames, not just the final tree diff.
            affected.UnionWith(Paths(await Git(s.Directory, ["diff-tree", "--root", "--no-commit-id", "--no-renames", "--name-only", "-r", "-z", commit], ct)));
        }
        var ignored = Paths(await Git(s.Directory, ["ls-files", "--others", "--ignored", "--exclude-standard", "-z"], ct));
        if (ignored.Length > 20000 || affected.Count > 20000) throw new InvalidOperationException("Слишком много путей для полной проверки ignored collisions; неполный список не используется.");
        foreach (var path in ignored)
            if (affected.Any(target => PathsCollide(path, target)))
                throw new InvalidOperationException("Игнорируемые данные пересекаются с путём rebase: " + path + ". Сохраните их отдельно; автоматического удаления или stash нет.");
        var worktrees = s.Worktrees.Split('\0'); string? worktree = null;
        foreach (var item in worktrees)
        {
            if (item.StartsWith("worktree ", StringComparison.Ordinal)) worktree = item[9..];
            if (item == "branch " + p.BaseRef && worktree is not null) await projects.DemandIdleAsync(operation.ProjectId, worktree, ct);
        }
    }
    public static bool PathsCollide(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return left.Equals(right, comparison) || left.StartsWith(right.TrimEnd('/') + "/", comparison) || right.StartsWith(left.TrimEnd('/') + "/", comparison);
    }
    public async Task Fresh(RebaseOperation operation, CancellationToken ct)
    {
        var s = operation.Snapshot!;
        if ((await Capture(operation.ProjectId, s.Directory, ct)).Token != s.Token)
            throw new InvalidOperationException("HEAD, refs, tracking, worktree или правила изменились. Нужен новый план; старое подтверждение не перенесено.");
        await projects.DemandIdleAsync(operation.ProjectId, s.Directory, ct);
        await ValidatePlan(operation, ct);
    }
    public static async Task Clean(string directory, string gitDirectory, CancellationToken ct)
    {
        foreach (var name in new[] { "rebase-merge", "rebase-apply", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "sequencer", "index.lock" })
        {
            var path = Path.Combine(gitDirectory, name); PluginGit.DemandPlain(path);
            if (File.Exists(path) || Directory.Exists(path)) throw new InvalidOperationException("Есть незавершённая Git-операция/lock: " + name + ". Auto-stash/reset/abort не выполняются.");
        }
        if (await Git(directory, ["status", "--porcelain=v2", "--untracked-files=all"], ct) != "")
            throw new InvalidOperationException("Есть staged/unstaged/untracked изменения. Выясните их происхождение и сохраните отдельно; автоматического stash/reset нет.");
    }
    public static async Task<string> Tracking(string directory, string branch, CancellationToken ct) =>
        await Config(directory, "branch." + branch[11..] + ".remote", ct) + "\0" + await Config(directory, "branch." + branch[11..] + ".merge", ct);
    private static async Task<string> Config(string directory, string key, CancellationToken ct)
    {
        var result = await PluginGit.Run(directory, ["config", "--local", "--get-all", key], ct);
        if (result.Code == 1 && result.Output == "") return "";
        if (result.Code != 0) throw new InvalidOperationException("Tracking не прочитан: " + result.Error);
        return result.Output.TrimEnd('\r', '\n');
    }
    public static async Task<bool> Ancestor(string directory, string a, string b, CancellationToken ct)
    {
        var result = await PluginGit.Run(directory, ["merge-base", "--is-ancestor", a, b], ct);
        return result.Code switch { 0 => true, 1 => false, _ => throw new InvalidOperationException("Не удалось проверить ancestry: " + result.Error) };
    }
    public static Task<string> Git(string directory, string[] args, CancellationToken ct) => PluginGit.Required(directory, args, ct);
    public static string? RebaseDirectory(RebaseSnapshot s)
    {
        var path = Path.Combine(s.GitDirectory, "rebase-merge"); PluginGit.DemandPlain(path);
        return Directory.Exists(path) ? path : null;
    }
    public static async Task OwnRebase(RebaseOperation op, CancellationToken ct)
    {
        var s = op.Snapshot!; var p = op.Plan!; var folder = RebaseDirectory(s) ?? throw new InvalidOperationException("Ожидаемый rebase-merge отсутствует. Повторный rebase запрещён.");
        foreach (var pair in new[] { ("orig-head", s.Head), ("head-name", s.Branch), ("onto", p.BaseSha) })
        {
            var file = Path.Combine(folder, pair.Item1); PluginGit.DemandPlain(file);
            if ((await File.ReadAllTextAsync(file, ct)).Trim() != pair.Item2) throw new InvalidOperationException("Rebase принадлежит другому плану. Продолжение запрещено.");
        }
        if (await Tracking(s.Directory, s.Branch, ct) != s.Tracking) throw new InvalidOperationException("Tracking изменился во время rebase.");
        if (await Git(s.Directory, ["rev-parse", "--verify", op.BackupRef!], ct) != s.Head) throw new InvalidOperationException("Резервная ссылка изменилась.");
    }
    public static async Task<string[]> Conflicts(RebaseOperation op, CancellationToken ct)
    {
        await OwnRebase(op, ct);
        var paths = Paths(await Git(op.Input.Directory, ["diff", "--name-only", "--diff-filter=U", "-z"], ct)).Distinct().ToArray();
        foreach (var path in paths) SafePath(path);
        return paths;
    }
    public static async Task<string> ConflictIndex(RebaseOperation op, string[] paths, CancellationToken ct) =>
        PluginGit.Digest(await Git(op.Input.Directory, ["ls-files", "--stage", "-z", "--", .. paths], ct));
    public static void TextConflict(string text)
    {
        if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r')))
            throw new InvalidOperationException("Бинарный или нетекстовый конфликт требует отдельного ручного разбора; отсутствие markers не разрешает continue.");
    }
    public static async Task CheckConflictFiles(RebaseOperation op, string[] paths, bool checkMarkers, CancellationToken ct)
    {
        foreach (var path in paths)
        {
            SafePath(path);
            var entries = Paths(await Git(op.Input.Directory, ["ls-files", "--stage", "-z", "--", path], ct));
            foreach (var entry in entries)
            {
                var separator = entry.IndexOf('\t');
                if (separator < 0 || entry[(separator + 1)..] != path) throw new InvalidOperationException("Состав index конфликта не подтверждён.");
                var fields = entry[..separator].Split(' ');
                if (fields.Length != 3 || fields[0] is not ("100644" or "100755") || !Sha(fields[1]))
                    throw new InvalidOperationException("Symlink/submodule или неизвестный mode конфликта требует ручного разбора: " + path);
                var size = await Git(op.Input.Directory, ["cat-file", "-s", fields[1]], ct);
                if (!long.TryParse(size, out var length) || length > 1024 * 1024) throw new InvalidOperationException("Blob конфликта больше 1 МиБ: " + path);
                // PluginGit has strict UTF-8 output; invalid encodings fail, never replace bytes.
                TextConflict(await Git(op.Input.Directory, ["cat-file", "blob", fields[1]], ct));
            }
            var full = Path.Combine(op.Input.Directory, path); PluginGit.DemandPlain(full);
            if (Directory.Exists(full)) throw new InvalidOperationException("Вместо конфликтного файла появился каталог: " + path);
            if (!File.Exists(full)) continue; // An explicit deletion is permitted within the pinned conflict paths.
            if (new FileInfo(full).Length > 1024 * 1024) throw new InvalidOperationException("Разрешённый файл больше 1 МиБ: " + path);
            var bytes = await File.ReadAllBytesAsync(full, ct);
            var text = new UTF8Encoding(false, true).GetString(bytes); TextConflict(text);
            if (checkMarkers && Regex.IsMatch(text, "(?m)^(<{7,}|={7,}|>{7,}|\\|{7,})(?:[ \\r]|$)"))
                throw new InvalidOperationException("В файле остались conflict markers: " + path);
        }
    }
    public static async Task<string> OutsideFingerprint(RebaseOperation op, string[] conflicts, CancellationToken ct)
    {
        var directory = op.Input.Directory;
        var other = Paths(await Git(directory, ["diff", "--name-only", "HEAD", "-z"], ct))
            .Union(Paths(await Git(directory, ["diff", "--cached", "--name-only", "HEAD", "-z"], ct))).Except(conflicts).Order().ToArray();
        var unstaged = other.Length == 0 ? "" : await Git(directory, ["diff", "--binary", "HEAD", "--", .. other], ct);
        var staged = other.Length == 0 ? "" : await Git(directory, ["diff", "--cached", "--binary", "HEAD", "--", .. other], ct);
        var untracked = await Git(directory, ["ls-files", "--others", "--exclude-standard", "-z"], ct);
        if (untracked.Length > 0) throw new InvalidOperationException("Во время разрешения появились untracked файлы. Нужен ручной разбор; они не добавлены.");
        return PluginGit.Digest(unstaged + "\0" + staged);
    }
    public static async Task<RebaseFinalEvidence> FinalEvidence(RebaseOperation op, CancellationToken ct)
    {
        var s = op.Snapshot!; var p = op.Plan!;
        await Clean(s.Directory, s.GitDirectory, ct);
        if (await Git(s.Directory, ["symbolic-ref", "HEAD"], ct) != s.Branch || await Tracking(s.Directory, s.Branch, ct) != s.Tracking)
            throw new InvalidOperationException("Ветка/tracking не совпадают с исходным состоянием.");
        var head = await Git(s.Directory, ["rev-parse", "HEAD"], ct);
        if (!await Ancestor(s.Directory, p.BaseSha, head, ct)) throw new InvalidOperationException("Новая база не входит в результат.");
        if (await Git(s.Directory, ["rev-parse", "--verify", op.BackupRef!], ct) != s.Head) throw new InvalidOperationException("Резервная ссылка не подтверждена.");
        var before = await Git(s.Directory, ["rev-list", "--count", p.OldBaseSha + ".." + s.Head], ct);
        var after = await Git(s.Directory, ["rev-list", "--count", p.BaseSha + ".." + head], ct);
        if (before != after) throw new InvalidOperationException("Изменилось число собственных коммитов. Результат требует проверки; успех не объявлен.");
        return new(head, await Git(s.Directory, ["range-diff", "--no-color", p.OldBaseSha + ".." + s.Head, p.BaseSha + ".." + head], ct),
            before, after, true, false, "Выполните разрешённые проверки проекта; range-diff не доказывает сохранение поведения.");
    }
}
