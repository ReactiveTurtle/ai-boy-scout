using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;
using TodoGraph.PluginSupport;

internal static class BranchLifecycleChecks
{
    internal static async Task Run(bool includeRecovery = false, bool includePermanentRecovery = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-archive-lifecycle", "branches-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "repository"); var data = Path.Combine(output, "queue"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Archive fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "base.txt"), "base", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
        var baseline = await Git(root, "rev-parse", "HEAD"); var common = Path.Combine(root, ".git"); var project = Guid.NewGuid();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = data }).Build();
        var store = new RemovalQueueStore(config); var projects = new OwnProjects(project, root); var settings = new ToggleSettings(); var inbox = new Inbox();
        using var reader = new ArchiveAvailabilityReader(store, TimeProvider.System);
        var registrations = new ServiceCollection(); registrations.AddSingleton<IPluginProjectScope>(new Scope(project)); registrations.AddSingleton<IPluginProjectSettings>(settings);
        registrations.AddSingleton<IPluginWorktreeMutations, OwnMutationImport>();
        registrations.AddSingleton<IInboxChoiceRequests>(inbox); registrations.AddSingleton(reader); using var services = registrations.BuildServiceProvider();
        var archived = new ArchivedRemoval(store, new ArchiveSettings(store), projects, services); var commands = new ArchiveCommands(store, projects, services, TimeProvider.System);
        var guard = typeof(ArchivedRemoval).Assembly.GetType("TodoGraph.GitWorktreesPlugin.UnavailableWorktree")!.GetMethod("Guard", BindingFlags.NonPublic | BindingFlags.Static)!;
        QueuedRemoval Current(QueuedRemoval job) => store.Read().Single(row => row.Request.RequestId == job.Request.RequestId);
        WorktreeArchive FileOf(QueuedRemoval job) => Current(job).Archive!.Archives.Last();
        async Task<QueuedRemoval> Fixture(string name, bool delete = true, bool permanent = false, bool link = false)
        {
            var directory = Path.Combine(output, name); var branch = "feature/" + name;
            await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", branch, "--", directory, baseline);
            await File.WriteAllTextAsync(Path.Combine(directory, "unique.txt"), name, token); await Git(directory, "add", "."); await Git(directory, "commit", "-m", name);
            var head = await Git(directory, "rev-parse", "HEAD");
            await File.WriteAllTextAsync(Path.Combine(directory, "base.txt"), "staged " + name, token); await Git(directory, "add", "base.txt");
            await File.WriteAllTextAsync(Path.Combine(directory, "base.txt"), "working " + name, token);
            await File.WriteAllTextAsync(Path.Combine(directory, "untracked.txt"), name, token);
            if (link)
            {
                var target = Path.Combine(output, "external-target"); Directory.CreateDirectory(target); await File.WriteAllTextAsync(Path.Combine(target, "secret.txt"), "external", token);
                if (OperatingSystem.IsWindows()) await Process(root, "cmd.exe", "/d", "/c", "mklink", "/J", Path.Combine(directory, "node_modules"), target);
                else Directory.CreateSymbolicLink(Path.Combine(directory, "node_modules"), target);
            }
            var request = new Remove(Guid.NewGuid(), directory, head, branch, Permanent: permanent, ArchiveWorktree: !permanent, DeleteBranch: delete);
            var identity = await (Task<(string Admin, string Identity)>)guard.Invoke(null, [root, common, request, data, token])!;
            var job = new QueuedRemoval(project, root, common, request, identity.Identity, DateTimeOffset.UtcNow, "Running", Archive: new([]));
            await store.Change(rows => { rows.Add(job); return true; }, token); return job;
        }
        async Task Complete(QueuedRemoval job)
        {
            var result = await archived.Run(Current(job), token); Check(result.State == "Completed", result.State + ": " + result.Message);
            await store.SetState(job.Request.RequestId, "Running", "Completed", result.Message, token);
            Check(!Directory.Exists(job.Request.Directory), "Worktree remained");
            Check(await Exists(job.Request.ExpectedBranch!) != (Current(job).Archive!.DeleteBranchOnCompletion ?? job.Request.DeleteBranch), "Wrong local branch deletion result");
            var recovered = await archived.Recover(Current(job), token); Check(recovered.State == "Completed", "Removal receipt recovery: " + recovered.Message);
        }
        async Task Restore(QueuedRemoval job, string action, string state = "Completed")
        {
            var file = FileOf(job); var id = Guid.NewGuid(); var admitted = await commands.Enqueue(project, job.Request.RequestId, file.Id, action, id, token);
            Check((await commands.Enqueue(project, job.Request.RequestId, file.Id, action, id, token)) == admitted, "Admission replay changed command");
            await commands.ProcessNext(token);
            var command = FileOf(job).Commands!.Single(value => value.RequestId == id); Check(command.State == state, action + ": " + command.State + ": " + command.Message);
            if (state == "Completed")
            {
                await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == job.Request.RequestId); var current = rows[index];
                    rows[index] = current with { Archive = current.Archive! with { Archives = current.Archive.Archives.Select(value => value.Id != file.Id ? value : value with {
                        Commands = value.Commands!.Select(value => value.RequestId == id ? value with { State = "Running" } : value).ToArray() }).ToArray() } }; return true; }, token);
                await commands.Recover(token); Check(FileOf(job).Commands!.Single(value => value.RequestId == id).State == "Completed", "Exact branch command receipt recovery failed");
            }
        }
        async Task Prune(QueuedRemoval job)
        {
            await Git(root, "reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all"); await Git(root, "gc", "--prune=now");
            Check((await Result(root, "cat-file", "-e", job.Request.ExpectedHead!)).Code != 0, "Fixture still had source commit objects after GC");
        }
        async Task NoTracking(QueuedRemoval job)
        {
            Check(await Git(root, "rev-parse", "refs/heads/" + job.Request.ExpectedBranch) == job.Request.ExpectedHead, "Restored wrong tip");
            Check(string.IsNullOrEmpty(await Git(root, "for-each-ref", "--format=%(upstream)", "refs/heads/" + job.Request.ExpectedBranch)), "Restoration assigned upstream");
        }

        var branchOnly = await Fixture("branch-only");
        await Git(root, "update-ref", "refs/remotes/fixture/preserved", baseline);
        await Git(root, "config", "branch." + branchOnly.Request.ExpectedBranch + ".remote", "fixture");
        await Git(root, "config", "branch." + branchOnly.Request.ExpectedBranch + ".merge", "refs/heads/original");
        await Complete(branchOnly); Check(FileOf(branchOnly).History?.Head == branchOnly.Request.ExpectedHead, "No archive history metadata");
        var foreignId = Guid.NewGuid(); await MutationJournal.Execute(PluginGit.DataDirectory(common, "git-worktrees/" + project.ToString("N")), foreignId,
            new JsonObject { ["unrelated"] = true }, _ => Task.FromResult<object>(new JsonObject { ["removed"] = true, ["branchDeleted"] = true }), token);
        var originalMutation = Current(branchOnly).Archive!.MutationId;
        await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == branchOnly.Request.RequestId); rows[index] = rows[index] with {
            Archive = rows[index].Archive! with { MutationId = foreignId } }; return true; }, token);
        Check((await archived.Recover(Current(branchOnly), token)).State == "Unknown", "Foreign receipt confirmed branch deletion");
        await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == branchOnly.Request.RequestId); rows[index] = rows[index] with {
            Archive = rows[index].Archive! with { MutationId = originalMutation } }; return true; }, token);
        Check((await Result(root, "config", "--get", "branch." + branchOnly.Request.ExpectedBranch + ".remote")).Code == 1, "Deleted branch retained upstream config");
        await Prune(branchOnly); var configuration = await Git(root, "config", "--local", "--list");
        await Restore(branchOnly, "restore-branch"); await NoTracking(branchOnly);
        Check(!Directory.Exists(branchOnly.Request.Directory) && await Git(root, "show", branchOnly.Request.ExpectedHead + ":unique.txt") == "branch-only", "Branch-only restore created files or lost objects");
        Check(await Git(root, "config", "--local", "--list") == configuration && FileOf(branchOnly).BranchRestoredAt is not null, "Restoration changed config or lost projection");

        var full = await Fixture("full"); await Complete(full); await Prune(full); await Restore(full, "restore"); await NoTracking(full);
        Check(await System.IO.File.ReadAllTextAsync(Path.Combine(full.Request.Directory, "base.txt"), token) == "working full" &&
            await Git(full.Request.Directory, "show", ":base.txt") == "staged full" && FileOf(full).RestoredAt is not null, "Full restore lost working/staged state");

        var links = await Fixture("links", link: true); await Complete(links);
        Check(FileOf(links).ContainsLinks, "Link restore fence lost");
        var availability = (await reader.Read([Current(links)], token))[FileOf(links).Id]; Check(availability.CanRestoreBranch && availability.CanRestore, "Literal-link full restore not available");
        await Prune(links); await Restore(links, "restore-branch"); await NoTracking(links);
        await Restore(links, "restore"); Check(new DirectoryInfo(Path.Combine(links.Request.Directory, "node_modules")).LinkTarget == Path.Combine(output, "external-target") && await System.IO.File.ReadAllTextAsync(Path.Combine(links.Request.Directory, "base.txt"), token) == "working links", "Full restore after branch-only lost links or files");
        Check(await System.IO.File.ReadAllTextAsync(Path.Combine(output, "external-target", "secret.txt"), token) == "external", "External link target modified");

        var defaultOff = await Fixture("default-off", delete: false); await Complete(defaultOff);
        Check(FileOf(defaultOff).History is null, "Default-off operation bundled/deleted branch");
        Check(new Remove(Guid.NewGuid(), "unused", baseline, "feature/default").DeleteBranch == false, "DTO default deletes branches");
        var permanent = await Fixture("permanent", permanent: true); await Complete(permanent); Check(Current(permanent).Archive!.Archives.Count == 0, "Permanent created an archive");
        var permanentOff = await Fixture("permanent-off", delete: false, permanent: true); await Complete(permanentOff);

        foreach (var scenario in new[] { "changed", "occupied", "disabled" })
        {
            var job = await Fixture(scenario);
            if (scenario == "changed") await Git(root, "update-ref", "refs/heads/" + job.Request.ExpectedBranch, baseline, job.Request.ExpectedHead!);
            if (scenario == "occupied") await Git(root, "worktree", "add", "--force", "--", Path.Combine(output, "other-occupied"), job.Request.ExpectedBranch!);
            if (scenario == "disabled") settings.Disabled = true;
            var result = await archived.Run(job, token); settings.Disabled = false;
            Check(result.State == "AwaitingDelivery" && !Current(job).Archive!.DeletionStarted && Directory.Exists(job.Request.Directory) && await Exists(job.Request.ExpectedBranch!), scenario + " bypassed branch guard");
        }
        var collision = await Fixture("restore-collision"); await Complete(collision); await Git(root, "update-ref", "refs/heads/" + collision.Request.ExpectedBranch, baseline);
        await Restore(collision, "restore-branch", "Failed"); Check(await Git(root, "rev-parse", "refs/heads/" + collision.Request.ExpectedBranch) == baseline, "Existing branch overwritten");
        var occupiedRestore = await Fixture("restore-occupied"); await Complete(occupiedRestore);
        await Git(root, "update-ref", "refs/heads/" + occupiedRestore.Request.ExpectedBranch, baseline);
        await Git(root, "worktree", "add", "--", Path.Combine(output, "restore-other"), occupiedRestore.Request.ExpectedBranch!);
        await Git(root, "update-ref", "-d", "refs/heads/" + occupiedRestore.Request.ExpectedBranch, baseline);
        await Restore(occupiedRestore, "restore-branch", "Failed"); Check(!await Exists(occupiedRestore.Request.ExpectedBranch!), "Missing ref of an occupied branch recreated");
        var changedZip = await Fixture("changed-zip"); await Complete(changedZip); await System.IO.File.AppendAllTextAsync(FileOf(changedZip).Path!, "tampered", token);
        await Restore(changedZip, "restore-branch", "Failed"); Check(!await Exists(changedZip.Request.ExpectedBranch!), "Changed ZIP restored branch");

        foreach (var revoke in new[] { false, true })
        {
            var job = await Fixture(revoke ? "revoke" : "opt-in", delete: revoke); var original = job.Request;
            await store.SetState(job.Request.RequestId, "Running", "Deferred", "fixture pause before side effects", token);
            await archived.Resume(project, job.Request.RequestId, token, deleteBranch: !revoke);
            Check(Current(job).Request == original && Current(job).Archive!.DeleteBranchOnCompletion == !revoke, "Continuation rewrote original request or lost explicit false");
            await store.SetState(job.Request.RequestId, "Waiting", "Running", null, token); await Complete(job);
        }
        // Addressed old paused job: use its existing AInbox reply, not a local independent decision.
        var addressed = await Fixture("addressed", delete: false); var decision = Guid.NewGuid();
        await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == addressed.Request.RequestId); rows[index] = rows[index] with {
            State = "AwaitingDelivery", Archive = rows[index].Archive! with { DecisionId = decision, DecisionKind = "repair", DecisionMessage = "fixture blocked" } }; return true; }, token);
        await archived.Synchronize(token); await archived.Reply(project, addressed.Request.RequestId, new(Guid.NewGuid(), decision, "retry", DeleteBranch: true), token);
        await archived.Synchronize(token); Check(Current(addressed).State == "Waiting" && Current(addressed).Request == addressed.Request, "Addressed retry lost request identity");
        await store.SetState(addressed.Request.RequestId, "Waiting", "Running", null, token); await Complete(addressed);
        Check(inbox.Replies == 1 && await Git(root, "rev-parse", "refs/remotes/fixture/preserved") == baseline, "AInbox bypassed or remote ref changed");
        if (includeRecovery)
        {
            var recovery = new RemovalRecovery(store, projects, services);
            foreach (var scenario in new[] { "recovery-on", "recovery-off", "recovery-stale" })
            {
                var source = await Fixture(scenario, delete: false, link: true); var original = source.Request;
                // Only scratch data: emulate a partial deletion that removed the .git pointer.
                System.IO.File.Delete(Path.Combine(source.Request.Directory, ".git"));
                await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == source.Request.RequestId); rows[index] = rows[index] with {
                    State = "Unknown", Archive = rows[index].Archive! with { DeletionStarted = true } }; return true; }, token);
                await recovery.Check(project, source.Request.RequestId, Guid.NewGuid(), token, choiceVersion: 1); await recovery.Synchronize(token);
                var inspected = Current(source); Check(inspected.Recovery?.State == "AwaitingDecision" && inspected.Recovery.Next?.ArchiveWorktree == true, "Recovery did not preserve ArchiveWorktree semantics");
                var view = store.View(project).Single(value => value.RequestId == source.Request.RequestId).Recovery!;
                Check(view.CanDeleteBranch && !view.DeleteBranch, "Recovery branch option not default-off");
                if (scenario == "recovery-stale") await System.IO.File.WriteAllTextAsync(Path.Combine(source.Request.Directory, "changed-after-check.txt"), "fresh unapproved bytes", token);
                var selected = scenario != "recovery-off";
                var answer = new RemovalDecision(Guid.NewGuid(), inspected.Recovery!.DecisionId, "continue", DeleteBranch: selected);
                await recovery.Reply(project, source.Request.RequestId, answer, token);
                await recovery.Synchronize(token);
                if (scenario == "recovery-stale")
                {
                    Check(Current(source).State == "Unknown" && Current(source).Recovery!.DecisionId != answer.DecisionId &&
                        !store.Read().Any(value => value.RecoveryOf == source.Request.RequestId) && Directory.Exists(source.Request.Directory), "Changed recovery snapshot created a destructive successor");
                    continue;
                }
                var continued = Current(source); var next = store.Read().Single(value => value.RecoveryOf == source.Request.RequestId);
                Check(continued.State == "Continued" && continued.Request == original && next.Request.DeleteBranch == selected && next.Request.ArchiveWorktree && next.Archive is not null, "Recovery rewrote old request or lost explicit branch choice");
                await recovery.Reply(project, source.Request.RequestId, answer, token); await recovery.Synchronize(token);
                Check(store.Read().Count(value => value.RecoveryOf == source.Request.RequestId) == 1, "Recovery replay duplicated successor");
                await store.SetState(next.Request.RequestId, "Waiting", "Running", null, token); await Complete(next);
                Check(!selected || FileOf(next).History is not null, "Branch continuation deleted ref without archived history");
                if (selected) { await Prune(next); await Restore(next, "restore-branch"); await NoTracking(next); }
                Check(await System.IO.File.ReadAllTextAsync(Path.Combine(output, "external-target", "secret.txt"), token) == "external", "Recovery deleted a link target");
            }
        }
        if (includePermanentRecovery)
        {
            var recovery = new RemovalRecovery(store, projects, services);
            foreach (var scenario in new[] { "permanent-recovery", "permanent-unknown", "permanent-changed-zip", "permanent-cancel" })
            {
                var source = await Fixture(scenario, delete: false, link: true); var original = source.Request;
                var files = new List<WorktreeArchive>();
                foreach (var kind in new[] { "complete", "incomplete", "unverified" })
                {
                    var id = Guid.NewGuid(); var path = Path.Combine(data, "archives", project.ToString("N"), id.ToString("N") + ".zip"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) { using var writer = new StreamWriter(zip.CreateEntry("fixture.txt").Open()); writer.Write(kind); }
                    files.Add(new(id, path, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), kind == "complete", "old", [],
                        kind == "unverified" ? null : new(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(path))), new FileInfo(path).Length, System.IO.File.GetCreationTimeUtc(path).Ticks, System.IO.File.GetLastWriteTimeUtc(path).Ticks)));
                }
                System.IO.File.Delete(Path.Combine(source.Request.Directory, ".git"));
                var legacyDecision = Guid.NewGuid();
                await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == source.Request.RequestId); rows[index] = rows[index] with {
                    State = "Unknown", Archive = rows[index].Archive! with { Archives = files, DeletionStarted = true },
                    Recovery = new(legacyDecision, "Checking", "Legacy assessment") }; return true; }, token);
                await recovery.Synchronize(token);
                Check(Current(source).Recovery is { State: "AwaitingDecision", ChoiceVersion: 0 }, "Legacy assessment was rewritten");
                Check(!store.View(project).Single(value => value.RequestId == source.Request.RequestId).Recovery!.CanDeletePermanently, "Legacy decision silently gained destructive option");
                await recovery.PreparePermanent(project, source.Request.RequestId, new(Guid.NewGuid(), legacyDecision), token);
                await recovery.Synchronize(token); await recovery.Synchronize(token);
                var prepared = Current(source).Recovery!;
                Check(prepared.State == "AwaitingDecision" && prepared.DecisionId != legacyDecision && prepared.ChoiceVersion == 1 && prepared.DiscardArchives?.Count == 3 && prepared.PermanentSnapshot is not null, "Permanent assessment not freshly addressed");
                if (scenario == "permanent-cancel")
                {
                    await recovery.Cancel(project, source.Request.RequestId, new(Guid.NewGuid(), prepared.DecisionId), token); await recovery.Synchronize(token);
                    Check(Current(source).Recovery!.State == "Canceled" && files.All(file => System.IO.File.Exists(file.Path)) && Directory.Exists(source.Request.Directory) && !store.Read().Any(value => value.RecoveryOf == source.Request.RequestId), "Cancel deleted data or created successor");
                    continue;
                }
                var answer = new RemovalDecision(Guid.NewGuid(), prepared.DecisionId, "permanent", DeleteBranch: scenario == "permanent-recovery");
                await recovery.Reply(project, source.Request.RequestId, answer, token); await recovery.Synchronize(token);
                var next = store.Read().Single(value => value.RecoveryOf == source.Request.RequestId);
                Check(Current(source).Request == original && next.Request.Permanent && next.Request.Replaces == source.Request.RequestId && next.Request.CleanupFailedAttempts && next.Archive!.FailedAttemptsToDiscard!.Count == 3, "Permanent recovery lost intent/cleanup binding");
                await recovery.Reply(project, source.Request.RequestId, answer, token); await recovery.Synchronize(token);
                Check(store.Read().Count(value => value.RecoveryOf == source.Request.RequestId) == 1, "Permanent recovery replay duplicated successor");
                // A ZIP not selected by the assessment must not join its cleanup later.
                var unrelated = files[0] with { Id = Guid.NewGuid() }; var unrelatedPath = Path.Combine(data, "archives", project.ToString("N"), unrelated.Id.ToString("N") + ".zip");
                System.IO.File.Copy(files[0].Path!, unrelatedPath); unrelated = unrelated with { Path = unrelatedPath };
                await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == source.Request.RequestId); rows[index] = rows[index] with { Archive = rows[index].Archive! with { Archives = [.. files, unrelated] } }; return true; }, token);
                await commands.ProcessNext(token); Check(files.All(file => System.IO.File.Exists(file.Path)), "Cleanup ran before worktree completion");
                await store.SetState(next.Request.RequestId, "Waiting", "Running", null, token); await Complete(next);
                if (scenario == "permanent-unknown") await store.SetState(next.Request.RequestId, "Completed", "Unknown", "fixture lost outcome", token);
                if (scenario == "permanent-changed-zip") await System.IO.File.AppendAllTextAsync(files[0].Path!, "tampered", token);
                for (var turn = 0; turn < 4; turn++) await commands.ProcessNext(token);
                Check(System.IO.File.Exists(unrelatedPath), "Unselected ZIP was deleted");
                Check(files.All(file => System.IO.File.Exists(file.Path)) == (scenario == "permanent-unknown"), "Unknown did not retain ZIPs or confirmed cleanup failed");
                if (scenario == "permanent-changed-zip") Check(System.IO.File.Exists(files[0].Path) && Current(source).Archive!.Archives[0].Commands!.Single().State == "Failed", "Changed ZIP was deleted");
                else if (scenario != "permanent-unknown") Check(files.All(file => !System.IO.File.Exists(file.Path)), "Selected complete/incomplete/unverified ZIP remained");
                Check(Current(source).Archive!.Archives.Single(file => file.Id == files[2].Id).FileStamp is null, "Unverified ZIP acquired a false original stamp");
                Check(await System.IO.File.ReadAllTextAsync(Path.Combine(output, "external-target", "secret.txt"), token) == "external", "Permanent recovery traversed link target");
            }
            foreach (var action in new[] { "archive", "permanent" })
            {
                var source = await Fixture("current-" + action, delete: false, link: true); var original = source.Request;
                var oldId = Guid.NewGuid(); var oldPath = Path.Combine(data, "archives", project.ToString("N"), oldId.ToString("N") + ".zip"); Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
                using (var zip = ZipFile.Open(oldPath, ZipArchiveMode.Create)) { using var writer = new StreamWriter(zip.CreateEntry("old.txt").Open()); writer.Write("existing ZIP"); }
                var oldZip = new WorktreeArchive(oldId, oldPath, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), false, "old", [],
                    new(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(oldPath))), new FileInfo(oldPath).Length, System.IO.File.GetCreationTimeUtc(oldPath).Ticks, System.IO.File.GetLastWriteTimeUtc(oldPath).Ticks));
                System.IO.File.Delete(Path.Combine(source.Request.Directory, ".git"));
                await store.Change(rows => { var index = rows.FindIndex(value => value.Request.RequestId == source.Request.RequestId); rows[index] = rows[index] with { State = "Unknown", Archive = rows[index].Archive! with { Archives = [oldZip], DeletionStarted = true } }; return true; }, token);
                await recovery.Check(project, source.Request.RequestId, Guid.NewGuid(), token); await recovery.Synchronize(token);
                var assessment = Current(source).Recovery!; Check(assessment.ChoiceVersion == 2 && assessment.Next!.ArchiveOnly, "Current assessment retained destructive archive semantics");
                if (action == "archive")
                { try { await recovery.Reply(project, source.Request.RequestId, new(Guid.NewGuid(), assessment.DecisionId, "archive", DeleteBranch: true), token); throw new Exception("Archive choice allowed branch deletion"); } catch (InvalidOperationException) { } }
                var answer = new RemovalDecision(Guid.NewGuid(), assessment.DecisionId, action);
                await recovery.Reply(project, source.Request.RequestId, answer, token); await recovery.Synchronize(token);
                var next = store.Read().Single(value => value.RecoveryOf == source.Request.RequestId);
                Check(Current(source).Request == original && next.Request.ArchiveOnly == (action == "archive") && !next.Request.DeleteBranch && !next.Request.CleanupFailedAttempts, "Current recovery changed original/deleted branch or armed permanent ZIP cleanup");
                await store.SetState(next.Request.RequestId, "Waiting", "Running", null, token); var completed = await archived.Run(Current(next), token); Check(completed.State == "Completed", completed.Message ?? "Current recovery failed");
                await store.SetState(next.Request.RequestId, "Running", "Completed", completed.Message, token);
                Check(Directory.Exists(source.Request.Directory) == (action == "archive") && await Exists(source.Request.ExpectedBranch!), "Archive deleted worktree/branch or permanent did not remove copy");
                await commands.ProcessNext(token);
                Check(System.IO.File.Exists(oldPath) == (action == "permanent"), "Archive-only did not replace ZIP or Delete worktree deleted existing ZIP");
                if (action == "permanent") Check((await reader.Read([Current(source)], token))[oldId].CanDelete, "Retained ZIP of completed recovery cannot be deleted independently");
                await recovery.Reply(project, source.Request.RequestId, answer, token); Check(store.Read().Count(value => value.RecoveryOf == source.Request.RequestId) == 1, "Current recovery replay duplicated successor");
            }
        }
        await System.IO.File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, realUserWorktreesChanged = false, recoveryBranchesChecked = includeRecovery, permanentRecoveryChecked = includePermanentRecovery,
            checks = new[] { "unmerged archive/deletion/full GC independence", "branch-only and full restore without upstream", "links branch-only/external target intact", "default-off and permanent deletion", "changed/occupied/disabled refusal", "existing branch/changed ZIP refusal", "explicit opt-in/revocation preserves original request", "addressed AInbox retry", "exact receipt recovery", "remote ref preserved" } }), token);
        Console.WriteLine("PASS native branch archive/delete/GC/restore lifecycle: " + output);

        async Task<bool> Exists(string branch) => (await Result(root, "show-ref", "--verify", "--quiet", "refs/heads/" + branch)).Code == 0;
        Task<string> Git(string directory, params string[] arguments) => Process(directory, "git", arguments);
        async Task<string> Process(string directory, string executable, params string[] arguments)
        { var result = await Execute(directory, executable, arguments); Check(result.Code == 0, executable + ": " + result.Error); return result.Output; }
        Task<(int Code, string Output, string Error)> Result(string directory, params string[] arguments) => Execute(directory, "git", arguments);
        async Task<(int Code, string Output, string Error)> Execute(string directory, string executable, params string[] arguments)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            if (executable == "git") foreach (var argument in new[] { "--no-pager", "-c", "gc.auto=0", "-c", "maintenance.auto=false" }) start.ArgumentList.Add(argument);
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); return (process.ExitCode, (await stdout).Trim(), (await stderr).Trim());
        }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class OwnProjects(Guid id, string root) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project, CancellationToken token) => project == id ? Task.FromResult(root) : throw new KeyNotFoundException();
        public Task DemandIdleAsync(Guid project, string directory, CancellationToken token) => project == id ? Task.CompletedTask : throw new KeyNotFoundException();
    }
    private sealed class ToggleSettings : IPluginProjectSettings
    {
        internal bool Disabled;
        public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled ? new HashSet<string> { "git-worktrees" } : new HashSet<string>());
        public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Inbox : IInboxChoiceRequests
    {
        private readonly Dictionary<string, InboxChoiceRequest> requests = []; internal int Replies;
        public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
        { if (!requests.TryGetValue(request.ExternalId, out var saved)) requests[request.ExternalId] = saved = new(requests.Count + 1, request.ExternalId, "pending", null); return Task.FromResult(saved); }
        public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token)
        { Replies++; var saved = requests.Values.Single(value => value.Id == id); requests[saved.ExternalId] = saved = saved with { Status = "answered", Reply = new(optionId, null, "fixture") }; return Task.FromResult(saved); }
        public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token)
        { var saved = requests.Values.Single(value => value.Id == id); requests[saved.ExternalId] = saved with { Status = "applied" }; return Task.CompletedTask; }
        public Task CancelAsync(long id, CancellationToken token) { var saved = requests.Values.Single(value => value.Id == id); requests[saved.ExternalId] = saved with { Status = "cancelled" }; return Task.CompletedTask; }
        public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(requests.Values.ToArray());
    }
}
