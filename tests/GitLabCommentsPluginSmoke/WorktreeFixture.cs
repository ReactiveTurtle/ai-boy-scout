using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

internal static class WorktreeFixture
{
    public static async Task PrepareAsync(string root, CancellationToken token)
    {
        await Git(root, token, "init", "--initial-branch=feature/review");
        await Git(root, token, "config", "user.name", "GitLab worktree fixture");
        await Git(root, token, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "fixture.txt"), "fixture baseline\n", token);
        await Git(root, token, "add", "."); await Git(root, token, "commit", "-m", "fixture baseline");
        if (!string.IsNullOrWhiteSpace(await Git(root, token, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/review"))) throw new Exception("Fixture branch unexpectedly has upstream");
    }
    public static async Task<object> SubscribeBody(HttpClient client, Guid projectId, string directory, string url, CancellationToken token)
    {
        using var response = await client.GetAsync($"/api/plugins/gitlab-comments/projects/{projectId}/worktree?directory=" + Uri.EscapeDataString(directory), token);
        response.EnsureSuccessStatusCode(); var view = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        return new { mergeRequestUrl = url, directory, expectedWorktreeToken = view.GetProperty("token").GetString(), expectedWorktreeRevision = view.GetProperty("revision").GetString() };
    }
    public static async Task<string> Revision(HttpClient client, Guid projectId, string directory, CancellationToken token)
    {
        var view = await client.GetFromJsonAsync<JsonElement>($"/api/plugins/gitlab-comments/projects/{projectId}/worktree?directory=" + Uri.EscapeDataString(directory), token);
        return view.GetProperty("revision").GetString()!;
    }
    public static async Task<string> Git(string directory, CancellationToken token, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(token); var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token); var text = await output;
        if (process.ExitCode != 0) throw new Exception("Isolated Git fixture failed: " + await error); await error;
        return text;
    }
}
