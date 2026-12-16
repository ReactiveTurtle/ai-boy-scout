using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Plugins.Host;

// Diagnostic only. Runs against the actual package in the existing OWN private fixture;
// never against the installed catalog or real native sessions. Does not weaken collection.
internal static class ReloadProbe
{
    internal static async Task RunAsync(WebApplication app, HttpClient http, string endpoint, string package,
        string mode, string output, CancellationToken token)
    {
        var rounds = int.TryParse(Environment.GetEnvironmentVariable("WISHES_RELOAD_ROUNDS"), out var requested) ? requested : 1;
        if (rounds is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(rounds));
        for (var round = 0; round < rounds; round++)
            await RoundAsync(app, http, endpoint, package, mode, output, round, token);
    }

    private static async Task RoundAsync(WebApplication app, HttpClient http, string endpoint, string package,
        string mode, string output, int round, CancellationToken token)
    {
        if (mode is "missing" or "binding")
        {
            using var response = await http.GetAsync(mode == "missing" ? endpoint + "/no-such-route" : endpoint + "?limit=not-an-integer", token);
            var expected = mode == "missing" ? System.Net.HttpStatusCode.NotFound : System.Net.HttpStatusCode.BadRequest;
            if (response.StatusCode != expected) throw new Exception("Expected rejection before the wishes handler");
            _ = await response.Content.ReadAsStringAsync(token);
        }
        if (mode == "invalid")
        {
            using var response = await http.GetAsync(endpoint + "?limit=0", token);
            if (response.StatusCode != System.Net.HttpStatusCode.BadRequest) throw new Exception("Expected input validation without CLI execution");
            _ = await response.Content.ReadAsStringAsync(token);
        }
        if (mode is "queue" or "session")
        {
            using var response = await http.GetAsync(endpoint, token);
            response.EnsureSuccessStatusCode(); _ = await response.Content.ReadAsStringAsync(token);
        }
        if (mode == "session")
        {
            using var response = await http.GetAsync(endpoint + "/1/session", token);
            response.EnsureSuccessStatusCode(); _ = await response.Content.ReadAsStringAsync(token);
        }
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        var published = false; string? failure = null; PluginRuntimeStatus? result = null;
        var manifestPath = Path.Combine(package, "plugin.json");
        var old = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath, token))!["version"]!.GetValue<string>();
        try
        {
            result = await runtime.ReloadAsync("wishes", old, async ct =>
            {
                published = true;
                var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath, ct))!;
                manifest["version"] = "1.0." + (99 + round);
                await File.WriteAllTextAsync(manifestPath, manifest.ToJsonString(), ct);
            }, TimeSpan.FromSeconds(20), token);
        }
        catch (InvalidOperationException error) { failure = error.Message; }
        var status = runtime.Read("wishes");
        var evidence = JsonSerializer.Serialize(new
        {
            diagnostic = true, mode, round, old, published, failure,
            runtime = status, retired = result?.RetiredGenerations, productionTouched = false
        });
        await File.WriteAllTextAsync(Path.Combine(output, "reload-probe-" + round + ".json"), evidence, token);
        await File.WriteAllTextAsync(Path.Combine(output, "reload-probe.json"), evidence, token);
        Console.WriteLine($"PROBE wishes reload/{mode}/{round}: published={published}; state={status?.State}; {failure}; evidence={output}");
        if (Environment.GetEnvironmentVariable("WISHES_REQUIRE_RELOAD") == "1" && (result?.State != "Running" || !published || failure is not null))
            throw new Exception("Required actual collection/reload did not pass; inspect reload-probe.json");
    }
}
