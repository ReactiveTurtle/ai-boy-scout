using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

static class RangeBrowserChecks
{
    public static readonly TaskCompletionSource Later = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static readonly TaskCompletionSource First = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static void MapEndpoints(WebApplication app)
    {
        app.MapPost("/fixture/range-release-later", () => { Later.TrySetResult(); return Results.Ok(); });
        app.MapPost("/fixture/range-release-first", () => { First.TrySetResult(); return Results.Ok(); });
    }
    public static async Task RunAsync(string origin, Guid project, Guid task, long paused, long parallel, string root, CancellationToken token)
    {
        var fixture = Path.Combine(root, "range-browser-fixture.json");
        await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { url = origin + $"/projects/{project}/tasks/{task}", pausedId = paused, parallelId = parallel, output = root }), token);
        var start = new ProcessStartInfo("node") { UseShellExecute = false }; start.ArgumentList.Add("tests/TaskAnalystSmoke/range-browser.cjs"); start.ArgumentList.Add(fixture);
        using var child = Process.Start(start)!;
        try { await child.WaitForExitAsync(token); if (child.ExitCode != 0) throw new Exception("Visible Chrome range consumer scenario failed."); }
        finally { Later.TrySetResult(); First.TrySetResult(); if (!child.HasExited) child.Kill(entireProcessTree: true); }
    }
}
