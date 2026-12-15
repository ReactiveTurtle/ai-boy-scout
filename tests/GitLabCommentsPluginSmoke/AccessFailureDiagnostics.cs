using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Text.Json;

// Fixture-only first-chance evidence: do not retry, suppress or change production IO.
internal sealed class AccessFailureDiagnostics : IDisposable
{
    private readonly string path;
    private readonly ConcurrentQueue<object> failures = new();
    public AccessFailureDiagnostics(string output)
    {
        path = Path.Combine(output, "actions-access-failures.json");
        AppDomain.CurrentDomain.FirstChanceException += Observe;
    }
    private void Observe(object? sender, FirstChanceExceptionEventArgs args)
    {
        if (args.Exception is not UnauthorizedAccessException || failures.Count >= 30) return;
        failures.Enqueue(new { at = DateTimeOffset.UtcNow, args.Exception.HResult, args.Exception.Message, args.Exception.StackTrace });
    }
    public void Dispose()
    {
        AppDomain.CurrentDomain.FirstChanceException -= Observe;
        File.WriteAllText(path, JsonSerializer.Serialize(failures.ToArray(), new JsonSerializerOptions { WriteIndented = true }));
    }
}
