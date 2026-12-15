using Common.Processes;
using ModuleContracts.Applications;

namespace ApplicationLaunch.Runtime;

internal sealed class ManagedApplicationProcess(WindowsApplicationProcess process, ApplicationProcessRequest request,
    HttpClient http, TimeProvider clock, Action<Guid> removed) : IManagedApplicationProcess
{
    internal Guid Id { get; } = Guid.NewGuid();
    private readonly object gate = new();
    private bool disposed;
    public ApplicationProcessSnapshot Read()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var ids = process.ProcessIds();
            var listeners = TcpListenerReader.Read(request.Ports);
            var ports = request.Ports.Select(port => new ApplicationProcessPort(port,
                !listeners.TryGetValue(port, out var owners) ? "Free" : owners.All(owner => ids.Contains(owner.Pid)) ? "Owned" : "Occupied",
                (owners ?? []).Select(owner => new ApplicationProcessPortOwner(owner.Pid, owner.Name)).ToArray())).ToArray();
            var state = ids.Length == 0 ? process.Stopped ? "Stopped" : process.ExitCode is not (null or 0) ? "Failed" : "Exited" :
                process.Stopped ? "Stopping" : ports.Any(port => port.State == "Occupied") ? "Conflict" : ports.All(port => port.State == "Owned") ? "Running" : "Starting";
            return new(Id, request.ProjectId, request.OwnerId, request.WorktreePath, process.Pid, ids, process.ExitCode, state, ports, process.Output);
        }
    }
    public async Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token)
    {
        if (probe.Port is < 1 or > 65535 || probe.ExpectedStatus is < 200 or > 299 || probe.TimeoutSeconds is < 1 or > 10 ||
            probe.Path is not { Length: > 0 and <= 512 } || !probe.Path.StartsWith('/') || probe.Path.StartsWith("//", StringComparison.Ordinal) ||
            probe.Path.Any(value => char.IsControl(value) || value is '?' or '#' or '\\')) throw new ArgumentException("Некорректная loopback HTTP-проверка.");
        var url = $"http://127.0.0.1:{probe.Port}{probe.Path}";
        ApplicationProbeResult Result(string state, int? status = null, string? error = null) => new(Id, url, state, status, error, clock.GetUtcNow());
        if (!request.Ports.Contains(probe.Port)) return Result("Unavailable", error: "Порт не объявлен этим запуском.");
        if (!Owns(probe.Port)) return Result("Unconfirmed", error: "Принадлежность порта управляемому процессу не подтверждена.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(probe.TimeoutSeconds));
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!Owns(probe.Port)) return Result("Superseded", error: "Процесс или владелец порта изменился.");
            return Result((int)response.StatusCode == probe.ExpectedStatus ? "Passed" : "Failed", (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Result("TimedOut"); }
        catch (HttpRequestException) { return Result("Failed", error: "HTTP-запрос не выполнен."); }
    }
    private bool Owns(int port)
    {
        lock (gate)
        {
            if (disposed || process.Stopped) return false;
            var ids = process.ProcessIds(); var owners = TcpListenerReader.Read([port]).GetValueOrDefault(port) ?? [];
            return ids.Length > 0 && owners.Length > 0 && owners.All(owner => ids.Contains(owner.Pid));
        }
    }
    public void Stop() { lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); process.Stop(); } }
    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; process.Dispose(); removed(Id); } }
}
