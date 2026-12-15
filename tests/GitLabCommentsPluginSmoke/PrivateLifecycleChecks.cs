using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Plugins.Host;

internal static class PrivateLifecycleChecks
{
    internal static async Task RunAsync(WebApplication app, HttpClient http, string packages, Guid projectId, string output, CancellationToken token)
    {
        const string id = "gitlab-comments";
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        if (runtime.Read(id) is null) throw new Exception("GitLab private lifecycle suite requires the actual isolated package");
        var path = Path.Combine(packages, id, "plugin.json"); var manifest = JsonNode.Parse(await File.ReadAllTextAsync(path, token))!.AsObject();
        var expected = manifest["version"]!.GetValue<string>(); var original = Version.Parse(expected);
        for (var round = 1; round <= 6; round++)
        {
            var next = new Version(original.Major, original.Minor + round, 0).ToString();
            var state = await runtime.ReloadAsync(id, expected, _ => { manifest["version"] = next; File.WriteAllText(path, manifest.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
            if (state.RetiredGenerations != round) throw new Exception("GitLab workflow/JSON/worker callbacks retained a private generation");
            using var response = await http.GetAsync($"/api/plugins/{id}/projects/{projectId}/subscriptions", token);
            if (!response.IsSuccessStatusCode) throw new Exception("GitLab history unavailable after actual reload: " + await response.Content.ReadAsStringAsync(token));
            expected = next;
        }
        await File.WriteAllTextAsync(Path.Combine(output, "private-lifecycle.json"), JsonSerializer.Serialize(new { passed = true, collectedGenerations = 6, afterActualWorkflow = true, userPackagesChanged = false }), token);
    }
}
