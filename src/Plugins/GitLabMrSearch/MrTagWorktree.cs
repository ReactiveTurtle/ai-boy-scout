using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

// Read the bounded Git registry metadata, but verify filesystem/Git identity only for the target.
internal sealed record MrTagWorktree(string Directory, string Branch, string? Head, string Common, string GitDirectory)
{
    private const string Heads = "refs/heads/";

    internal static async Task<MrTagWorktree> ReadAsync(string repository, string directory, string branch, CancellationToken token)
    {
        var registry = await PluginGit.Required(repository, ["worktree", "list", "--porcelain", "-z"], token);
        var head = RegisteredHead(registry, directory, Heads + branch);

        var projectLocation = await PluginGit.Required(repository, ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir"], token);
        var projectFields = projectLocation.Split('\n');
        if (projectFields.Length != 2 || !PluginGit.Same(projectFields[0].TrimEnd('\r'), repository)) throw Unavailable();
        var projectCommon = PluginGit.Address(projectFields[1].TrimEnd('\r'));
        var location = await PluginGit.Required(directory, ["rev-parse", "--path-format=absolute", "--show-toplevel", "--absolute-git-dir", "--git-common-dir"], token);
        var fields = location.Split('\n');
        if (fields.Length != 3 || PluginGit.Address(fields[0].TrimEnd('\r')) != directory) throw Unavailable();
        var gitDirectory = PluginGit.Address(fields[1].TrimEnd('\r'));
        var common = PluginGit.Address(fields[2].TrimEnd('\r'));
        if (!PluginGit.Same(projectCommon, common)) throw Unavailable();

        var reference = await PluginGit.Required(directory, ["symbolic-ref", "--quiet", "HEAD"], token);
        var revision = await PluginGit.Run(directory, ["rev-parse", "--verify", "--quiet", "HEAD"], token);
        if (reference != Heads + branch || revision.Error.Length != 0 ||
            (head is null ? revision.Code != 1 || revision.Output.Length != 0 : revision.Code != 0 || revision.Output.TrimEnd('\r', '\n') != head))
            throw Unavailable();
        return new(directory, reference[Heads.Length..], head, common, gitDirectory);
    }

    internal bool SameLocation(MrTagWorktree other) => Directory == other.Directory && Branch == other.Branch &&
        PluginGit.Same(Common, other.Common) && PluginGit.Same(GitDirectory, other.GitDirectory);

    private static string? RegisteredHead(string registry, string directory, string expectedRef)
    {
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
            var target = path.SequenceEqual(directory) || path.SequenceEqual(gitPath);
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
            if (found || !branch.SequenceEqual(expectedRef) || head.Length is not (40 or 64)) throw Unavailable();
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
