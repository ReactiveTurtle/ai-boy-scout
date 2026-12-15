using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using System.Diagnostics;

internal static class PrivateCacheDiagnosis
{
    internal static async Task CaptureOwnedDumpAsync(string output)
    {
        if (Environment.GetEnvironmentVariable("PLUGIN_MIGRATION_DUMP_TOOL") is not { Length: > 0 } tool) return;
        if (!Path.IsPathFullyQualified(tool) || !File.Exists(tool)) throw new InvalidOperationException("Diagnostic tool path must be an explicit installed local tool");
        var start = new ProcessStartInfo(tool) { UseShellExecute = false };
        foreach (var argument in new[] { "collect", "--process-id", Environment.ProcessId.ToString(), "--type", "Heap", "--output", Path.Combine(output, "owned-unload.dmp") }) start.ArgumentList.Add(argument);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var process = Process.Start(start)!; await process.WaitForExitAsync(deadline.Token);
        if (process.ExitCode != 0) throw new InvalidOperationException("Owned-process dump collection failed; original unload failure was already recorded");
    }
    // Read-only diagnostic. Never clear framework caches to manufacture collection.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static string[] Read()
    {
        var roots = new List<string>(); const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(RequestDelegateFactory).Assembly.GetType("Microsoft.AspNetCore.Http.ParameterBindingMethodCache");
        var cache = type?.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
        if (cache is null) roots.Add("Binding-cache diagnostic unavailable");
        else foreach (var field in type!.GetFields(instance))
            if (field.GetValue(cache) is IDictionary dictionary)
                foreach (var key in dictionary.Keys)
                    if (key is Type { IsCollectible: true } privateType) roots.Add("Binding cache " + field.Name + " -> " + privateType.FullName);
        var accessor = typeof(DefaultJsonTypeInfoResolver).GetField("s_memberAccessor", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        var wrapper = accessor?.GetType().GetField("_cache", instance)?.GetValue(accessor);
        if (wrapper?.GetType().GetField("_cache", instance)?.GetValue(wrapper) is not IDictionary accessors) roots.Add("JSON-cache diagnostic unavailable");
        else foreach (var key in accessors.Keys)
            if (key is ITuple tuple)
                for (var index = 0; index < tuple.Length; index++)
                {
                    var memberType = tuple[index] as Type ?? (tuple[index] as MemberInfo)?.DeclaringType;
                    if (memberType?.IsCollectible == true) roots.Add("JSON accessor cache -> " + memberType.FullName);
                }
        var instructions = typeof(System.Linq.Expressions.Expression).Assembly.GetType("System.Linq.Expressions.Interpreter.InstructionList");
        if (instructions?.GetField("s_loadFields", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) is IDictionary fields)
            foreach (var key in fields.Keys)
                if (key is FieldInfo { DeclaringType.IsCollectible: true } field)
                    roots.Add("Expression interpreter field cache -> " + field.DeclaringType!.FullName + "." + field.Name);
        return roots.Distinct().ToArray();
    }
}
