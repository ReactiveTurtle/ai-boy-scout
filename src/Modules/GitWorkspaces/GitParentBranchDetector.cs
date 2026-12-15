namespace GitWorkspaces;

/// <summary>Conservative local-history heuristic, not a Git parent-branch property or permission.</summary>
internal static class GitParentBranchDetector
{
    private const int MaxRefs = 256, MaxBranchLog = 1024, MaxAllLog = 10000;
    private static readonly string[] RefArguments = ["for-each-ref", "--format=%(refname)%09%(objectname)%09%(symref)", "refs/heads/", "refs/remotes/"];
    private static string[] LogArguments(string branch) => ["reflog", "show", "--format=%H%x09%gs", "-n", (MaxBranchLog + 1).ToString(), branch, "--"];
    private static readonly string[] AllLogArguments = ["reflog", "show", "--all", "--format=%H%x09%gD", "-n", (MaxAllLog + 1).ToString(), "--"];
    internal sealed record Resolution(string State, string? Message, string? Reference, string? Tip, string? BaseCommit,
        string Method, string[] Candidates, string Branch, string Refs, string BranchLog, string? AllLog);
    private sealed record Reference(string Name, string Tip)
    {
        public string BranchName => Name.StartsWith("refs/heads/", StringComparison.Ordinal) ? Name[11..] : Name[13..][(Name[13..].IndexOf('/') + 1)..];
    }

    internal static async Task<Resolution> DetectAsync(string root, string head, CancellationToken token)
    {
        var branchRead = await Git(root, ["symbolic-ref", "--quiet", "HEAD"], token);
        if (branchRead.ExitCode == 1) return new("NoBranch", "HEAD отделён от ветки. Родительскую ветку нельзя однозначно определить по имени и её reflog.", null, null, null, "Unavailable", [], "", "", "", null);
        if (branchRead.ExitCode != 0) throw new InvalidOperationException("Cannot read branch.");
        var branch = branchRead.Output;
        var refs = await Required(root, RefArguments, token);
        var log = await Required(root, LogArguments(branch), token);
        string? allLog = null;
        Resolution Missing(string state, string message, string method, IEnumerable<Reference>? candidates = null) =>
            new(state, message, null, null, null, method, candidates?.Select(item => item.Name).ToArray() ?? [], branch, refs, log, allLog);
        var rows = Lines(refs);
        if (rows.Length > MaxRefs || Lines(log).Length > MaxBranchLog)
            return Missing("HistoryLimit", "История или список веток превышает лимит автоопределения. Неполная история не используется для выбора родителя.", "Unavailable");
        var currentName = branch[11..];
        var references = rows.Select(row => row.Split('\t')).Where(parts => parts.Length >= 2 && (parts.Length < 3 || parts[2].Length == 0))
            .Select(parts => new Reference(parts[0], parts[1])).Where(item => item.Name != branch && item.BranchName != currentName).ToArray();
        Reference[] Aliases(IEnumerable<Reference> values) => values.GroupBy(item => (item.BranchName, item.Tip))
            .Select(group => group.OrderBy(item => item.Name.StartsWith("refs/heads/", StringComparison.Ordinal) ? 0 : 1).ThenBy(item => item.Name, StringComparer.Ordinal).First()).ToArray();

        async Task<Resolution> Resolve(Reference candidate, string method)
        {
            var merge = await Git(root, ["merge-base", "--all", head, candidate.Tip], token);
            if (merge.ExitCode == 1) return Missing("NoCommonAncestor", "У HEAD и найденной родительской ветки нет доступного общего предка. Fetch не выполнялся.", method, [candidate]);
            if (merge.ExitCode != 0) throw new InvalidOperationException("Cannot read merge-base.");
            var bases = Lines(merge.Output);
            if (bases.Length != 1) return Missing("AmbiguousBase", "У HEAD и родительской ветки несколько merge bases. База не выбрана автоматически.", method, [candidate]);
            return new("Ready", null, candidate.Name, candidate.Tip, bases[0], method, [candidate.Name], branch, refs, log, allLog);
        }

        // Newest base-changing event wins. In particular an old creation source must not override a rebase.
        foreach (var row in Lines(log))
        {
            var fields = row.Split('\t', 2); if (fields.Length != 2) continue;
            var message = fields[1]; string? source = null; var method = "ReflogCreation";
            if (message.StartsWith("branch: Created from ", StringComparison.Ordinal)) source = message[21..];
            else if (message.StartsWith("rebase (finish): ", StringComparison.Ordinal) && message.LastIndexOf(" onto ", StringComparison.Ordinal) is var onto && onto >= 0)
            { source = message[(onto + 6)..]; method = "ReflogRebase"; }
            else if (message.StartsWith("reset: ", StringComparison.Ordinal) || message.StartsWith("branch: Reset to ", StringComparison.Ordinal)) break;
            if (source is null) continue;
            var named = references.Where(item => item.Name == source || item.Name == "refs/heads/" + source || item.Name == "refs/remotes/" + source).ToArray();
            if (named.Length == 1) return await Resolve(named[0], method);
            if (named.Length > 1) return Missing("AmbiguousParent", "Источник создания совпадает с несколькими ветками. Родитель не выбран.", method, named);
            // SHA/HEAD creation needs graph evidence; a vanished named source must not silently become main.
            if (source != "HEAD" && !(source.Length is 40 or 64 && source.All(char.IsAsciiHexDigit)))
                return Missing("MissingParent", "Указанная в reflog родительская ветка больше не доступна локально: " + source + ". Другая ветка не подставляется.", method);
            var anchor = source == "HEAD" ? fields[0] : source;
            if ((await Git(root, ["merge-base", "--is-ancestor", anchor, head], token)).ExitCode != 0) break;
            var exact = Aliases(references.Where(item => item.Tip == anchor));
            if (exact.Length == 1) return await Resolve(exact[0], method);
            if (exact.Length > 1) return Missing("AmbiguousParent", "На исходный коммит указывают несколько веток. Родитель неоднозначен.", method, exact);
            allLog = await Required(root, AllLogArguments, token);
            if (Lines(allLog).Length > MaxAllLog) return Missing("HistoryLimit", "Reflog превышает лимит автоопределения; неполная история не используется.", method);
            var names = Lines(allLog).Select(line => line.Split('\t', 2)).Where(parts => parts.Length == 2 && parts[0] == anchor)
                .Select(parts => parts[1].Split("@{", 2, StringSplitOptions.None)[0]).ToHashSet(StringComparer.Ordinal);
            var historical = Aliases(references.Where(item => names.Contains(item.Name)));
            if (historical.Length == 1) return await Resolve(historical[0], method);
            if (historical.Length > 1) return Missing("AmbiguousParent", "Исходный коммит встречается в истории нескольких веток. Родитель неоднозначен.", method, historical);
            break;
        }

        // Graph fallback: a unique nearest shared ancestor and a unique logical branch at it.
        // Descendants/aliases of HEAD are not parent evidence, nor is upstream configuration.
        var candidates = new List<(Reference Reference, string Base)>();
        foreach (var candidate in Aliases(references))
        {
            var merge = await Git(root, ["merge-base", "--all", head, candidate.Tip], token);
            if (merge.ExitCode == 1) continue;
            if (merge.ExitCode != 0) throw new InvalidOperationException("Cannot inspect branch graph.");
            var bases = Lines(merge.Output);
            if (bases.Length > 1) return Missing("AmbiguousBase", "Граф содержит несколько merge bases; родитель не определяется по неполному сравнению.", "CommitGraph", [candidate]);
            if (bases.Length == 1 && bases[0] != head) candidates.Add((candidate, bases[0]));
        }
        if (candidates.Count == 0) return Missing("UnknownParent", "По доступным reflog и графу родительская ветка не определена. HEAD^1, main и upstream не подставляются.", "CommitGraph");
        var nearest = Lines(await Required(root, ["merge-base", "--independent", .. candidates.Select(item => item.Base).Distinct(StringComparer.Ordinal)], token));
        var closest = candidates.Where(item => nearest.Contains(item.Base, StringComparer.Ordinal)).Select(item => item.Reference).ToArray();
        if (nearest.Length != 1 || closest.Length != 1) return Missing("AmbiguousParent", "Несколько веток имеют ближайшую общую историю с HEAD. Родитель не выбран автоматически.", "CommitGraph", closest);
        return await Resolve(closest[0], "CommitGraph");
    }

    internal static async Task<bool> StillCurrentAsync(string root, Resolution observed, CancellationToken token) =>
        (await Git(root, ["symbolic-ref", "--quiet", "HEAD"], token)).Output == observed.Branch &&
        await Required(root, RefArguments, token) == observed.Refs && await Required(root, LogArguments(observed.Branch), token) == observed.BranchLog &&
        (observed.AllLog is null || await Required(root, AllLogArguments, token) == observed.AllLog);

    private static string[] Lines(string value) => value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static Task<GitStatusReader.GitResult> Git(string root, string[] arguments, CancellationToken token) =>
        GitStatusReader.GitAsync(root, ["--no-replace-objects", .. arguments], token, 2 * 1024 * 1024);
    private static async Task<string> Required(string root, string[] arguments, CancellationToken token)
    {
        var result = await Git(root, arguments, token);
        if (result.ExitCode != 0) throw new InvalidOperationException("Cannot read local Git history.");
        return result.Output;
    }
}
