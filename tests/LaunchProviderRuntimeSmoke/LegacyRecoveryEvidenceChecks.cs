using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class LegacyRecoveryEvidenceChecks
{
    internal static async Task RunAsync(string source)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = budget.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/legacy-launch-evidence", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var repository = Path.Combine(root, "repository"); var directory = Path.Combine(root, "linked"); Directory.CreateDirectory(repository); Directory.CreateDirectory(directory);
        var project = Guid.NewGuid(); var owner = Guid.NewGuid(); const string profile = "original-legacy-profile";
        var package = Path.Combine(root, "plugins", "service-management-launch"); Directory.CreateDirectory(package);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        { var target = Path.Combine(package, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
        await File.WriteAllTextAsync(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(project, "Own legacy fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
        var fakeDocker = Path.Combine(root, "owned-docker-reader"); Directory.CreateDirectory(fakeDocker);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory)) File.Copy(file, Path.Combine(fakeDocker, Path.GetFileName(file)));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "LaunchProviderRuntimeSmoke.exe"), Path.Combine(fakeDocker, "docker.exe"));
        var mode = Path.Combine(root, "docker-read-mode"); await File.WriteAllTextAsync(mode, "empty", token);
        var path = Environment.GetEnvironmentVariable("PATH"); var priorMode = Environment.GetEnvironmentVariable("OWN_RECOVERY_DOCKER_FIXTURE");
        Environment.SetEnvironmentVariable("PATH", fakeDocker + Path.PathSeparator + path); Environment.SetEnvironmentVariable("OWN_RECOVERY_DOCKER_FIXTURE", mode);
        try
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Services.AddGitWorkspaces(); builder.Services.AddSingleton<IPluginProjectContext>(new Projects(project, repository)); builder.Services.AddSingleton<IPluginProjectSettings, Settings>();
            using var logs = LoggerFactory.Create(options => options.ClearProviders());
            var catalog = PluginCatalog.Discover(builder.Services, Path.GetDirectoryName(package)!, logs.CreateLogger("Plugins"));
            await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
            var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
            var request = new ApplicationServiceLaunchRequest(project, owner, "Own prior generation", directory, profile, "ExtranetWeb", ".", "never-run.ps1", [], ["ExtranetWeb"]) { ComponentName = "ExtranetWeb" };
            Task<ApplicationLaunchRecoveryCheck> Check() => providers.CheckRecoveryAsync("service-management-launch", request, token);
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToLowerInvariant())));
            var lease = Path.Combine(repository, ".todograph", "launch", "worktree-leases", key + ".ExtranetWeb.lock"); Directory.CreateDirectory(Path.GetDirectoryName(lease)!); await File.WriteAllTextAsync(lease, "own fixture", token);
            var manifest = Path.Combine(repository, ".todograph", "runtime", "stands", owner.ToString("N"), "components", "ExtranetWeb.json"); Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            var release = Path.Combine(root, "own-child-release");
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "LaunchProviderRuntimeSmoke.exe")) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--recovery-owned-child"); start.ArgumentList.Add(release);
            using var child = Process.Start(start)!;
            var document = new JsonObject { ["schemaVersion"] = 2, ["projectId"] = project.ToString(), ["ownerId"] = owner.ToString(), ["worktree"] = directory,
                ["profileVersion"] = profile, ["component"] = "ExtranetWeb", ["runId"] = "abcdef123456", ["owner"] = new JsonObject { ["pid"] = child.Id,
                    ["createdAt"] = child.StartTime.ToUniversalTime().ToString("O"), ["executable"] = start.FileName }, ["state"] = "ready" };
            await File.WriteAllTextAsync(manifest, document.ToJsonString(), token);
            try
            {
                Require(!(await Check()).CanClose && !child.HasExited && !File.Exists(mode + ".calls"), "Live original generation was ignored or Docker/native command ran before refusal");
            }
            finally { await File.WriteAllTextAsync(release, "exit only own fixture", token); await child.WaitForExitAsync(token); }
            var absent = await Check(); Require(absent.CanClose, "Exact absent original generations/lease/empty owned Docker reader were not confirmed: " + absent.Summary);
            using (File.Open(lease, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Require(!(await Check()).CanClose, "Held original lease admitted close");
            await File.WriteAllTextAsync(mode, "container", token); Require(!(await Check()).CanClose, "Existing own-labelled fixture container became absent");
            await File.WriteAllTextAsync(mode, "fail", token); Require(!(await Check()).CanClose, "Docker failure became absence");
            await File.WriteAllTextAsync(mode, "empty", token);
            var original = await File.ReadAllTextAsync(manifest, token); File.Move(manifest, manifest + ".owned-backup");
            Require(!(await Check()).CanClose, "Missing original manifest proved cleanup"); File.Move(manifest + ".owned-backup", manifest);
            document["profileVersion"] = "foreign-profile"; await File.WriteAllTextAsync(manifest, document.ToJsonString(), token); Require(!(await Check()).CanClose, "Different original profile accepted");
            await File.WriteAllTextAsync(manifest, original, token);
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var version = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(package, "plugin.json"), token))!["version"]!.GetValue<string>();
            for (var round = 1; round <= 6; round++)
            {
                var next = "2." + round + ".0";
                var result = await runtime.ReloadAsync("service-management-launch", version, _ => { var file = Path.Combine(package, "plugin.json"); var value = JsonNode.Parse(File.ReadAllText(file))!; value["version"] = next; File.WriteAllText(file, value.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
                Require(result.RetiredGenerations == round && (await Check()).CanClose, "Actual recovery reader pinned private generation or lost current read API"); version = next;
            }
            await app.StopAsync(token);
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, actualProjectDllAndPublicRead = true, liveGenerationRefusedWithoutStop = true,
                heldLeaseMissingManifestForeignProfileAndDockerFailureRefused = true, ownDockerReceiptFixtureOnly = true, collectedGenerations = 6, realServiceManagementTouched = false }), token);
            Console.WriteLine("PASS actual legacy project evidence / own process and Docker reader / no Stop /6collections: " + root);
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); Environment.SetEnvironmentVariable("OWN_RECOVERY_DOCKER_FIXTURE", priorMode); }
    }
    internal static void Docker(string[] args)
    {
        var file = Environment.GetEnvironmentVariable("OWN_RECOVERY_DOCKER_FIXTURE") ?? throw new InvalidOperationException("Owned fixture flag is required.");
        Require(args.Length is 6 or 8 && args[0] == "ps" && args[1] == "-aq" && args[2] == "--filter" && args[3].StartsWith("label=sm.todograph.project=") && args[4] == "--filter" && args[5].StartsWith("label=sm.todograph.task="), "Fixture refuses non-read Docker arguments");
        File.AppendAllText(file + ".calls", "own bounded ps only\n");
        switch (File.ReadAllText(file)) { case "container": Console.WriteLine(new string('a', 64)); break; case "fail": Environment.ExitCode = 3; break; }
    }
    internal static async Task Child(string release)
    { using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30)); while (!File.Exists(release)) await Task.Delay(20, budget.Token); }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Projects(Guid id, string repository) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => projectId == id ? Task.FromResult(repository) : throw new KeyNotFoundException();
        public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => throw new Exception("Recovery must not use a launch command admission fallback");
    }
    private sealed class Settings : IPluginProjectSettings
    {
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
    }
}
