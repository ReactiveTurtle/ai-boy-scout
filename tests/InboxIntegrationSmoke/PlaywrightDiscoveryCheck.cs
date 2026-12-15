using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions.Transport;

// Integration check of OpenCode's tool catalog only. No browser/UI/ServiceManagement test runs.
internal static class PlaywrightDiscoveryCheck
{
    public static async Task RunAsync(string root, IServiceProvider services, string sourceSessionId, CancellationToken token)
    {
        using var native = await services.GetRequiredService<ISessionTransport>().ConnectAsync(token);
        var source = await native.Client.GetFromJsonAsync<JsonElement>("api/session/" + Uri.EscapeDataString(sourceSessionId), token);
        var info = source.GetProperty("data");
        var location = info.GetProperty("location");
        var directory = location.GetProperty("directory").GetString()!;
        var mcp = await native.Client.GetFromJsonAsync<JsonElement>("api/mcp?location[directory]=" + Uri.EscapeDataString(directory), token);
        if (!mcp.GetProperty("data").EnumerateArray().Any(server => server.GetProperty("name").GetString() == "tl_browser_playwright" &&
                server.GetProperty("status").GetProperty("status").GetString() == "connected"))
            throw new Exception("Source session Location has no connected Playwright MCP; no probe or connection created.");
        using var created = await native.Client.PostAsJsonAsync("api/session", new { title = "Own MCP catalog probe — no browser calls", location,
            model = info.GetProperty("model"), permissions = new[] {
                new { action = "*", resource = "*", effect = "deny" },
                new { action = "execute", resource = "*", effect = "allow" },
                // Ask keeps schemas discoverable, but any accidental real browser tool call stops before execution.
                new { action = "tl_browser_playwright_*", resource = "*", effect = "ask" } } }, token);
        created.EnsureSuccessStatusCode();
        var probe = (await created.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("data").GetProperty("id").GetString()!;
        try
        {
            using var sent = await native.Client.PostAsJsonAsync("api/session/" + Uri.EscapeDataString(probe) + "/prompt", new {
                text = "This is a tool-CATALOG discovery check, NOT browser testing. Call execute exactly once with: return search({namespace:'tl_browser_playwright',limit:100}); . Do not call any discovered tool, do not open a browser, do not use shell, files or another session. Then finish with a short plain report of the actual search item count.",
                delivery = "queue", resume = true }, token);
            sent.EnsureSuccessStatusCode();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var messages = await native.Client.GetFromJsonAsync<JsonElement>("api/session/" + Uri.EscapeDataString(probe) + "/message?limit=20&order=desc", token);
                var rows = messages.GetProperty("data").EnumerateArray().ToArray();
                foreach (var part in rows.Where(message => message.TryGetProperty("content", out _)).SelectMany(message => message.GetProperty("content").EnumerateArray()))
                {
                    if (part.GetProperty("type").GetString() != "tool") continue;
                    if (part.GetProperty("name").GetString() != "execute") throw new Exception("Probe attempted a non-discovery tool; no approval granted.");
                    var state = part.GetProperty("state");
                    if (state.GetProperty("status").GetString() != "completed") continue;
                    var code = state.GetProperty("input").GetProperty("code").GetString()!;
                    if (!code.Contains("search(", StringComparison.Ordinal) || !code.Contains("tl_browser_playwright", StringComparison.Ordinal))
                        throw new Exception("Probe did not use the requested catalog lookup.");
                    foreach (var output in state.GetProperty("content").EnumerateArray().Where(item => item.GetProperty("type").GetString() == "text"))
                    {
                        using var result = JsonDocument.Parse(output.GetProperty("text").GetString()!);
                        var paths = result.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("path").GetString()!).ToArray();
                        if (paths.Length == 0 || paths.Any(path => !path.StartsWith("tools.tl_browser_playwright.", StringComparison.Ordinal)))
                            throw new Exception("Native catalog did not return Playwright tool schemas.");
                        await File.WriteAllTextAsync(Path.Combine(root, "mcp-discovery.json"), JsonSerializer.Serialize(new { status = "PASS", sourceSessionId,
                            directory, probeSessionId = probe, paths, browserToolCalls = 0, sourceSessionMutations = 0 }), token);
                        Console.WriteLine("PASS: actual Code Mode search returned " + paths.Length + " Playwright tools in the source session Location; no browser tools called, no source-session changes.");
                        Console.WriteLine("Evidence: " + root);
                        return;
                    }
                }
                if (rows.Any(message => message.GetProperty("type").GetString() == "idle")) throw new Exception("Probe completed without a native catalog result.");
                await Task.Delay(300, token);
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var interrupted = await native.Client.PostAsJsonAsync("api/session/" + Uri.EscapeDataString(probe) + "/interrupt", new { resume = false }, cleanup.Token);
            interrupted.EnsureSuccessStatusCode();
            await NativeFixtureCleanup.RunAsync(native.Client, probe);
        }
    }
}
