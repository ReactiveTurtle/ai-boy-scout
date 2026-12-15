using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace PluginReloadSpike;

internal static class UnloadDiagnosis
{
    public static async Task RunAsync(string root)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = deadline.Token;
        var data = Path.Combine(root, "diagnosis-data"); Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "user-state.txt"), "intent-preserved", token);
        var host = new ProbeHost(Guid.NewGuid().ToString("N"), data);
        var results = new List<object>();
        var specimens = new List<(string Name, WeakReference Context)>();
        foreach (var (name, folder, route) in new[]
        {
            ("di-workers-only", "v1", false),
            ("implicit-service-parameter", "v1", true),
            ("explicit-service-parameter", "v1-explicit", true),
            ("explicit-service-and-owned-json", "v1-owned-json", true)
        })
        {
            var weak = await ExerciseAsync(Path.Combine(root, folder), host, route, token);
            specimens.Add((name, weak));
        }
        // Measure outside all activation/disposal continuation stacks. Awaiting a task can resume inline
        // from its producer's SetResult while that producer still has plugin locals on its stack.
        // This is not JSON cache expiry (1000 ms), nor a private-cache clear.
        await Task.Delay(50, token);
        var failures = new List<string>();
        foreach (var (name, weak) in specimens)
        {
            for (var attempt = 0; attempt < 20 && weak.IsAlive; attempt++) Collect();
            var cacheRoots = ReadBindingCacheRoots(weak);
            var jsonAccessorRoots = ReadJsonAccessorRoots(weak);
            var result = new { name, collectibleUnloaded = !weak.IsAlive, cacheRoots, jsonAccessorRoots };
            results.Add(result);
            Console.WriteLine(JsonSerializer.Serialize(result));
            if ((name is "di-workers-only" or "explicit-service-and-owned-json") && weak.IsAlive)
                failures.Add(name + " still holds its assembly context");
            if (name == "implicit-service-parameter" && !cacheRoots.Any(value => value.Contains("ProbeScope", StringComparison.Ordinal)))
                failures.Add("Implicit parameter retention root was not reproduced");
            if (name == "explicit-service-parameter" && (cacheRoots.Any(value => value.Contains("ProbeScope", StringComparison.Ordinal)) ||
                !jsonAccessorRoots.Any(value => value.Contains("PluginReply", StringComparison.Ordinal))))
                failures.Add("Explicit binding control did not isolate the JSON accessor root");
        }
        await File.WriteAllTextAsync(Path.Combine(root, "unload-diagnosis.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }), token);
        if (failures.Count > 0) throw new Exception("Unload diagnosis failed: " + string.Join("; ", failures) + ". Evidence: " + root);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> ExerciseAsync(string directory, ProbeHost host, bool route, CancellationToken token)
    {
        var generation = Generation.Load(directory, host, mapRoutes: route);
        var weak = generation.LoadContext;
        try
        {
            await generation.StartAsync(token);
            if (route)
            {
                await using var scope = generation.Services.CreateAsyncScope();
                using var body = new MemoryStream();
                var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
                context.Request.Method = "GET"; context.Request.Path = "/version"; context.Response.Body = body;
                await generation.InvokeAsync(context);
                if (context.Response.StatusCode != 200 || body.Length == 0) throw new Exception("Diagnosis route did not execute");
                // Release the owned test context; do not clear any process-wide framework cache.
                context.SetEndpoint(null); context.RequestServices = null!; context.Request.RouteValues.Clear();
            }
        }
        finally { await generation.StopAsync(token); await generation.DisposeAsync(); }
        return weak;
    }

    // Diagnostics only: read existing static cache roots and return strings, never mutate private framework state.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string[] ReadBindingCacheRoots(WeakReference weak)
    {
        var target = weak.Target;
        if (target is null) return [];
        var cacheType = typeof(RequestDelegateFactory).Assembly.GetType("Microsoft.AspNetCore.Http.ParameterBindingMethodCache");
        var cache = cacheType?.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
        if (cache is null) return ["Binding cache diagnostic unavailable; do not infer absence of roots."];
        var roots = new List<string>();
        foreach (var field in cacheType!.GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            if (field.GetValue(cache) is IDictionary dictionary)
                foreach (var key in dictionary.Keys)
                    if (key is Type type && ReferenceEquals(AssemblyLoadContext.GetLoadContext(type.Assembly), target))
                        roots.Add(cacheType.FullName + ".Instance." + field.Name + " -> " + type.FullName);
        return roots.ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string[] ReadJsonAccessorRoots(WeakReference weak)
    {
        var target = weak.Target;
        if (target is null) return [];
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var accessor = typeof(DefaultJsonTypeInfoResolver).GetField("s_memberAccessor", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        var wrapper = accessor?.GetType().GetField("_cache", flags)?.GetValue(accessor);
        if (wrapper?.GetType().GetField("_cache", flags)?.GetValue(wrapper) is not IDictionary dictionary)
            return ["JSON accessor diagnostic unavailable; do not infer absence of roots."];
        var roots = new List<string>();
        foreach (var key in dictionary.Keys)
            if (key is ITuple tuple)
                for (var index = 0; index < tuple.Length; index++)
                {
                    var type = tuple[index] as Type ?? (tuple[index] as MemberInfo)?.DeclaringType;
                    if (type is not null && ReferenceEquals(AssemblyLoadContext.GetLoadContext(type.Assembly), target))
                        roots.Add("DefaultJsonTypeInfoResolver.s_memberAccessor._cache._cache -> " + type.FullName);
                }
        return roots.Distinct().ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Collect() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
}
