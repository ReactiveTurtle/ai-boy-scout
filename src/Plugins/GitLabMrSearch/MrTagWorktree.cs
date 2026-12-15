using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

// Read the bounded Git registry metadata, but verify filesystem/Git identity only for the target.
internal sealed record MrTagWorktree(string Directory, string Branch, string? Head, string Common, string GitDirectory)
{
    private const string Heads = "refs/heads/";

    internal static Task<MrTagWorktree> ReadAsync(string repository, string directory, CancellationToken token) =>
        ReadCoreAsync(repository, directory, null, token);

    internal static Task<MrTagWorktree> ReadAsync(string repository, string directory, string branch, CancellationToken token) =>
        ReadCoreAsync(repository, directory, Heads + branch, token);

    private static async Task<MrTagWorktree> ReadCoreAsync(string repository, string directory, string? expectedRef, CancellationToken token)
    {
        var registry = await PluginGit.Required(repository, ["worktree", "list", "--porcelain", "-z"], token);
        var head = RegisteredHead(registry, directory, expectedRef, out var registeredRef);

        var projectLocation = await PluginGit.Required(repository, ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir"], token);
        var projectFields = projectLocation.Split('\n');
        if (projectFields.Length != 2 || !PluginGit.Same(projectFields[0].TrimEnd('\r'), repository)) throw Unavailable();
        var projectCommon = PluginGit.Address(projectFields[1].TrimEnd('\r'));
        // Verify all target identity fields in one process. A process per field is expensive
        // on Windows even for a tiny checkout; no status/untracked scan is needed here.
        var targetArguments = new[] { "rev-parse", "--path-format=absolute", "--show-toplevel", "--absolute-git-dir", "--git-common-dir" };
        var location = await PluginGit.Required(directory, head is null ? targetArguments : [.. targetArguments, "HEAD", "--symbolic-full-name", "HEAD"], token);
        var fields = location.Split('\n').Select(field => field.TrimEnd('\r')).ToArray();
        if (fields.Length != (head is null ? 3 : 5) || !PluginGit.Same(fields[0], directory)) throw Unavailable();
        var gitDirectory = PluginGit.Address(fields[1].TrimEnd('\r'));
        var common = PluginGit.Address(fields[2].TrimEnd('\r'));
        if (!PluginGit.Same(projectCommon, common)) throw Unavailable();

        if (head is null)
        {
            var reference = await PluginGit.Required(directory, ["symbolic-ref", "--quiet", "HEAD"], token);
            var revision = await PluginGit.Run(directory, ["rev-parse", "--verify", "--quiet", "HEAD"], token);
            if (reference != registeredRef || revision.Error.Length != 0 || revision.Code != 1 || revision.Output.Length != 0) throw Unavailable();
        }
        else if (fields[3] != head || fields[4] != registeredRef) throw Unavailable();
        return new(directory, registeredRef[Heads.Length..], head, common, gitDirectory);
    }

    internal bool SameLocation(MrTagWorktree other) => Directory == other.Directory && Branch == other.Branch &&
        PluginGit.Same(Common, other.Common) && PluginGit.Same(GitDirectory, other.GitDirectory);

    private static string? RegisteredHead(string registry, string directory, string? expectedRef, out string registeredRef)
    {
        registeredRef = "";
        var offset = 0;
        var gitPath = OperatingSystem.IsWindows() ? directory.Replace('\\', '/') : directory;
        var found = false;
        string? matchedHead = null;
        while (offset < registry.Length)
        {
            var first = Field(registry, offset, out offset);
            if (!first.StartsWith("worktree ", StringComparison.Ordinal)) throw Unavailable();
            var path = first["worktree ".Length..];
            // Git uses slash separators on Windows. Do not normalize or probe neighbor paths.
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var target = path.Equals(directory, comparison) || path.Equals(gitPath, comparison);
            ReadOnlySpan<char> head = default, branch = default;
            while (true)
            {
                var field = Field(registry, offset, out offset);
                if (field.IsEmpty) break;
                if (!target) continue;
                if (field.Length > 5 && field.StartsWith("HEAD ", StringComparison.Ordinal) && head.IsEmpty) head = field[5..];
                else if (field.Length > 7 && field.StartsWith("branch ", StringComparison.Ordinal) && branch.IsEmpty) branch = field[7..];
                // Detached, bare, prunable (with or without reason), and unknown fields fail closed.
                else if (!(field.SequenceEqual("locked") || field.StartsWith("locked ", StringComparison.Ordinal))) throw Unavailable();
            }
            if (!target) continue;
            if (found || !branch.StartsWith(Heads, StringComparison.Ordinal) || branch.Length == Heads.Length ||
                expectedRef is not null && !branch.SequenceEqual(expectedRef) || head.Length is not (40 or 64)) throw Unavailable();
            registeredRef = branch.ToString();
            matchedHead = head.ToString();
            if (!matchedHead.All(Uri.IsHexDigit)) throw Unavailable();
            found = true;
        }
        if (!found) throw Unavailable();
        return matchedHead!.All(c => c == '0') ? null : matchedHead;
    }

    private static ReadOnlySpan<char> Field(string registry, int offset, scoped out int next)
    {
        var end = registry.IndexOf('\0', offset);
        if (end < 0) throw Unavailable();
        next = end + 1;
        return registry.AsSpan(offset, end - offset);
    }

    private static InvalidOperationException Unavailable() =>
        new("Указанный worktree или ветка больше недоступны. Обновите список worktree.");
}
