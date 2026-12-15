// Bounded standalone adaptation of dotnet/runtime#135441. Never load into a
// server/test host: this intentionally exercises a suspected runtime heap bug.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var library = args[0]; var mode = args[1];
if (mode is not ("control" or "repro")) throw new ArgumentException("control|repro");
Console.WriteLine("RUNTIME=" + RuntimeInformation.FrameworkDescription + "; ARCH=" + RuntimeInformation.ProcessArchitecture);
var touched = new ManualResetEventSlim(); var release = new ManualResetEventSlim(); Thread? holder = null;
var old = StartOld();
for (int i = 0; old.IsAlive && i < 200; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
Console.WriteLine("OLD_COLLECTED=" + !old.IsAlive);
if (old.IsAlive) return 3;
var next = Load(library, out var context);
Call(next,"ProbeLib.Probe","TouchAll"); Call(next,"ProbeLib.Tls","Touch");
var countBad = next.GetType("ProbeLib.Probe")!.GetMethod("CountBad")!;
Console.WriteLine("BAD_BEFORE=" + countBad.Invoke(null,null));
if (mode == "repro") { release.Set(); if(!holder!.Join(TimeSpan.FromSeconds(3))) return 4; }
for (int i = 0; i < 5; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
var junk = new object[200000]; for(int i=0;i<junk.Length;i++)junk[i]=new byte[48];
GC.Collect(); var bad=(int)countBad.Invoke(null,null)!;
Console.WriteLine("BAD_AFTER=" + bad);
GC.KeepAlive(junk); GC.KeepAlive(context);
return bad == 0 ? 0 : 2;

[MethodImpl(MethodImplOptions.NoInlining)]
WeakReference StartOld()
{
    var cell=new Assembly?[]{Load(library,out var context)};
    holder=new Thread(()=>{TouchAndForget(cell);touched.Set();release.Wait();}){IsBackground=true,Name="isolated-tls-probe-holder"};
    holder.Start();if(!touched.Wait(TimeSpan.FromSeconds(3)))throw new TimeoutException("TLS holder");
    var weak=new WeakReference(context);context.Unload();return weak;
}
[MethodImpl(MethodImplOptions.NoInlining)]
static void TouchAndForget(Assembly?[] cell){Call(cell[0]!,"ProbeLib.Tls","Touch");cell[0]=null;}
static Assembly Load(string path,out AssemblyLoadContext context)
{context=new AssemblyLoadContext("probe-"+Guid.NewGuid(),isCollectible:true);return context.LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));}
static void Call(Assembly assembly,string type,string method)=>assembly.GetType(type)!.GetMethod(method)!.Invoke(null,null);
