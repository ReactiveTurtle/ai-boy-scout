using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PluginReloadProbe;

namespace PluginReloadSpike;

// Deliberately test-only: no production package installer, authorization, dependency graph or queue.
internal sealed class ReloadSlot(ProbeHost host) : IAsyncDisposable
{
    private readonly object sync = new();
    private readonly SemaphoreSlim reload = new(1, 1);
    private Generation? current;
    private int users;
    private string state = "empty";
    private TaskCompletionSource drained = Completed();
    public string State { get { lock (sync) return state; } }

    public async Task StartAsync(string directory, CancellationToken token)
    {
        var next = Generation.Load(directory, host);
        try { await next.StartAsync(token); }
        catch
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await next.StopAsync(cleanup.Token);
            await next.DisposeAsync();
            throw;
        }
        lock (sync) { current = next; state = "running"; }
    }

    private Lease? Acquire()
    {
        lock (sync)
        {
            if (state != "running" || current is null) return null;
            if (users++ == 0) drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return new(this, current);
        }
    }

    private void Release()
    {
        lock (sync) { if (--users == 0) drained.TrySetResult(); }
    }

    public async Task InvokeAsync(HttpContext context)
    {
        using var lease = Acquire();
        if (lease is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsync("Plugin reload: " + State, context.RequestAborted);
            return;
        }
        var previousServices = context.RequestServices;
        var previousEndpoint = context.GetEndpoint();
        var previousValues = context.Request.RouteValues;
        await using var scope = lease.Generation.Services.CreateAsyncScope();
        try
        {
            context.RequestServices = scope.ServiceProvider;
            context.SetEndpoint(null);
            context.Request.RouteValues = new();
            await lease.Generation.InvokeAsync(context);
        }
        finally
        {
            context.RequestServices = previousServices;
            context.SetEndpoint(previousEndpoint);
            context.Request.RouteValues = previousValues;
        }
    }

    public async Task<ProbeReply> CapabilityAsync(bool hold, CancellationToken token)
    {
        using var lease = Acquire() ?? throw new InvalidOperationException("Plugin reload: " + State);
        await using var scope = lease.Generation.Services.CreateAsyncScope();
        var capability = scope.ServiceProvider.GetRequiredService<IProbeCapability>();
        return hold ? await capability.HoldAsync(token) : capability.Read();
    }

    public async Task<ReloadResult> TryReloadAsync(string directory, TimeSpan timeout, CancellationToken token)
    {
        // Reject an invalid candidate before affecting the old generation. Full package checks are out of scope.
        if (!File.Exists(Path.Combine(directory, "ReloadablePlugin.dll"))) return new("invalid-package", null);
        await reload.WaitAsync(token);
        try
        {
            Generation old;
            Task wait;
            lock (sync)
            {
                old = current ?? throw new InvalidOperationException("No running generation");
                if (state == "running") state = "draining";
                wait = drained.Task;
            }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
            try { await wait.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // Workers have not been stopped, so the old generation can continue unchanged.
                lock (sync) state = "running";
                return new("busy-calls", null);
            }
            lock (sync) state = "stopping";
            try { await old.StopAsync(deadline.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                lock (sync) state = "blocked-worker";
                return new("busy-worker", null); // Do not dispose live code or start another writer.
            }
            var weak = old.LoadContext;
            await old.DisposeAsync();
            lock (sync) { current = null; state = "loading"; }
            try
            {
                await StartAsync(directory, token);
                return new("reloaded", weak);
            }
            catch
            {
                // No automatic rollback after any new plugin code could have run.
                lock (sync) state = "failed-new-generation";
                throw;
            }
        }
        finally { reload.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        host.ReleaseAll();
        Generation? old;
        Task wait;
        lock (sync) { state = "stopping"; old = current; wait = drained.Task; }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await wait.WaitAsync(deadline.Token);
        if (old is not null) { await old.StopAsync(deadline.Token); await old.DisposeAsync(); }
        lock (sync) current = null;
        reload.Dispose();
    }

    private static TaskCompletionSource Completed()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        result.SetResult(); return result;
    }

    private sealed class Lease(ReloadSlot owner, Generation generation) : IDisposable
    {
        public Generation Generation => generation;
        public void Dispose() => owner.Release();
    }
}

internal sealed record ReloadResult(string State, WeakReference? PreviousContext);
