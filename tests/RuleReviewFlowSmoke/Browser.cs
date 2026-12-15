using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;

static class Browser
{
    public static async Task RunAsync(WebApplication app, Guid project, Guid task, string root, string phase)
    {
        var fixture = Path.Combine(root, "browser-" + phase + ".json");
        await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { origin = app.Urls.Single(), projectId = project, taskId = task, root, phase }));
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        start.ArgumentList.Add(Path.GetFullPath("tests/RuleReviewFlowSmoke/browser.cjs")); start.ArgumentList.Add(fixture);
        using var process = Process.Start(start) ?? throw new Exception("Cannot start browser scenario.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(true); throw; }
        if (process.ExitCode != 0) throw new Exception("Browser scenario failed: " + phase);
    }
}
