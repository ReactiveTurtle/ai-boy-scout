using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SessionManagement.OpenCode;

internal static class NativePaginationCheck
{
    public static async Task RunAsync(string root, CancellationToken token)
    {
        const string cursor = "next/+?=& страница";
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var source = builder.Build();
        source.MapGet("/api/info", () => Results.Ok(new { version = "2.2.7", pid = 4242 }));
        var requests = 0;
        source.MapGet("/api/session/ses_pagination/message", (HttpRequest request) =>
        {
            requests++;
            if (request.Query["limit"] != "2") return Results.BadRequest();
            if (!request.Query.ContainsKey("cursor"))
                return request.Query["order"] == "asc"
                    ? Results.Ok(new { data = new[] { new { id = "msg_1" }, new { id = "msg_2" } }, cursor = new { next = cursor } })
                    : Results.BadRequest();
            // Native cursor and explicit ordering are mutually exclusive; preserve opaque cursor bytes.
            return !request.Query.ContainsKey("order") && request.Query["cursor"] == cursor
                ? Results.Ok(new { data = new[] { new { id = "msg_3" } }, cursor = new { } })
                : Results.BadRequest();
        });
        await source.StartAsync(token);
        var state = Path.Combine(root, "pagination-state");
        Directory.CreateDirectory(Path.Combine(state, "opencode"));
        await File.WriteAllTextAsync(Path.Combine(state, "opencode", "service.json"),
            JsonSerializer.Serialize(new { id = "pagination", version = "2.2.7", pid = 4242, url = source.Urls.Single() }), token);
        // Only this test process's discovery path changes; never replace the user's shared registration.
        var previous = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", state);
            var backend = new NativeSessionBackend();
            var first = (await backend.ReadMessagesAsync("ses_pagination", 2, null, token))!;
            var second = (await backend.ReadMessagesAsync("ses_pagination", 2, first["cursor"]!["next"]!.GetValue<string>(), token))!;
            var ids = first["data"]!.AsArray().Concat(second["data"]!.AsArray()).Select(item => item!["id"]!.GetValue<string>());
            if (!ids.SequenceEqual(new[] { "msg_1", "msg_2", "msg_3" }) || requests != 2 || second["cursor"]!.AsObject().Count != 0)
                throw new Exception("Native message pagination lost, duplicated or reordered messages.");
            Console.WriteLine("PASS: actual native backend HTTP pagination: ascending initial page, cursor-only continuation, opaque cursor roundtrip; all messages exactly once.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", previous);
            await source.StopAsync(CancellationToken.None);
        }
    }
}
