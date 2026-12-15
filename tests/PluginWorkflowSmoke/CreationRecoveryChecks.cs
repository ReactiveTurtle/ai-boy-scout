using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;

internal static class CreationRecoveryChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static async Task RunAsync(string output, string root, Guid projectId, HttpClient http, CancellationToken token)
    {
        var endpoint = $"/api/plugins/git-worktrees/projects/{projectId}";
        var fixture = await SeedAsync(output, root, projectId, "api-recovery", token); var before = await File.ReadAllTextAsync(fixture.Receipt, token);
        var status = await http.GetFromJsonAsync<JsonElement>(endpoint + $"/creations/{fixture.RequestId}", token);
        Check(status.GetProperty("canRecover").GetBoolean(), "Seeded original creation must offer recovery");
        using (var foreign = new HttpRequestMessage(HttpMethod.Post, endpoint + $"/creations/{fixture.RequestId}/recover") { Content = JsonContent.Create(new { requestId = Guid.NewGuid() }) })
        { foreign.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Foreign origin recovery admitted"); }
        var recoveryId = Guid.NewGuid();
        using (var response = await http.PostAsJsonAsync(endpoint + $"/creations/{fixture.RequestId}/recover", new { requestId = recoveryId }, token)) Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
        using (var response = await http.PostAsJsonAsync(endpoint + "/create-ai", fixture.Body, token))
        { var receipt = await response.Content.ReadFromJsonAsync<JsonElement>(token); Check(response.IsSuccessStatusCode && receipt.GetProperty("result").GetProperty("recovered").GetBoolean(), "Original AI replay did not adopt module completion"); }
        Check(before == await File.ReadAllTextAsync(fixture.Receipt, token), "Original Unknown receipt overwritten");
        Check(await Git(fixture.Directory, "rev-parse", "HEAD") == fixture.Head && await Git(root, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/api-recovery") == "", "Recovery changed SHA/tracking");
        using (var replay = await http.PostAsJsonAsync(endpoint + $"/creations/{fixture.RequestId}/recover", new { requestId = recoveryId }, token)) Check(replay.IsSuccessStatusCode, "Recovery receipt replay failed");
        Console.WriteLine("PASS recovery HTTP: original AI replay resolves durable completion; original Unknown file unchanged, origin and SHA/tracking protected");
    }
    internal static async Task<Fixture> SeedAsync(string output, string root, Guid projectId, string name, CancellationToken token)
    {
            var id = Guid.NewGuid(); var requestId = Guid.NewGuid(); var head = await Git(root, "rev-parse", "HEAD");
            var common = Path.GetFullPath(await Git(root, "rev-parse", "--path-format=absolute", "--git-common-dir"));
            var directory = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-worktrees", name);
            var branch = "feature/" + name; await Git(root, "-c", "branch.autoSetupMerge=false", "branch", "--no-track", branch, head);
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(output, "test.db") }.ToString()); await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO git_workspace_creations (Id,RepositoryKey,ConsumerReference,RequestId,Branch,DirectoryName,WorktreePath,WorktreeKey,StartCommit,State,Message,RecordedAt,ConfirmedAt) VALUES ($id,$repo,$consumer,$request,$branch,$name,$path,$key,$head,'Uncertain','Fixture original checkout failed',$at,NULL)";
            foreach (var (key, value) in new (string, object)[] { ("$id", id.ToString().ToUpperInvariant()), ("$repo", OperatingSystem.IsWindows() ? common.ToUpperInvariant() : common), ("$consumer", "todograph:repository:" + projectId.ToString("N")), ("$request", requestId.ToString().ToUpperInvariant()), ("$branch", branch), ("$name", name), ("$path", directory), ("$key", OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory), ("$head", head), ("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) }) command.Parameters.AddWithValue(key, value);
            await command.ExecuteNonQueryAsync(token);
            object body = new { requestId, description = "Восстановить исходное создание " + name, model = "fixture/commit-message", variant = (string?)null, previousRequestId = (Guid?)null };
            var receipt = Path.Combine(common, "todograph-plugin-receipts", "git-worktrees", projectId.ToString("N"), requestId.ToString("N") + ".json"); Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
            await File.WriteAllTextAsync(receipt, JsonSerializer.Serialize(new { requestId, payload = JsonSerializer.Serialize(body, Json), state = "Unknown", message = "Fixture original checkout failed", result = (object?)null }, Json), token);
            return new(requestId, head, directory, receipt, body);
    }
    internal sealed record Fixture(Guid RequestId, string Head, string Directory, string Receipt, object Body);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task<string> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-c", "core.longpaths=true" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception(await error); return (await output).Trim();
    }
}
