using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal static class NativeFixtureCleanup
{
    // Caller supplies only its known, freshly created test session. Explicitly close its pending checks
    // before deleting it, rather than depending on terminal-event delivery to every Inbox observer.
    public static async Task RunAsync(HttpClient client, string sessionId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var path = "api/session/" + Uri.EscapeDataString(sessionId);
        using var pending = await client.GetAsync(path + "/permission", timeout.Token);
        if (pending.StatusCode != HttpStatusCode.NotFound)
        {
            pending.EnsureSuccessStatusCode();
            var data = await pending.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
            foreach (var request in data.GetProperty("data").EnumerateArray())
            {
                if (request.GetProperty("sessionID").GetString() != sessionId) throw new Exception("Foreign request in test cleanup.");
                using var rejected = await client.PostAsJsonAsync(path + "/permission/" + Uri.EscapeDataString(request.GetProperty("id").GetString()!) + "/reply",
                    new { decision = "reject" }, timeout.Token);
                if (rejected.StatusCode != HttpStatusCode.NotFound) rejected.EnsureSuccessStatusCode();
            }
        }
        using var removed = await client.DeleteAsync(path, timeout.Token);
        if (removed.StatusCode != HttpStatusCode.NotFound) removed.EnsureSuccessStatusCode();
    }
}
