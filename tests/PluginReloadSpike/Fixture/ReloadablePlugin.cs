using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;
using PluginReloadProbe;

namespace PluginReloadFixture;

public sealed class ReloadablePlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<PluginState>();
        services.AddScoped<ProbeScope>();
        services.AddScoped<IProbeCapability, ProbeCapability>();
        services.AddHostedService<ProbeWorker>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
#if OWNED_JSON_METADATA
        endpoints.MapGet("/version", ([FromServices] ProbeScope scope) => Results.Json(PluginReply.From(scope.Read()), ProbeJsonContext.Default.PluginReply));
        endpoints.MapGet("/hold", async ([FromServices] ProbeScope scope, CancellationToken token) => Results.Json(PluginReply.From(await scope.HoldAsync(token)), ProbeJsonContext.Default.PluginReply));
#elif EXPLICIT_SERVICE_BINDING
        endpoints.MapGet("/version", ([FromServices] ProbeScope scope) => PluginReply.From(scope.Read()));
        endpoints.MapGet("/hold", async ([FromServices] ProbeScope scope, CancellationToken token) => PluginReply.From(await scope.HoldAsync(token)));
#else
        endpoints.MapGet("/version", (ProbeScope scope) => PluginReply.From(scope.Read()));
        endpoints.MapGet("/hold", async (ProbeScope scope, CancellationToken token) => PluginReply.From(await scope.HoldAsync(token)));
#endif
#if RELOAD_V2
        endpoints.MapGet("/new-only", () => "new-route");
#else
        endpoints.MapGet("/old-only", () => "old-route");
#endif
    }
}

public sealed class PluginState(IProbeHost host) : IDisposable
{
    public static string Version => typeof(PluginState).Assembly.GetName().Version!.ToString();
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public void Dispose() => host.Record("singleton-disposed", Version);
}

public sealed class ProbeScope(PluginState state, IProbeHost host) : IDisposable
{
    private readonly string id = Guid.NewGuid().ToString("N");
    public ProbeReply Read() => new(PluginState.Version, state.Id, id, host.CoreId,
        File.ReadAllText(Path.Combine(host.DataDirectory, "user-state.txt")));

    public async Task<ProbeReply> HoldAsync(CancellationToken token)
    {
        await host.WaitAsync("call:" + PluginState.Version, token);
        return Read();
    }

    public void Dispose() => host.Record("scope-disposed", PluginState.Version);
}

public sealed class ProbeCapability(ProbeScope scope) : IProbeCapability
{
    public ProbeReply Read() => scope.Read();
    public Task<ProbeReply> HoldAsync(CancellationToken token) => scope.HoldAsync(token);
}

// Exercise plugin-owned HTTP DTO types as well as the shared host-capability contract.
public sealed record PluginReply(string Version, string SingletonId, string ScopeId, string CoreId, string DurableState)
{
    public static PluginReply From(ProbeReply value) => new(value.Version, value.SingletonId, value.ScopeId, value.CoreId, value.DurableState);
}

#if OWNED_JSON_METADATA
// Standard System.Text.Json source generator: the metadata and DTO remain in the plugin ALC.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PluginReply))]
internal partial class ProbeJsonContext : JsonSerializerContext;
#endif

public sealed class ProbeWorker(IProbeHost host, PluginState state) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        host.Record("worker-started", PluginState.Version);
        try { await Task.Delay(Timeout.Infinite, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            // Deliberately controllable non-cooperative shutdown, owned by this fixture only.
            await host.WaitAsync("worker-stop:" + PluginState.Version, CancellationToken.None);
            host.Record("worker-stopped", PluginState.Version);
            GC.KeepAlive(state);
        }
    }

    public override void Dispose()
    {
        host.Record("worker-disposed", PluginState.Version);
        base.Dispose();
    }
}
