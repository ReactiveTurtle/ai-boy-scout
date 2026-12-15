using System.Text.RegularExpressions;
using TodoGraph.PluginSupport;
namespace TodoGraph.GitLabCommentsPlugin;
public sealed record MrCandidate(string Url, string Project, long ProjectId, long Iid, string Title, string State, string SourceBranch, string TargetBranch, bool? Draft);
public sealed record MrSearchView(string Directory, string Branch, string Token, string ConnectionRevision, IReadOnlyList<string> Projects, IReadOnlyList<MrCandidate> Candidates, string? Warning);

internal static class GitLabRemotes
{
    internal static async Task<string[]> RemoteProjects(string directory, GitLabAccess access, CancellationToken token)
    {
        var remotes = (await PluginGit.Required(directory, ["remote"], token)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var remote in remotes)
        {
            if (remote.StartsWith('-')) continue;
            var urls = await PluginGit.Required(directory, ["remote", "get-url", "--all", remote], token);
            foreach (var url in urls.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (RemoteProject(access, url) is { } path) result.Add(path);
        }
        if (result.Count > 10) throw new InvalidOperationException("Больше 10 GitLab-репозиториев в remote. Укажите URL нужного MR вручную.");
        return result.Order(StringComparer.Ordinal).ToArray();
    }

    public static string? RemoteProject(GitLabAccess access, string value)
    {
        if (access.Server is not { } server || value.Length > 4096 || value.Any(char.IsControl)) return null;
        string path;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "ssh")
        {
            if (!uri.Host.Equals(server.Host, StringComparison.OrdinalIgnoreCase) || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
            if (uri.Scheme == "ssh")
            {
                // SSH ports need not match HTTPS ports; credentials are never sent to SSH.
                if (uri.UserInfo.Contains(':')) return null;
                path = uri.AbsolutePath.TrimStart('/');
            }
            else
            {
                if (uri.Scheme != server.Scheme || !uri.Authority.Equals(server.Authority, StringComparison.OrdinalIgnoreCase) || uri.UserInfo.Length != 0 || !uri.AbsolutePath.StartsWith(server.AbsolutePath, StringComparison.Ordinal)) return null;
                path = uri.AbsolutePath[server.AbsolutePath.Length..];
            }
        }
        else
        {
            var match = Regex.Match(value, @"^(?:[^@/:\s]+@)?([^/:\s]+):(.+)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (!match.Success || !match.Groups[1].Value.Equals(server.Host, StringComparison.OrdinalIgnoreCase)) return null;
            path = match.Groups[2].Value;
        }
        if (path.EndsWith(".git", StringComparison.Ordinal)) path = path[..^4];
        var parts = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (parts.Length < 2 || parts.Any(part => part is "" or "." or ".." || part.Any(ch => char.IsControl(ch) || "/\\?#%".Contains(ch)))) return null;
        // Reuse the configured-origin and canonical project-path validation, without network I/O.
        try { return access.Address(new Uri(server, string.Join('/', parts.Select(Uri.EscapeDataString)) + "/-/merge_requests/1").AbsoluteUri).Project; }
        catch (ArgumentException) { return null; }
    }
}

