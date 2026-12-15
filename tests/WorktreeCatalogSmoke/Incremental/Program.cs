using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1");
var output = Path.GetFullPath(Path.Combine("artifacts", "incremental-git-" + Guid.NewGuid().ToString("N")));
Console.WriteLine("Incremental fixture: " + output);
var repo = Path.Combine(output, "repository"); Directory.CreateDirectory(repo);
await Git(repo, "init", "--initial-branch=main"); await Git(repo, "-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "baseline");
await Git(repo, "worktree", "add", "--no-track", "-b", "slow", Path.Combine(output, "slow"));
await Git(repo, "worktree", "add", "--no-track", "-b", "zlast", Path.Combine(output, "zlast"));
var head = await Git(repo, "rev-parse", "HEAD"); var project = Guid.NewGuid(); var reader = new Reader(head);
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["BackgroundReadCache:DataDirectory"] = Path.Combine(output, "data"), ["BackgroundReadCache:IntervalSeconds"] = "300" }).Build();
await using var provider = new ServiceCollection().AddSingleton<IPluginProjectContext>(new Projects(repo)).AddSingleton<IPluginProjectAvailability>(new Availability()).AddSingleton<IGitWorktreeSummaryReader>(reader).BuildServiceProvider();
var scopes = provider.GetRequiredService<IServiceScopeFactory>();
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
JsonObject View(WorktreeCatalog cache) => cache.ObserveCatalog(project, repo);
JsonObject Row(WorktreeCatalog cache, string name) => View(cache)["snapshot"]!["worktrees"]!.AsArray().OfType<JsonObject>().Single(row => Path.GetFileName(row["path"]!.GetValue<string>()) == name);
using (var cache = new WorktreeCatalog(scopes, config))
{
    try {
    cache.ObserveCatalog(project, repo); await cache.StartAsync(stop.Token);
    await reader.SlowStarted.Task.WaitAsync(stop.Token);
    Console.WriteLine("Initial inventory and early result published; slow row active.");
    Require(View(cache)["loaded"]!.GetValue<bool>(), "Initial list waited for slow worktree");
    Require(Row(cache, "repository")["summary"]!["state"]!.GetValue<string>() == "Ready", "Early result not persisted before slow sibling");
    Require(Path.GetFileName(View(cache)["activePath"]!.GetValue<string>()) == "slow", "Active worktree not projected");
    Require(Row(cache,"zlast")["gitPending"]!.GetValue<bool>(), "Queued sibling not distinct from active");
    reader.Release.TrySetResult();
    await Until(() => Row(cache,"zlast")["gitPending"]!.GetValue<bool>() == false);
    Require(Row(cache,"slow")["gitError"] is not null && Row(cache,"zlast")["summary"]!["state"]!.GetValue<string>() == "Ready", "Slow failure discarded independent result");
    var before = Row(cache,"repository")["summary"]!["observedAt"]!.ToJsonString();
    reader.FailRoot = true; cache.ObserveCatalog(project,repo,true);
    await Until(() => Row(cache,"repository")["gitError"] is not null);
    Require(Row(cache,"repository")["summary"]!["observedAt"]!.ToJsonString() == before, "Error advanced last-good timestamp");
    } finally { reader.Release.TrySetResult(); await cache.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); }
}
using (var restored = new WorktreeCatalog(scopes, config))
{
    var beforeRestart = reader.Calls;
    try {
    Require(View(restored)["loaded"]!.GetValue<bool>(), "Restart lost already persisted rows");
    await restored.StartAsync(stop.Token);
    await Until(() => reader.Calls > beforeRestart && View(restored)["snapshot"]!["worktrees"]!.AsArray().All(row => row!["gitPending"]!.GetValue<bool>() == false));
    } finally { await restored.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); }
}
Require(reader.FullReads == 0 && reader.MaxActive == 1, "Full scan or unbounded concurrency used");
Console.WriteLine("PASS first incremental fixture; starting cross-project/cancellation fixture.");
await AdvancedChecks.RunAsync(output);
Console.WriteLine("PASS incremental real Git inventory: early list/result while delayed sibling, active/queued, independent error, last-good time, restart, 0 full reads/max1. " + output);

async Task Until(Func<bool> ready) { while(!ready()) { stop.Token.ThrowIfCancellationRequested(); await Task.Delay(20,stop.Token); } }
static void Require(bool good,string message) { if(!good)throw new Exception(message); }
static async Task<string> Git(string root,params string[] args) { var start=new ProcessStartInfo("git"){WorkingDirectory=root,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var arg in args)start.ArgumentList.Add(arg);using var p=Process.Start(start)!;var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();await p.WaitForExitAsync();if(p.ExitCode!=0)throw new Exception(await error);return (await output).Trim(); }
sealed class Projects(string repo):IPluginProjectContext {
    public Task<string> RepositoryAsync(Guid project,CancellationToken token)=>Task.FromResult(repo);
    public Task DemandIdleAsync(Guid project,string path,CancellationToken token)=>Task.CompletedTask;
}
sealed class Availability:IPluginProjectAvailability { public Task<bool> EnabledAsync(string plugin,Guid project,CancellationToken token)=>Task.FromResult(true); }
sealed class Reader(string head):IGitWorktreeSummaryReader {
    public TaskCompletionSource SlowStarted=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int FullReads,Calls,MaxActive,active;public bool FailRoot;
    public Task<GitWorktreeListing> ReadAsync(string root,CancellationToken token){FullReads++;throw new Exception("Forbidden full reader");}
    public async Task<GitWorktreeListEntry> ReadWorktreeAsync(string root,string path,CancellationToken token){
        Interlocked.Increment(ref Calls);var n=Interlocked.Increment(ref active);MaxActive=Math.Max(MaxActive,n);
        try { var name=Path.GetFileName(path);if(name=="slow"){SlowStarted.TrySetResult();await Release.Task.WaitAsync(token);throw new IOException("Owned fixture sharing failure");}
          if(name=="repository"&&FailRoot)throw new IOException("Owned fixture unavailable");
          return new(path,true,head,name=="repository"?"main":name,name=="repository",false,false,new("Ready",null,true,false,0,false,null,"None",null,null,null,DateTimeOffset.UtcNow));
        } finally {Interlocked.Decrement(ref active);}
    }
}
