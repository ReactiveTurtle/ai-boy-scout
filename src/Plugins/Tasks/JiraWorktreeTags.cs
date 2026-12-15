using System.Text.RegularExpressions;

namespace TodoGraph.TasksPlugin;

internal sealed record JiraWorktreeTag(string Directory, string? Branch, string Key, string Url);
internal sealed record JiraWorktreeTagsView(Guid ProjectId, bool WindowsPaths, IReadOnlyList<JiraWorktreeTag> Links);

internal sealed class JiraWorktreeTags(JiraRegistry registry, TaskService tasks)
{
    private static readonly SemaphoreSlim Reads = new(2, 2);
    private static readonly Regex IssueKey = new(@"\A[A-Z][A-Z0-9_]{0,62}-[0-9]{1,18}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal async Task<JiraWorktreeTagsView> Read(Guid project, CancellationToken token)
    {
        if (!Reads.Wait(0, token)) throw new JiraReadFailure("TagsBusy", "Снимок Jira-связей занят.", 429);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(7));
            var (owner, _) = await tasks.FindCatalogOwner(project, deadline.Token);
            var windows = OperatingSystem.IsWindows();
            if (owner is not { } source) return new(project, windows, []);
            var links = registry.ReadGlobal(state =>
            {
                var result = new List<JiraWorktreeTag>();
                if (state.Monitor is not { Account: { } account } monitor || AccountUrl(account.BaseUrl) is not { } baseUrl) return result;
                foreach (var row in monitor.Items)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    if (row.Worktree is not { } link || link.ProjectId != project || link.PluginId != source.Id ||
                        DirectoryPath(link.Directory) is not { } path || row.Issue.Key is not { Length: <= 82 } key || !IssueKey.IsMatch(key)) continue;
                    if (Uri.TryCreate(baseUrl.AbsoluteUri.TrimEnd('/') + "/browse/" + key, UriKind.Absolute, out var browse) &&
                        browse.Scheme == baseUrl.Scheme && browse.IdnHost == baseUrl.IdnHost && browse.Port == baseUrl.Port && browse.UserInfo.Length == 0)
                        result.Add(new(path, link.Branch, key, browse.AbsoluteUri));
                }
                return result;
            });
            deadline.Token.ThrowIfCancellationRequested();
            return new(project, windows, links);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new JiraReadFailure("TagsTimeout", "Не удалось подтвердить снимок Jira-связей вовремя.", 503); }
        finally { Reads.Release(); }
    }

    private static Uri? AccountUrl(string? value)
    {
        // Use the pinned account, not editable connection settings or an issue-supplied URL.
        if (value is not { Length: <= 2048 } || !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\' || c == '?' || c == '#') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;
        var authority = value.AsSpan(8);
        var slash = authority.IndexOf('/');
        if (slash >= 0) authority = authority[..slash];
        return authority.Contains('@') ? null : uri;
    }

    private static string? DirectoryPath(string? value)
    {
        if (value is not { Length: > 0 and <= 4096 } || value.Any(char.IsControl) || !Path.IsPathFullyQualified(value)) return null;
        if (OperatingSystem.IsWindows())
        {
            var windowsPath = value.Replace('/', '\\');
            if (windowsPath.StartsWith(@"\\?\", StringComparison.Ordinal) || windowsPath.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        }
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }
}
