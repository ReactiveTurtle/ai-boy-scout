using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModuleContracts.Applications;
using TodoGraph.Plugins.Host;

internal static class PackageScriptChecks
{
    internal const string PluginId = "checks-fixture";
    internal const string DependencyId = "checks-helper";

    internal static async Task PrepareAsync(string packages, Guid projectId, CancellationToken token)
    {
        var package = Path.Combine(packages, PluginId); Directory.CreateDirectory(Path.Combine(package, "scripts"));
        var helper = Path.Combine(packages, DependencyId); Directory.CreateDirectory(helper);
        await File.WriteAllTextAsync(Path.Combine(helper, "plugin.json"), JsonSerializer.Serialize(new { id = DependencyId, name = "Owned helper", version = "1.0.0", apiVersion = 1, contributions = Array.Empty<object>() }), token);
        await File.WriteAllTextAsync(Path.Combine(package, "plugin.json"), JsonSerializer.Serialize(new { id = PluginId, name = "Owned package checks", version = "1.0.0", apiVersion = 1,
            contributions = Array.Empty<object>(), dependencies = new[] { "application-launch", DependencyId } }), token);
        await File.WriteAllTextAsync(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId }), token);
        await File.WriteAllTextAsync(Path.Combine(package, "scripts", "check.ps1"), "& node.exe (Join-Path $PSScriptRoot 'check.mjs')\n", token);
        await File.WriteAllTextAsync(Path.Combine(package, "scripts", "check.mjs"), """
            import net from 'node:net';
            import { spawn } from 'node:child_process';
            console.log(`package:${process.env.TODOGRAPH_PLUGIN_ID}:${process.env.TODOGRAPH_PROJECT_ID}:${process.env.TODOGRAPH_TASK_ID}:${process.cwd()}`);
            if (process.env.PACKAGE_MODE === 'fail') process.exit(19);
            if (process.env.PACKAGE_MODE === 'detach') {
              const child = spawn(process.execPath, [process.argv[1]], { detached: true, stdio: 'ignore', env: { ...process.env, PACKAGE_MODE: 'hold' } });
              child.unref(); process.exit(0);
            }
            if (process.env.PACKAGE_MODE === 'hold') net.createServer().listen(Number(process.env.PACKAGE_PORT), '127.0.0.1');
            """, token);
    }

    internal static async Task<int> RunAsync(IApplicationLaunchEngine engine, ApplicationProcessRequest legacyRequest, Settings settings,
        string packages, string foreign, Guid foreignProjectId, CancellationToken token)
    {
        Check(engine.SupportsPackageScripts, "New engine does not advertise installed package scripts");
        var request = legacyRequest with { ScriptPath = "scripts/check.ps1", Ports = [], Environment = new Dictionary<string, string> { ["TODOGRAPH_PLUGIN_ID"] = "forged" } };
        await Refuses(() => engine.StartAsync(request, token), "legacy route cannot silently execute package scripts");
        await Refuses(() => engine.StartPackageScriptAsync("uninstalled-source", request, token), "unknown/source package");
        await Refuses(() => engine.StartPackageScriptAsync(PluginId, request with { ProjectId = foreignProjectId, WorktreePath = foreign }, token), "foreign project package ownership");
        await Refuses(() => engine.StartPackageScriptAsync(PluginId, request with { WorktreePath = foreign }, token), "foreign worktree");
        foreach (var path in new[] { "../application-launch/plugin.json", "scripts\\check.ps1", Path.Combine(packages, PluginId, "scripts", "check.ps1"), "scripts/check.mjs", "scripts/missing.ps1", "scripts/check.ps1:stream" })
            await Refuses(() => engine.StartPackageScriptAsync(PluginId, request with { ScriptPath = path }, token), "invalid package script: " + path);
        foreach (var id in new[] { PluginId, DependencyId })
        {
            settings.DisabledPackages.Add(id);
            await Refuses(() => engine.StartPackageScriptAsync(PluginId, request, token), "disabled package/dependency: " + id);
            settings.DisabledPackages.Remove(id);
        }
        settings.Disabled.Add(request.ProjectId);
        await Refuses(() => engine.StartPackageScriptAsync(PluginId, request, token), "disabled engine"); settings.Disabled.Clear();
        var junction = Path.Combine(packages, PluginId, "linked");
        var link = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", junction, Path.Combine(packages, PluginId, "scripts") }) link.ArgumentList.Add(arg);
        using (var process = Process.Start(link)!) { var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token); await stdout; Check(process.ExitCode == 0, await stderr); }
        try { await Refuses(() => engine.StartPackageScriptAsync(PluginId, request with { ScriptPath = "linked/check.ps1" }, token), "package junction"); }
        finally { Directory.Delete(junction); } // Only the owned junction, never its target.

        IApplicationLaunchEngine oldEngine = new OldEngine();
        Check(!oldEngine.SupportsPackageScripts, "Old engine must not advertise package execution");
        try { using var unexpected = await oldEngine.StartPackageScriptAsync(PluginId, request, token); throw new Exception("Old engine accepted package path"); }
        catch (NotSupportedException) { Check(((OldEngine)oldEngine).Starts == 0, "Unsupported package route fell back to a project script"); }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { using var unexpected = await engine.StartPackageScriptAsync(PluginId, request, cancelled.Token); throw new Exception("Cancelled start executed"); }
            catch (OperationCanceledException) { }
        }
        using (var passed = await engine.StartPackageScriptAsync(PluginId, request, token))
        {
            await Until(() => passed.Read().Output.Any(line => line.Contains($"package:{PluginId}:{request.ProjectId}:{request.OwnerId}:{request.WorktreePath}", StringComparison.OrdinalIgnoreCase)), token);
            await Until(() => passed.Read().ExitCode is not null && passed.Read().ProcessIds.Length == 0, token);
            Check(passed.Read().ExitCode == 0 && passed.Read().State == "Exited", "Package script success/identity/cwd lost");
        }
        using (var failed = await engine.StartPackageScriptAsync(PluginId, request with { Environment = new Dictionary<string, string> { ["PACKAGE_MODE"] = "fail" } }, token))
        {
            await Until(() => failed.Read().ExitCode is not null && failed.Read().ProcessIds.Length == 0, token);
            Check(failed.Read().ExitCode == 19 && failed.Read().State == "Failed", "Package exit code lost");
        }
        var port = FreePort();
        ApplicationProcessRequest Held() => request with { Ports = [port], Environment = new Dictionary<string, string> { ["PACKAGE_MODE"] = "detach", ["PACKAGE_PORT"] = port.ToString() } };
        using (var held = await engine.StartPackageScriptAsync(PluginId, Held(), token))
        {
            await Until(() => held.Read().ExitCode == 0 && held.Read().Ports.Single().State == "Owned", token);
            settings.DisabledPackages.Add(PluginId);
            await Refuses(() => engine.StartPackageScriptAsync(PluginId, request, token), "disable stops new package starts");
            held.Stop(); await Until(() => held.Read().ProcessIds.Length == 0, token); settings.DisabledPackages.Clear();
        }
        await DemandStoppedAsync(port, token);
        using (var held = await engine.StartPackageScriptAsync(PluginId, Held(), token)) await Until(() => held.Read().Ports.Single().State == "Owned", token);
        await DemandStoppedAsync(port, token);
        // Leave one exact Job to the engine lifetime. The caller checks it after host disposal.
        var shutdown = await engine.StartPackageScriptAsync(PluginId, Held(), token);
        await Until(() => shutdown.Read().Ports.Single().State == "Owned", token);
        return port;
    }

    internal static Task DemandStoppedAsync(int port, CancellationToken token) => Until(() => PortFree(port), token);
    private static async Task Until(Func<bool> condition, CancellationToken token) { while (!condition()) await Task.Delay(40, token); }
    private static async Task Refuses(Func<Task<IManagedApplicationProcess>> action, string label)
    {
        try { using var unexpected = await action(); throw new Exception("Accepted " + label); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException) { }
    }
    private static int FreePort() { using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port; }
    private static bool PortFree(int port) { try { using var listener = new TcpListener(IPAddress.Loopback, port); listener.Start(); return true; } catch (SocketException) { return false; } }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class OldEngine : IApplicationLaunchEngine
    {
        internal int Starts;
        public bool Supported => true;
        public Task<IManagedApplicationProcess> StartAsync(ApplicationProcessRequest request, CancellationToken token) { Starts++; throw new Exception("Legacy execution must never be called"); }
    }
}
