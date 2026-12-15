using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;

static class Browser
{
    public static async Task RunAsync(WebApplication app, Guid project, string root)
    {
        var fixture = Path.Combine(root, "browser-fixture.json");
        await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { origin = app.Urls.Single(), projectId = project, root }));
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        start.ArgumentList.Add(Path.GetFullPath("tests/RuleCollectionSmoke/browser.cjs")); start.ArgumentList.Add(fixture);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var worker = app.Services.GetRequiredService<RuleCollectionWorker>();
        var pump = Task.Run(async () =>
        {
            try { while (!timeout.IsCancellationRequested) { await worker.ProcessPendingAsync(timeout.Token); await Task.Delay(100, timeout.Token); } }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        });
        using var process = Process.Start(start) ?? throw new Exception("Cannot start Chrome scenario.");
        try { await process.WaitForExitAsync(timeout.Token); if (process.ExitCode != 0) throw new Exception("Visible Chrome collector scenario failed."); }
        catch (OperationCanceledException) { process.Kill(true); throw; }
        finally { timeout.Cancel(); await pump; }
    }
}
