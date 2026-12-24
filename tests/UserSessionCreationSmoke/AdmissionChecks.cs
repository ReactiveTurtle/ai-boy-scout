using System.Diagnostics;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Api.Worktrees;

internal static class AdmissionChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/user-chat-admission", Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "repository"); var linked = Path.Combine(output, "linked с пробелами");
        Directory.CreateDirectory(root);
        var host = new HostFixture(root); var access = new Access(host.Project.Id, root); var readers = new Readers(root);
        var service = new UserChatContext(host, access, access, host, readers, readers);
        var assertions = new List<string>();
        void Check(bool success, string name) { if (!success) throw new Exception(name + "; " + output); assertions.Add(name); }
        async Task Denied(string consumer, string path, string name)
        {
            var denied = false;
            try { await service.DemandAsync(consumer, host.Project.Id, path, token); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { denied = true; }
            Check(denied, name);
        }
        readers.Identity = new("Ready", null, linked, "fixture", DateTimeOffset.UtcNow);
        readers.ForbidSummary = true;
        foreach (var consumer in new[] { "development-chat", "session-manager" })
            await service.DemandAsync(consumer, host.Project.Id, linked, token);
        Check(readers.IdentityCalls == 2 && readers.SummaryCalls == 0, "Both host consumers use fresh identity, no full-summary barrier or cached admission");
        readers.ForbidSummary = false;
        await service.DemandAsync("session-manager", host.Project.Id, root + Path.DirectorySeparatorChar, token);
        Check(readers.IdentityCalls == 2 && readers.SummaryCalls == 1, "Main normalized root retains original summary path without linked-only identity call");
        readers.Identity = readers.Identity with { State = "Unavailable" };
        await service.DemandAsync("development-chat", host.Project.Id, linked, token);
        Check(readers.SummaryCalls == 2, "Unavailable linked identity keeps old summary admission, not false success or new blanket rejection");
        readers.Identity = readers.Identity with { State = "Ready", Directory = root };
        await service.DemandAsync("development-chat", host.Project.Id, linked, token);
        Check(readers.SummaryCalls == 3, "A mismatched Ready directory cannot bypass original summary");
        readers.Identity = readers.Identity with { Directory = linked };
        foreach (var change in new[] { "disabled", "project-changed" })
        {
            readers.AfterIdentity = () => { if (change == "disabled") access.Enabled = false; else access.Repository = Path.Combine(output, "changed"); };
            await Denied("development-chat", linked, "Identity success does not bypass final " + change + " guard");
            access.Enabled = true; access.Repository = root;
        }
        var calls = readers.IdentityCalls;
        access.Enabled = false;
        await Denied("development-chat", linked, "Disabled consumer is refused before Git");
        Check(readers.IdentityCalls == calls, "Disabled consumer made no identity calls"); access.Enabled = true;
        await Denied("another-plugin", linked, "Unconnected consumer is refused without ID-specific host exception");
        readers.Identity = readers.Identity with { State = "Unavailable" };
        foreach (var invalid in new[] { "missing", "prunable", "inaccessible", "unknown-access" })
        {
            readers.Exists = invalid != "missing"; readers.Prunable = invalid == "prunable";
            readers.Accessible = invalid == "inaccessible" ? false : invalid == "unknown-access" ? null : true;
            await Denied("development-chat", linked, "Original fallback rejects " + invalid);
        }
        readers.Exists = true; readers.Prunable = false; readers.Accessible = true;
        readers.AfterSummary = () => access.Enabled = false;
        await Denied("development-chat", linked, "Fallback still rechecks availability after summary"); access.Enabled = true;
        readers.AfterSummary = () => access.Repository = Path.Combine(output, "changed");
        await Denied("session-manager", root, "Main path still rechecks repository after summary"); access.Repository = root;
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel(); var rejected = false;
            try { await service.DemandAsync("development-chat", host.Project.Id, linked, cancelled.Token); }
            catch (OperationCanceledException) { rejected = true; }
            Check(rejected, "Cancellation never falls through to successful admission");
        }

        // Real Git readers, not only a mocked Ready. All mutations below create OWN fixtures.
        await Git(root, "init", "--initial-branch=main");
        await Git(root, "config", "user.name", "Admission fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "user.txt"), "baseline\n", token);
        await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
        await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "fixture/linked", linked, "main");
        await File.AppendAllTextAsync(Path.Combine(linked, "user.txt"), "uncommitted change\n", token);
        await File.WriteAllTextAsync(Path.Combine(linked, "untracked.txt"), "keep this\n", token);
        await using var provider = new ServiceCollection().AddGitWorkspaces().BuildServiceProvider();
        readers.InnerIdentity = provider.GetRequiredService<IGitWorktreeIdentityReader>();
        readers.InnerSummary = provider.GetRequiredService<IGitWorktreeSummaryReader>();
        var indexPath = Path.Combine(await Git(linked, "rev-parse", "--absolute-git-dir"), "index");
        var index = await File.ReadAllBytesAsync(indexPath, token);
        var config = await File.ReadAllBytesAsync(Path.Combine(root, ".git/config"), token);
        var contents = await File.ReadAllTextAsync(Path.Combine(linked, "user.txt"), token);
        var oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT"); var trace = Path.Combine(output, "identity-trace.jsonl");
        var summariesBefore = readers.SummaryCalls; var identitiesBefore = readers.IdentityCalls;
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/'));
            await service.DemandAsync("development-chat", host.Project.Id, linked, token);
            await service.DemandAsync("session-manager", host.Project.Id, linked, token);
        }
        finally { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace); }
        Check(readers.SummaryCalls == summariesBefore && readers.IdentityCalls == identitiesBefore + 2, "Actual dirty linked worktree admits both consumers without summary");
        var commands = (await File.ReadAllLinesAsync(trace, token)).Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .Where(item => item.GetProperty("event").GetString() == "cmd_name").Select(item => item.GetProperty("name").GetString()).ToArray();
        Check(!commands.Any(name => name is "status" or "diff" or "fetch" or "for-each-ref"), "Actual linked admission performs no file/branch inventory, status, diff or fetch");
        await service.DemandAsync("development-chat", host.Project.Id, root, token);
        Check(readers.SummaryCalls == summariesBefore + 1, "Actual main repository retains supported summary admission");
        var detached = Path.Combine(output, "detached"); await Git(root, "worktree", "add", "--detach", detached, "HEAD");
        summariesBefore = readers.SummaryCalls;
        await service.DemandAsync("development-chat", host.Project.Id, detached, token);
        Check(readers.SummaryCalls == summariesBefore, "Actual detached linked worktree remains supported through identity");
        var unborn = Path.Combine(output, "unborn");
        await Git(root, "worktree", "add", "--orphan", "-b", "fixture/unborn", unborn);
        await service.DemandAsync("development-chat", host.Project.Id, unborn, token);
        Check(readers.SummaryCalls == summariesBefore + 1, "Actual unborn linked worktree preserves previous summary-based admission");
        Directory.CreateDirectory(Path.Combine(linked, "nested"));
        foreach (var invalid in new[] { Path.Combine(linked, "nested"), Path.Combine(output, "missing"), "relative" })
            await Denied("development-chat", invalid, "Actual nonroot/missing/relative worktree refused: " + Path.GetFileName(invalid));
        var foreign = Path.Combine(output, "foreign"); Directory.CreateDirectory(foreign); await Git(foreign, "init", "--initial-branch=main");
        await Denied("development-chat", foreign, "Actual foreign Git repository refused");
        Directory.Move(linked, linked + "-saved");
        await Denied("development-chat", linked, "Actually missing registered/prunable worktree refused");
        Directory.CreateDirectory(linked); await Git(linked, "init", "--initial-branch=replaced");
        await Denied("development-chat", linked, "Registered path replaced by foreign Git repository refused by both readers");
        var afterIndex = await File.ReadAllBytesAsync(indexPath, token);
        var afterConfig = await File.ReadAllBytesAsync(Path.Combine(root, ".git/config"), token);
        Check(index.SequenceEqual(afterIndex) && config.SequenceEqual(afterConfig) &&
            contents == await File.ReadAllTextAsync(Path.Combine(linked + "-saved", "user.txt"), token) &&
            await File.ReadAllTextAsync(Path.Combine(linked + "-saved", "untracked.txt"), token) == "keep this\n", "Admission preserves user files/index and Git config/tracking");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { assertions, noNativeCalls = true, noPrompts = true,
            noReceiptChanges = true, linkedCommands = commands }), token);
        Console.WriteLine($"PASS host user-chat admission: {assertions.Count} assertions; {output}");

        async Task<string> Git(string path, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = path, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); var error = await stderr;
            if (process.ExitCode != 0) throw new Exception("Own fixture Git failed: " + error);
            return (await stdout).TrimEnd('\r', '\n');
        }
    }

    private sealed class Access(Guid projectId, string root) : IPluginProjectContext, IPluginProjectAvailability
    {
        internal bool Enabled = true; internal string Repository = root;
        public Task<bool> EnabledAsync(string plugin, Guid project, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(Enabled && project == projectId && plugin is "development-chat" or "session-manager"); }
        public Task<string> RepositoryAsync(Guid project, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return project == projectId ? Task.FromResult(Repository) : throw new KeyNotFoundException(); }
        public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => throw new Exception("Admission is not workflow execution.");
    }
    private sealed class Readers(string root) : IGitWorktreeIdentityReader, IGitWorktreeSummaryReader
    {
        internal IGitWorktreeIdentityReader? InnerIdentity; internal IGitWorktreeSummaryReader? InnerSummary;
        internal GitWorktreeIdentity Identity = new("Unavailable", null, null, null, DateTimeOffset.UtcNow);
        internal bool Exists = true, Prunable, ForbidSummary; internal bool? Accessible = true;
        internal int IdentityCalls, SummaryCalls; internal Action? AfterIdentity, AfterSummary;
        public async Task<GitWorktreeIdentity> ReadAsync(string repository, string directory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); IdentityCalls++;
            var value = InnerIdentity is null ? Identity : await InnerIdentity.ReadAsync(repository, directory, token);
            var after = AfterIdentity; AfterIdentity = null; after?.Invoke(); return value;
        }
        public Task<GitWorktreeListing> ReadAsync(string repository, CancellationToken token) => throw new Exception("Admission must not list all worktree summaries.");
        public async Task<GitWorktreeListEntry> ReadWorktreeAsync(string repository, string directory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); SummaryCalls++;
            if (ForbidSummary) throw new Exception("Full summary should not be needed.");
            var value = InnerSummary is not null ? await InnerSummary.ReadWorktreeAsync(repository, directory, token) :
                new(directory, Exists, null, null, directory == root, false, Prunable, new("Ready", null, Accessible, null, null, null, null, "Unknown", null, null, null, DateTimeOffset.UtcNow));
            var after = AfterSummary; AfterSummary = null; after?.Invoke(); return value;
        }
    }
}
