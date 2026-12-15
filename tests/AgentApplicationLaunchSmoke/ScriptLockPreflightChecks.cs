using System.Net;
using System.Net.Sockets;
using System.Reflection;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;

internal static class ScriptLockPreflightChecks
{
    public static async Task RunAsync(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "script-lock-preflight")).FullName;
        var project = Project.Create("Script lock port preflight", folder);
        var first = project.CreateTask("Owner", []);
        var second = project.CreateTask("Waiting", []);
        var worktree = Directory.CreateDirectory(Path.Combine(folder, "worktree")).FullName;
        first.SetWorktree(worktree, "fixture/first"); second.SetWorktree(worktree, "fixture/second");
        var other = Project.Create("Other project", Directory.CreateDirectory(Path.Combine(folder, "other")).FullName);
        var otherTask = other.CreateTask("Other project task", []);
        otherTask.SetWorktree(worktree, "fixture/other");
        var store = new ApplicationProfileStore(Path.Combine(folder, "legacy"));
        using var runtime = new TaskApplicationRuntime(store);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var assembly = Assembly.GetExecutingAssembly().Location.Replace("'", "''");
        var profile = new ApplicationProfile([new("Fixture", ".", $"& dotnet '{assembly}' --listener {port}", [port])]) { UsesProjectLaunchLock = true };
        runtime.SaveProfile(project, profile);
        Check(!runtime.Get(project, first, worktree).CanStart, "script flag does not bypass an unmanaged listener");
        listener.Stop();
        runtime.Start(project, first, worktree);
        await Until(() => runtime.Get(project, first, worktree).Services.Single().State == "Running");
        var waiting = runtime.Get(project, second, worktree);
        Check(waiting.CanStart && waiting.CanWaitForProjectLaunch, "same project's script-locked owner permits a waiting script process");
        runtime.SaveProfile(other, profile);
        Check(!runtime.Get(other, otherTask, worktree).CanStart, "script flag does not bypass another project's listener");
        // Fixture-only direct profile edits model a changed declaration while the owner's captured contract stays unchanged.
        store.Write(project, profile with { UsesProjectLaunchLock = false });
        Check(!runtime.Get(project, second, worktree).CanStart, "an ordinary profile retains its port-conflict blocker");
        store.Write(project, profile with { Services = [new("Fixture", ".", "Write-Output 'fixture waiting'; Start-Sleep -Seconds 90", [port])] });
        runtime.Start(project, second, worktree);
        await Until(() => runtime.Get(project, second, worktree).Services.Single().State == "WaitingForLaunch");
        Check(runtime.Get(project, first, worktree).Services.Single().State == "Running", "waiting status does not stop or displace the owning instance");
        runtime.Stop(project, second, worktree); runtime.Stop(project, first, worktree);
        await Until(() => !runtime.Get(project, first, worktree).CanStop && !runtime.Get(project, second, worktree).CanStop);
        runtime.SaveProfile(project, profile with { UsesProjectLaunchLock = false });
        runtime.Start(project, first, worktree);
        await Until(() => runtime.Get(project, first, worktree).Services.Single().State == "Running");
        store.Write(project, profile);
        Check(!runtime.Get(project, second, worktree).CanStart, "an old non-locking owner cannot be treated as a cooperating script-lock owner");
        Console.WriteLine("PASS: script-lock port preflight is limited to cooperating managed tasks of the same project; ordinary, external, other-project and non-cooperating owner safeguards remain intact. No host queue is present.");
    }

    private static async Task Until(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!ready()) await Task.Delay(100, deadline.Token);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
