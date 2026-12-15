using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TodoGraph.Api.OpenCode;

public sealed partial class OpenCodeSessionClient
{
    public Task DeleteSessionTreeAsync(string sessionId, string projectDirectory, CancellationToken cancellationToken) =>
        DeleteSessionTreeAsync(sessionId, projectDirectory, new HashSet<string>(StringComparer.Ordinal), cancellationToken);

    private async Task DeleteSessionTreeAsync(string sessionId, string directory, HashSet<string> visited,
        CancellationToken cancellationToken)
    {
        if (!visited.Add(sessionId)) throw new InvalidOperationException("OpenCode returned a cycle in the session tree.");
        var uri = $"session/{Uri.EscapeDataString(sessionId)}?directory={Uri.EscapeDataString(directory)}";
        using (var response = await client.GetAsync(
            $"session/{Uri.EscapeDataString(sessionId)}/children?directory={Uri.EscapeDataString(directory)}", cancellationToken))
        {
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken),
                    cancellationToken: cancellationToken);
                foreach (var child in document.RootElement.EnumerateArray())
                {
                    if (RequiredString(child, "parentID") != sessionId)
                        throw new InvalidOperationException("OpenCode returned a child belonging to another session.");
                    await DeleteSessionTreeAsync(RequiredString(child, "id"), RequiredString(child, "directory"), visited, cancellationToken);
                }
            }
        }
        using var deleted = await client.DeleteAsync(uri, cancellationToken);
        if (deleted.StatusCode == HttpStatusCode.NotFound) return;
        deleted.EnsureSuccessStatusCode();
        if (!await deleted.Content.ReadFromJsonAsync<bool>(cancellationToken))
            throw new InvalidOperationException("OpenCode did not confirm session deletion.");
    }

    public async Task DeleteReviewSessionsAsync(Guid projectTaskId, string projectDirectory, CancellationToken cancellationToken)
    {
        var prefix = ReviewSessionTitlePrefix(projectTaskId);
        // Search is task-specific. Request all matches so another directory or a 100-chat default cannot hide owned chats.
        // Do not send `path`: OpenCode's portable session path differs from an absolute Windows directory.
        var uri = $"session?directory={Uri.EscapeDataString(projectDirectory)}" +
            $"&search={Uri.EscapeDataString(prefix)}&limit={int.MaxValue}";
        using var response = await client.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        foreach (var session in document.RootElement.EnumerateArray())
        {
            if (RequiredString(session, "title").StartsWith(prefix, StringComparison.Ordinal) &&
                string.Equals(Path.GetFullPath(RequiredString(session, "directory")), Path.GetFullPath(projectDirectory),
                    StringComparison.OrdinalIgnoreCase))
                await DeleteSessionTreeAsync(RequiredString(session, "id"), projectDirectory, cancellationToken);
        }
    }
}
