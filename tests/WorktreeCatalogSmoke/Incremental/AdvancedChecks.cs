using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;

internal static class AdvancedChecks
{
    public static async Task RunAsync(string output)
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var roots = new Dictionary<Guid, string> { [a] = Path.Combine(output,"fair-a"), [b] = Path.Combine(output,"fair-b") };
        foreach (var root in roots.Values)
        {
            Directory.CreateDirectory(root);
            await Git(root,"init","--initial-branch=main");
            await Git(root,"-c","user.name=fixture","-c","user.email=fixture@example.invalid","commit","--allow-empty","-m","baseline");
        }
        var sibling = Path.Combine(output,"fair-sibling");
        await Git(roots[a],"worktree","add","--no-track","-b","sibling",sibling);
        var head = (await TodoGraph.PluginSupport.PluginGit.Required(roots[a],["rev-parse","HEAD"],CancellationToken.None)).Trim();
        var reader = new ControlledReader(roots[a],sibling,head);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["BackgroundReadCache:DataDirectory"] = Path.Combine(output,"fair-data"), ["BackgroundReadCache:IntervalSeconds"] = "300"
        }).Build();
        await using var provider = new ServiceCollection().AddSingleton<IPluginProjectContext>(new Projects(roots))
            .AddSingleton<IPluginProjectAvailability>(new Availability()).AddSingleton<IGitWorktreeSummaryReader>(reader).BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        JsonObject View(WorktreeCatalog cache,Guid id) => cache.ObserveCatalog(id,roots[id]);
        async Task Until(Func<bool> ready) { while(!ready())await Task.Delay(20,limit.Token); }
        using (var cache = new WorktreeCatalog(scopes,config))
        {
            try
            {
                Console.WriteLine("Advanced: starting owner worker. " + output);
                View(cache,a); await cache.StartAsync(limit.Token);
                Console.WriteLine("Advanced: owner started; waiting for root read.");
                await reader.RootStarted.Task.WaitAsync(limit.Token);
                // Repeated API calls coalesce with the worker, not a second reader.
                await Task.WhenAll(Enumerable.Range(0,8).Select(i=>Task.Run(()=>View(cache,i%2==0?a:b),limit.Token)));
                Console.WriteLine("Advanced: root delayed; competing API contexts registered.");
                reader.ReleaseRoot.TrySetResult();
                await reader.SiblingStarted.Task.WaitAsync(TimeSpan.FromSeconds(20),limit.Token);
                Require(View(cache,b)["loaded"]!.GetValue<bool>(),"Other project inventory starved behind the current pass");
                Require(View(cache,b)["activePath"] is null,"Active path leaked across projects");
                Console.WriteLine("Advanced: sibling delayed; other project inventory published.");
                await Git(roots[a],"worktree","add","--no-track","-b","zadded",Path.Combine(output,"zadded"));
                // Stop must cancel the actual active read and free the single slot.
            }
            finally {
                Console.WriteLine("Advanced: stopping. Paths="+string.Join("|",reader.Paths));
                Console.WriteLine(cache.Watches(a).ToJsonString());Console.WriteLine(cache.Watches(b).ToJsonString());
                await cache.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
                Console.WriteLine("Advanced: stopped.");
            }
            Require(reader.Active==0 && reader.Cancelled==1,"Stop did not cancel and release active reader");
            Require(View(cache,a)["activePath"] is null,"Cancelled active marker survived stop");
        }
        reader.Block=false;
        using (var restored = new WorktreeCatalog(scopes,config))
        {
            try
            {
                await restored.StartAsync(limit.Token);
                await Until(()=>roots.Keys.All(id=>View(restored,id)["snapshot"] is JsonObject snapshot && snapshot["worktrees"]!.AsArray().All(row=>row!["gitPending"]!.GetValue<bool>()==false)) &&
                    View(restored,a)["snapshot"]!["worktrees"]!.AsArray().Count==3);
                Require(reader.Paths.Count(path=>path==roots[a])==1,"Completed sibling was reread on continuation/restart");
                Require(reader.Paths.Contains(Path.Combine(output,"zadded")),"Changed inventory did not enqueue a new worktree");
            }
            finally { await restored.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); }
        }
        Require(reader.MaxActive==1 && reader.FullReads==0,"Multiple projects/API exceeded single targeted reader");
        Console.WriteLine("PASS shared API/worker max1; other-project inventory fairness; stop cancels/frees active slot; restart reconciles newly registered row without rereading completed sibling.");
    }
    private static void Require(bool good,string message) { if(!good)throw new Exception(message); }
    private static async Task Git(string root,params string[] args)
    {
        var start=new ProcessStartInfo("git"){WorkingDirectory=root,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();await output;if(process.ExitCode!=0)throw new Exception(await error);
    }
    private sealed class Projects(Dictionary<Guid,string> roots):IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project,CancellationToken token)=>Task.FromResult(roots[project]);
        public Task DemandIdleAsync(Guid project,string path,CancellationToken token)=>Task.CompletedTask;
    }
    private sealed class Availability:IPluginProjectAvailability { public Task<bool> EnabledAsync(string plugin,Guid project,CancellationToken token)=>Task.FromResult(true); }
    private sealed class ControlledReader(string root,string sibling,string head):IGitWorktreeSummaryReader
    {
        public TaskCompletionSource RootStarted=new(TaskCreationOptions.RunContinuationsAsynchronously),ReleaseRoot=new(TaskCreationOptions.RunContinuationsAsynchronously),SiblingStarted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> Paths=new(); public bool Block=true;public int Active,MaxActive,Cancelled,FullReads;
        public Task<GitWorktreeListing> ReadAsync(string root,CancellationToken token) { FullReads++;throw new Exception("Forbidden full reader"); }
        public async Task<GitWorktreeListEntry> ReadWorktreeAsync(string repository,string path,CancellationToken token)
        {
            var n=Interlocked.Increment(ref Active);MaxActive=Math.Max(MaxActive,n);Paths.Enqueue(path);
            try
            {
                if(Block&&path==root) { RootStarted.TrySetResult();await ReleaseRoot.Task.WaitAsync(token); }
                if(Block&&path==sibling) { SiblingStarted.TrySetResult();await Task.Delay(Timeout.Infinite,token); }
                return new(path,true,head,path==repository?"main":path==sibling?"sibling":"zadded",path==repository,false,false,new("Ready",null,true,false,0,false,null,"None",null,null,null,DateTimeOffset.UtcNow));
            }
            catch(OperationCanceledException) { Interlocked.Increment(ref Cancelled);throw; }
            finally { Interlocked.Decrement(ref Active); }
        }
    }
}
