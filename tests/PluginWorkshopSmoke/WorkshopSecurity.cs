using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

internal static class WorkshopSecurity
{
    public static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "security-" + Guid.NewGuid().ToString("N")));
        var platform = Path.Combine(output, "platform"); var projectRoot = Path.Combine(output, "project");
        Directory.CreateDirectory(platform); Directory.CreateDirectory(projectRoot);
        foreach (var relative in new[] { "docs/todograph-plugins.md", "src/Modules/Contracts/Plugins/IPluginPackageScripts.cs",
            "src/Modules/Contracts/Plugins/IDevelopmentDialog.cs", "src/Modules/Contracts/Sessions/IExternalChatSessions.cs", "src/Modules/Contracts/Applications/IApplicationLaunchEngine.cs", "src/Modules/Contracts/Applications/ApplicationProcessRequest.cs", "src/Modules/Contracts/Applications/IManagedApplicationProcess.cs", "src/ui/_code-syntax.scss" })
        {
            var destination = Path.Combine(platform, relative); Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllTextAsync(destination, await File.ReadAllTextAsync(Path.GetFullPath(relative), token), token);
        }
        var projects = new Projects([Project.Create("TodoGraph", platform), Project.Create("Проект", projectRoot)]);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = platform }).Build();
        var owners = new WorkshopOwners(projects, config); var catalog = new WorkshopPluginCatalog(owners);
        await Package(platform, "src/Plugins/One", "platform-one"); await Package(projectRoot, "plugins/One", "project-one"); await Package(projectRoot, ".todograph/plugins/Two", "project-two");
        var core = Path.Combine(platform, "src/Plugins/Shared/core.cs"); Directory.CreateDirectory(Path.GetDirectoryName(core)!); await File.WriteAllTextAsync(core, "PROTECTED CORE", token);
        var outside = Path.Combine(output, "outside.txt"); await File.WriteAllTextAsync(outside, "PROTECTED OUTSIDE", token);
        await File.WriteAllTextAsync(Path.Combine(projectRoot, "AGENTS.md"), "Owner instruction marker: respect this repository and preserve existing files.", token);
        var selected = new HashSet<string>(); var live = true; var calls = 0;
        var policy = WorkshopAuthoring.PermissionRules(WorkshopClientMcp.ToolNames.Select(name => "fixture_" + name));
        Check(policy[0]!["action"]!.GetValue<string>() == "*" && policy[0]!["effect"]!.GetValue<string>() == "deny", "Default deny remains authoritative");
        Check(policy.Where(rule => rule!["effect"]!.GetValue<string>() == "ask").Select(rule => rule!["action"]!.GetValue<string>()).ToHashSet().SetEquals(["read", "glob", "grep", "external_directory"]), "Only read/search/boundary checks can request a human permission");
        Check(policy.Where(rule => rule!["effect"]!.GetValue<string>() == "allow").All(rule => rule!["action"]!.GetValue<string>().StartsWith("fixture_")), "No native mutation/execution/other MCP is allowed");
        Check(WorkshopGuard.ScopedInstructions.Contains("CALL the needed native read/glob/grep") && WorkshopGuard.ScopedInstructions.Contains("WAIT for the user's decision") && WorkshopGuard.ScopedInstructions.Contains("Never answer permissions yourself"), "Canonical pre-work contract teaches the real ask path and rejects self-approval");
        WorkshopFileTools Tools() => new(catalog, Path.Combine(output, "receipts"), ct =>
        { calls++; if (!live) throw new UnauthorizedAccessException("Revoked fixture authority."); return Task.FromResult<IDisposable>(new Nothing()); },
            (_, _) => Task.CompletedTask, (id, _) => { selected.Add(id); return Task.CompletedTask; });
        await using var tools = Tools(); var packages = await catalog.PluginsAsync(token);
        Check(packages.Count == 3 && !packages.Any(plugin => plugin.Directory.EndsWith("Shared")), "Only source packages, never core/Host/Shared");
        var first = packages.Single(plugin => plugin.Id == "platform-one"); var second = packages.Single(plugin => plugin.Id == "project-two");
        await Denied(() => tools.WriteAsync(Guid.NewGuid(), first.Key, "README.md", "absent", "bad", token));
        var partial = JsonSerializer.SerializeToNode(await tools.RulesAsync(first.OwnerId, token, 0, 16))!;
        Check(partial["nextOffset"] is not null, "Instructions are explicitly paginated");
        await Denied(() => tools.WriteAsync(Guid.NewGuid(), first.Key, "README.md", "absent", "bad", token));
        var firstRules = await Rules(tools, first.OwnerId);
        Check(firstRules.Contains("_code-syntax.scss") && firstRules.Contains("@mixin code-syntax"), "Actual pre-work owner_rules includes the fixed read-only code-syntax SDK before edits");
        Check(firstRules.Contains("SupportsPackageScripts") && firstRules.Contains("StartPackageScriptAsync") && firstRules.Contains("IPluginPackageScripts") && firstRules.Contains("package-script-sdk"), "Actual pre-work owner_rules includes the package-script API and usage/limits before any source edit");
        Check(firstRules.Contains("interface IExternalChatSessions") && firstRules.Contains("Task<ExternalChatPreview> PreviewAsync") && firstRules.Contains("Host bridge закрепляет actual plugin consumer"), "Actual pre-work owner_rules includes the external-chat SDK and its scope/provenance/RequestId constraints before edits");
        Check(firstRules.Contains("ConnectCoordinatorAsync") && firstRules.Contains("agents must not adopt a session on their own"), "Actual pre-work owner_rules includes coordinator role-transition API and its explicit-human-consent restriction");
        var rules = await Rules(tools, second.OwnerId);
        Check(rules.Contains("Owner instruction marker"), "Actual owner instructions available before writes");
        var operation = Guid.NewGuid(); var receipt = await tools.WriteAsync(operation, first.Key, "README.md", "absent", "Platform README", token);
        Check(receipt.State == "Completed", "Write one platform plugin");
        Check((await tools.WriteAsync(operation, first.Key, "README.md", "absent", "Platform README", token)).State == "Completed", "Exact completed edit replay never writes twice");
        await Denied(() => tools.WriteAsync(operation, first.Key, "README.md", "absent", "Changed replay", token));
        await tools.WriteAsync(Guid.NewGuid(), second.Key, "README.md", "absent", "Project README", token);
        Check(selected.SetEquals([first.OwnerId, second.OwnerId]), "Several plugins in several owners selected through the same tools");
        foreach (var path in new[] { "../Shared/core.cs", "../../../../outside.txt", outside, "C:/outside.txt", "README.md:stream", ".git/config", ".opencode/plugins/escape.js", "sub/../escape.txt", "NUL.txt", "sub\\escape.txt", ".env", ".env.local", ".npmrc", "private.key" })
            await Denied(() => tools.WriteAsync(Guid.NewGuid(), first.Key, path, "absent", "ESCAPE", token));
        await Denied(() => tools.WriteAsync(Guid.NewGuid(), "invented-core-key", "core.cs", "absent", "ESCAPE", token));
        await Denied(() => tools.WriteAsync(Guid.NewGuid(), first.Key, "PLUGIN.JSON", "absent", "{\"id\":\"renamed\",\"apiVersion\":1}", token));
        var read = JsonSerializer.SerializeToNode(await tools.ReadAsync(first.Key, "README.md", 0, 100, token))!;
        var revision = read["revision"]!.GetValue<string>(); await File.WriteAllTextAsync(Path.Combine(first.Directory, "README.md"), "USER EDIT", token);
        await Denied(() => tools.WriteAsync(Guid.NewGuid(), first.Key, "README.md", revision, "OLD MODEL EDIT", token));
        Check(await File.ReadAllTextAsync(Path.Combine(first.Directory, "README.md"), token) == "USER EDIT", "Stale revision cannot overwrite independent work");
        var junction = Path.Combine(first.Directory, "junction"); var target = Path.Combine(output, "junction-target"); Directory.CreateDirectory(target);
        await Command("cmd.exe", "/c", "mklink", "/J", junction, target);
        await Denied(() => tools.WriteAsync(Guid.NewGuid(), first.Key, "junction/escape.txt", "absent", "ESCAPE", token));
        Check(!File.Exists(Path.Combine(target, "escape.txt")), "Junction escape denied before mutation");
        var hardlink = Path.Combine(first.Directory, "hardlink.txt"); await Command("cmd.exe", "/c", "mklink", "/H", hardlink, outside);
        var linked = JsonSerializer.SerializeToNode(await tools.ReadAsync(first.Key, "hardlink.txt", 0, 100, token))!;
        await tools.WriteAsync(Guid.NewGuid(), first.Key, "hardlink.txt", linked["revision"]!.GetValue<string>(), "REPLACED DIRECTORY ENTRY", token);
        Check(await File.ReadAllTextAsync(outside, token) == "PROTECTED OUTSIDE", "Atomic replacement cannot write through a hardlink into an outside file");
        var created = await tools.CreateAsync(Guid.NewGuid(), "todograph", "new-optional", "Новый плагин", token);
        Check(created.State == "Completed" && File.Exists(Path.Combine(platform, "src/Plugins/Optional/new-optional/plugin.json")) && !Directory.Exists(Path.Combine(platform, "src/Plugins/new-optional")), "New platform package is Optional source, never automatic bundled activation");
        await using var bridge = new WorkshopClientMcp("fixture_scoped", "native-owner", tools, token);
        var before = calls;
        var foreign = await bridge.CallAsync(new JsonObject { ["name"] = "plugin_catalog", ["arguments"] = new JsonObject(), ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = "native-foreign" } }, token);
        Check(foreign["isError"]!.GetValue<bool>() && before == calls, "Foreign native caller rejected before accessing host tools");
        var foreignCheck = await bridge.CallAsync(new JsonObject { ["name"] = "plugin_verify", ["arguments"] = new JsonObject { ["requestId"] = Guid.NewGuid(), ["key"] = first.Key }, ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = "native-foreign" } }, token);
        Check(foreignCheck["isError"]!.GetValue<bool>() && before == calls, "Foreign caller cannot use the verifier");
        var injectedCheck = await bridge.CallAsync(new JsonObject { ["name"] = "plugin_verify", ["arguments"] = new JsonObject { ["requestId"] = Guid.NewGuid(), ["key"] = first.Key, ["command"] = "shell escape" }, ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = "native-owner" } }, token);
        Check(injectedCheck["isError"]!.GetValue<bool>() && before == calls, "Verifier never accepts commands or caller-supplied host paths");
        var shell = await bridge.CallAsync(new JsonObject { ["name"] = "shell", ["arguments"] = new JsonObject(), ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = "native-owner" } }, token);
        Check(shell["isError"]!.GetValue<bool>() && !WorkshopClientMcp.ToolNames.Intersect(new[] { "shell", "run", "execute", "plugin_run", "plugin_install", "plugin_activate" }, StringComparer.Ordinal).Any(), "No command/execution/installation bypass tools; runtime discovery is not execution");
        live = false; await Denied(() => tools.ReadAsync(first.Key, "README.md", 0, 10, token)); live = true;
        await tools.DisposeAsync(); await Denied(() => tools.WriteAsync(Guid.NewGuid(), first.Key, "after-revoke.txt", "absent", "ESCAPE", token));
        await using var restored = Tools(); var recoveryRules = await Rules(restored, first.OwnerId);
        Check(recoveryRules.Contains("StartPackageScriptAsync") && recoveryRules.Contains("source/shell fallback"), "Recovery receives the same installed-only SDK limits before replay");
        Check(recoveryRules.Contains("@mixin code-syntax"), "Recovery receives the fixed read-only syntax SDK again");
        Check((await restored.WriteAsync(operation, first.Key, "README.md", "absent", "Platform README", token)).State == "Completed" && await File.ReadAllTextAsync(Path.Combine(first.Directory, "README.md"), token) == "USER EDIT", "Restart keeps exact receipts; no replay over later user edits");
        Check(await File.ReadAllTextAsync(core, token) == "PROTECTED CORE" && await File.ReadAllTextAsync(outside, token) == "PROTECTED OUTSIDE", "Protected files unchanged after all negative cases");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, callersBound = true, scopedWriteRoots = true, multipleOwners = true, junctionDenied = true, hardlinkOutsidePreserved = true, exactReplay = true, noNativeExecution = true }), token);
        Console.WriteLine("PASS scoped workshop security: multiple packages/owners, revisions/replay/restart, traversal/core/foreign caller/junction/revocation denial, hardlink-safe replacement, Optional source only. " + output);

        async Task Package(string root, string relative, string id)
        { var path = Path.Combine(root, relative); Directory.CreateDirectory(path); await File.WriteAllTextAsync(Path.Combine(path, "plugin.json"), JsonSerializer.Serialize(new { id, name = id, version = "1.0.0", apiVersion = 1, contributions = Array.Empty<object>() }), token); }
        async Task Command(string name, params string[] arguments)
        { var start = new ProcessStartInfo(name) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true }; foreach (var arg in arguments) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stdout + await stderr); }
        async Task<string> Rules(WorkshopFileTools reader, string owner)
        { var text = ""; var offset = 0; while (true) { var page = JsonSerializer.SerializeToNode(await reader.RulesAsync(owner, token, offset))!; text += page["text"]!.GetValue<string>(); if (page["nextOffset"] is null) return text; offset = page["nextOffset"]!.GetValue<int>(); } }
    }
    private static async Task Denied(Func<Task> action)
    { try { await action(); } catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or ArgumentException) { return; } throw new Exception("Unsafe operation was not denied."); }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class Nothing : IDisposable { public void Dispose() { } }
    private sealed class Projects(IReadOnlyList<Project> items) : IProjectRepository
    {
        public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult(items);
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult(items.SingleOrDefault(project => project.Id == id));
        public Task AddAsync(Project project, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken token) => throw new NotSupportedException();
    }
}
