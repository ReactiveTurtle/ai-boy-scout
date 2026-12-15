using System.Diagnostics;
using ModuleContracts.Applications;

namespace IsolatedRuntimeFixture;

public sealed class FixtureLaunchEngine : IApplicationLaunchEngine
{
    public bool Supported => true;
    public bool SupportsPackageScripts => true;
    public Task<IManagedApplicationProcess> StartAsync(ApplicationProcessRequest request, CancellationToken token)
    {
        if (request.ScriptPath == "throw") throw new FixtureGuardException("Owned engine failure");
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 600" }) start.ArgumentList.Add(value);
        return Task.FromResult<IManagedApplicationProcess>(new FixtureProcess(Process.Start(start)!, request));
    }
    public Task<IManagedApplicationProcess> StartPackageScriptAsync(string pluginId, ApplicationProcessRequest request, CancellationToken token) => StartAsync(request, token);
}

internal sealed class FixtureProcess(Process process, ApplicationProcessRequest request) : IManagedApplicationProcess
{
    private readonly Guid id = Guid.NewGuid();
    private bool disposed;
    public ApplicationProcessSnapshot Read() => new(id, request.ProjectId, request.OwnerId, request.WorktreePath, process.Id,
        process.HasExited ? [] : [process.Id], process.HasExited ? process.ExitCode : null, process.HasExited ? "Exited" : "Running", [], [LocalState.Version]);
    public async Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token)
    {
        if (probe.Path == "/throw") throw new FixtureGuardException("Owned probe failure");
        if (probe.Path == "/hold")
        {
            await File.WriteAllTextAsync(Path.Combine(request.WorktreePath, "probe.entered"), "owned", token);
            while (!File.Exists(Path.Combine(request.WorktreePath, "probe.release"))) await Task.Delay(20, token);
        }
        return new(id, "http://127.0.0.1", "Passed", 200, null, DateTimeOffset.UtcNow);
    }
    public void Stop() { if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(); } }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        Stop(); process.Dispose();
        if (request.ScriptPath == "dispose-failure") throw new FixtureGuardException("Owned handle dispose failure");
    }
}
