using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

internal static class CodeContextDiff
{
    public static async Task<(string State, string? Patch)> Read(string original, string current, CancellationToken token)
    {
        var folder = Path.Combine(Path.GetTempPath(), "opencode", "todograph-code-context", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder); var before = Path.Combine(folder, "before.txt"); var after = Path.Combine(folder, "after.txt");
        try
        {
            await File.WriteAllTextAsync(before, original, CodeText.Utf8, token);
            await File.WriteAllTextAsync(after, current, CodeText.Utf8, token);
            var diff = await PluginGit.Run(folder, ["-c", "diff.algorithm=myers", "diff", "--no-index", "--no-ext-diff", "--no-textconv", "--no-renames",
                "--unified=3", "--src-prefix=original/", "--dst-prefix=current/", "--", "before.txt", "after.txt"], token);
            if (diff.Code is not (0 or 1)) return ("Unavailable", null);
            return diff.Output.Length <= 12000 ? ("Ready", diff.Output) : ("Limited", null);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        { return ("Unavailable", null); }
        finally
        {
            if (File.Exists(before)) File.Delete(before);
            if (File.Exists(after)) File.Delete(after);
            Directory.Delete(folder);
        }
    }
}
