using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Api.Worktrees;
using TodoGraph.GitChangesPlugin;
using TodoGraph.GitWorktreesPlugin;
using TodoGraph.PluginSupport;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--http", var worktreesPackage, var changesPackage]) { await HostScenario.RunAsync(worktreesPackage, changesPackage); return; }
var output = Path.GetFullPath(Path.Combine("artifacts/worktree-loading/background", Guid.NewGuid().ToString("N")));
var repository = Path.Combine(output, "repository"); Directory.CreateDirectory(repository);
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
async Task Git(params string[] args) => await PluginGit.Required(repository, args, token);
await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Snapshot fixture"); await Git("config", "user.email", "snapshot@example.invalid");
await File.WriteAllTextAsync(Path.Combine(repository, "file.txt"), "first\n", token); await Git("add", "."); await Git("commit", "-m", "baseline");
await Git("switch", "--no-track", "-c", "fixture/changes");
var head = await PluginGit.Required(repository, ["rev-parse", "HEAD"], token);
var index = await File.ReadAllBytesAsync(Path.Combine(repository, ".git/index"), token);
var projects = new Projects(repository); var availability = new Availability(); var parent = new Parent();
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
    ["BackgroundReadCache:DataDirectory"] = Path.Combine(output, "data"), ["BackgroundReadCache:IntervalSeconds"] = "2" }).Build();
var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddSingleton<IPluginProjectContext>(projects)
    .AddSingleton<IPluginProjectAvailability>(availability).AddSingleton<IPluginGitChangesReader, PluginGitChangesReader>().AddGitWorkspaces();
services.AddSingleton<IGitParentDiffReader>(parent);
await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
var scopes = provider.GetRequiredService<IServiceScopeFactory>(); var project = Guid.NewGuid(); var foreign = Guid.NewGuid();
await RefreshScheduleScenario.RunAsync(scopes, config, repository, token);
using (var catalog = new WorktreeCatalog(scopes, config))
using (var changes = new ChangesSnapshots(scopes, config))
{
    Check(catalog.Watches(project)["items"]!.AsArray().Count == 0, "Eager project scan");
    await catalog.StartAsync(token); await changes.StartAsync(token);
    Check(catalog.Observe(project, repository, "", "catalog")["loaded"]!.GetValue<bool>() == false, "Cold cache fabricated data");
    changes.Observe(project, repository, repository, "parent"); changes.Observe(project, repository, repository, "local");
    await Until(() => parent.Started, "Parent lane did not start");
    await Until(() => Loaded(changes, project, "local"), "Local was blocked by the slow Parent lane");
    await Until(() => Loaded(catalog, project, "catalog"), "Catalog did not load");
    Check(!Loaded(changes, project, "parent"), "Slow parent unexpectedly completed");
    var before = Snapshot(changes, project, "local"); var initialTime = Time(changes, project, "local");
    // No browser/HTTP client exists: periodic work must continue without another Observe call.
    await File.WriteAllTextAsync(Path.Combine(repository, "file.txt"), "second\n", token);
    await Until(() => Time(changes, project, "local") != initialTime, "Closed-screen refresh stopped");
    Check(Snapshot(changes, project, "local")["unstaged"]!["files"]!.AsArray().Count == 1, "Background native Diff did not see file change");
    await Until(() => Snapshot(catalog, project, "catalog")["worktrees"]![0]!["summary"]!["isDirty"]!.GetValue<bool>(), "Catalog did not see closed-screen change");
    parent.Release.TrySetResult(); await Until(() => Loaded(changes, project, "parent"), "Parent failed after release");
    var parentTime=Time(changes,project,"parent");parent.Ambiguous=true;changes.Observe(project,repository,repository,"parent",true);
    await Until(()=>Error(changes,project,"parent")?.Contains("refs/heads/candidate-one")==true,"Parent ambiguity lost its original candidates");
    Check(Time(changes,project,"parent")==parentTime,"Ambiguous Parent advanced last-good time");parent.Ambiguous=false;
    var goodTime = Time(changes, project, "local"); var good = Snapshot(changes, project, "local").ToJsonString();
    availability.Enabled = false;
    await Until(() => Error(changes, project, "local")?.Contains("отключён") == true, "Disabled owner not paused");
    await File.WriteAllTextAsync(Path.Combine(repository, "file.txt"), "third\n", token); await Task.Delay(2300, token);
    Check(Time(changes, project, "local") == goodTime && Snapshot(changes, project, "local").ToJsonString() == good, "Disabled refresh changed last-good data/time");
    Check(changes.Watches(foreign)["items"]!.AsArray().Count == 0, "Project isolation failed");
    availability.Enabled = true;
    await Until(() => Time(changes, project, "local") != goodTime, "Re-enable did not resume background");
    goodTime = Time(changes, project, "local");
    projects.Fail = true;
    await Until(() => Error(changes, project, "local")?.Contains("fixture unavailable") == true, "Reader failure not visible");
    Check(Time(changes, project, "local") == goodTime, "Failure fabricated successful time");
    projects.Fail = false;
    changes.Observe(project, repository, repository, "local", true);
    await Until(() => Error(changes, project, "local") == null && Time(changes, project, "local") != goodTime, "Explicit refresh failed");
    await catalog.StopAsync(token); await changes.StopAsync(token);
}
using (var resumed = new ChangesSnapshots(scopes, config))
{
    Check(resumed.Watches(project)["items"]!.AsArray().Count == 2, "Known contexts were not restored");
    Check(Loaded(resumed, project, "local"), "Last-good snapshot lost at restart");
    var last = Time(resumed, project, "local"); await resumed.StartAsync(token);
    await Until(() => Time(resumed, project, "local") != last, "Restart did not resume without an Observe call");
    resumed.Forget(project, repository, "local");
    await Task.Delay(2300, token); Check(resumed.Watches(project)["items"]!.AsArray().Count == 1, "Forget recreated the read context");
    resumed.Observe(project, repository, repository, "local", true); await Until(() => Loaded(resumed, project, "local"), "Explicit resume failed");
    await resumed.StopAsync(token);
}
// Hold an in-flight owner read to prove forget cannot resurrect its durable entry.
using (var held = new Held(scopes, config))
{
    held.Observe(project, repository, repository, "catalog"); await held.StartAsync(token); await held.Started.Task.WaitAsync(token);
    held.Forget(project, repository, "catalog"); held.Release.TrySetResult(); await Task.Delay(100, token);
    Check(held.Watches(project)["items"]!.AsArray().Count == 0, "Late read republished a forgotten context"); await held.StopAsync(token);
}
using (var held = new Held(scopes, config))
{
    var changedRoot=Path.Combine(output,"changed-root");Directory.CreateDirectory(changedRoot);
    held.Observe(project,repository,repository,"catalog");await held.StartAsync(token);await held.Started.Task.WaitAsync(token);
    projects.Root=changedRoot;held.Observe(project,changedRoot,repository,"catalog");held.Release.TrySetResult();
    await Until(()=>held.Observe(project,changedRoot,repository,"catalog")["snapshot"]?["repository"]?.GetValue<string>()==changedRoot,"Late read crossed repository root change");
    await held.StopAsync(token);projects.Root=repository;
}
var finalHead = await PluginGit.Required(repository, ["rev-parse", "HEAD"], token);
var finalIndex = await File.ReadAllBytesAsync(Path.Combine(repository, ".git/index"), token);
Check(finalHead == head && index.SequenceEqual(finalIndex), "Snapshot readers mutated Git");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), """{"passed":true,"nativeGit":true,"closedScreen":true,"restart":true,"independentLanes":true,"disabled":true,"failureRetainsTime":true,"projectIsolation":true,"forgetLateRead":true,"gitUnchanged":true}""", token);
Console.WriteLine("PASS native persistent owner background snapshots: " + output);

JsonObject? Watch(BackgroundReadCache cache, Guid id, string part) => cache.Watches(id)["items"]!.AsArray().OfType<JsonObject>().SingleOrDefault(e => e["part"]!.GetValue<string>() == part);
bool Loaded(BackgroundReadCache cache, Guid id, string part) => Watch(cache, id, part)?["updatedAt"] is not null;
string? Time(BackgroundReadCache cache, Guid id, string part) => Watch(cache, id, part)?["updatedAt"]?.ToJsonString();
string? Error(BackgroundReadCache cache, Guid id, string part) => Watch(cache, id, part)?["error"]?.GetValue<string>();
JsonObject Snapshot(BackgroundReadCache cache, Guid id, string part) => cache.Observe(id, repository, part == "catalog" ? "" : repository, part)["snapshot"]!.AsObject();
async Task Until(Func<bool> predicate, string failure) { var end = DateTime.UtcNow.AddSeconds(15); while (!predicate()) { if (DateTime.UtcNow > end) throw new Exception(failure); await Task.Delay(50, token); } }
static void Check(bool value, string failure) { if (!value) throw new Exception(failure); }
sealed class Projects(string repository) : IPluginProjectContext
{
    public bool Fail;
    public string Root=repository;
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => Fail ? throw new IOException("fixture unavailable") : Task.FromResult(Root);
    public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => Task.CompletedTask;
}
sealed class Availability : IPluginProjectAvailability
{
    public volatile bool Enabled = true;
    public Task<bool> EnabledAsync(string pluginId, Guid projectId, CancellationToken token) => Task.FromResult(Enabled);
}
sealed class Parent : IGitParentDiffReader
{
    public volatile bool Started;
    public volatile bool Ambiguous;
    public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<GitDiffSnapshot> ReadParentChangesAsync(string repository, string directory, CancellationToken token)
    { Started = true; await Release.Task.WaitAsync(token); return Ambiguous?new("Ambiguous","Родитель не выбран.",null,null,null,null,DateTimeOffset.UtcNow,[]){ParentCandidates=["refs/heads/candidate-one","refs/heads/candidate-two"]}:new("Ready", null, null, "main", "fixture", null, DateTimeOffset.UtcNow, []); }
}
sealed class Held(IServiceScopeFactory scopes, IConfiguration config) : BackgroundReadCache(scopes, config, "held-fixture")
{
    public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<JsonObject> ReadAsync(IServiceProvider services, Guid project, string repository, string directory, string part, CancellationToken token)
    { Started.TrySetResult(); await Release.Task; return new() { ["value"] = 1, ["repository"] = repository }; }
}
