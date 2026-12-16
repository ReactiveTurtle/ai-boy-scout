namespace TodoGraph.TasksPlugin;

internal sealed record JiraMrLinks(IReadOnlyList<string> Urls, DateTimeOffset ObservedAt);

internal sealed partial class JiraSource
{
    internal Task<JiraMrLinks> MergeRequests(Guid? project, JiraAccount expected, string id, CancellationToken token)
    {
        if (!IssueId(id)) throw new ArgumentException("Нужен числовой ID сохранённой задачи Jira.");
        return ReadTasks(project, async (credentials, cancellation) =>
        {
            await PinnedAccount(credentials, expected, cancellation);
            using var data = await Get(credentials, $"/rest/api/2/issue/{id}/remotelink", 256 * 1024, cancellation, System.Text.Json.JsonValueKind.Array);
            if (data.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array || data.RootElement.GetArrayLength() > 200) throw TasksShape();
            var urls = new List<string>();
            foreach (var link in data.RootElement.EnumerateArray())
            {
                if (!link.TryGetProperty("object", out var obj) || !obj.TryGetProperty("url", out var value) || value.ValueKind != System.Text.Json.JsonValueKind.String) throw TasksShape();
                var text = value.GetString();
                if (text is null || text.Length > 4096) throw TasksShape();
                // Shape filter only. The discovered GitLab owner enforces the configured origin.
                if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
                    !uri.AbsolutePath.Contains("/-/merge_requests/", StringComparison.Ordinal)) continue;
                var canonical = new UriBuilder(uri) { Fragment = "" }.Uri.AbsoluteUri;
                if (!urls.Contains(canonical, StringComparer.Ordinal)) urls.Add(canonical);
            }
            if (settings.Capture(project) != credentials) throw AccountChanged();
            return new JiraMrLinks(urls, DateTimeOffset.UtcNow);
        }, token);
    }
}
