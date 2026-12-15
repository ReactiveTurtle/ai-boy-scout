using System.Diagnostics;
using System.Runtime.CompilerServices;
using McMaster.NETCore.Plugins;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using PluginReloadProbe;

namespace PluginReloadSpike;

// Disposable DI + ASP.NET routing per generation. Never used by the real AppHost.
internal sealed class Generation : IAsyncDisposable
{
    private PluginLoader? loader;
    private ServiceProvider? services;
    private RequestDelegate? pipeline;
    private DiagnosticListener? diagnostics;
    private IHostedService[] workers = [];
    public WeakReference LoadContext { get; private set; } = null!;
    public IServiceProvider Services => services ?? throw new ObjectDisposedException(nameof(Generation));
    public Task InvokeAsync(HttpContext context) => pipeline!(context);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Generation Load(string directory, IProbeHost host, bool mapRoutes = true)
    {
        var generation = new Generation();
        try
        {
            generation.loader = PluginLoader.CreateFromAssemblyFile(Path.Combine(directory, "ReloadablePlugin.dll"),
                sharedTypes: [typeof(ITodoGraphPlugin), typeof(IServiceCollection), typeof(IEndpointRouteBuilder), typeof(IProbeHost)],
                configure: config => { config.IsUnloadable = true; config.LoadInMemory = true; });
            generation.LoadContext = new(generation.loader.LoadContext, trackResurrection: true);
            var type = generation.loader.LoadDefaultAssembly().GetExportedTypes().Single(value => typeof(ITodoGraphPlugin).IsAssignableFrom(value));
            var plugin = (ITodoGraphPlugin)Activator.CreateInstance(type)!;
            var registrations = new ServiceCollection();
            registrations.AddLogging(options => options.ClearProviders());
            registrations.AddRouting();
            registrations.AddMetrics();
            generation.diagnostics = new DiagnosticListener("PluginReloadSpike");
            registrations.AddSingleton<DiagnosticListener>(generation.diagnostics);
            registrations.AddSingleton<DiagnosticSource>(generation.diagnostics);
            registrations.AddSingleton(host); // Only the explicit test bridge, never a generic root-provider fallback.
            plugin.ConfigureServices(registrations);
            generation.services = registrations.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            generation.workers = generation.services.GetServices<IHostedService>().ToArray();
            if (mapRoutes)
            {
                var builder = new ApplicationBuilder(generation.services);
                builder.UseRouting();
                builder.UseEndpoints(plugin.MapEndpoints);
                generation.pipeline = builder.Build();
            }
            return generation;
        }
        catch { generation.DisposeAsync().AsTask().GetAwaiter().GetResult(); throw; }
    }

    public async Task StartAsync(CancellationToken token)
    {
        foreach (var worker in workers) await worker.StartAsync(token);
    }

    public async Task StopAsync(CancellationToken token)
    {
        foreach (var worker in workers.Reverse())
        {
            await worker.StopAsync(token);
            // BackgroundService.StopAsync may return on timeout while ExecuteAsync still runs.
            if (worker is BackgroundService { ExecuteTask: { } execution }) await execution.WaitAsync(token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        pipeline = null;
        workers = [];
        if (services is { } owned) { services = null; await owned.DisposeAsync(); }
        diagnostics?.Dispose();
        diagnostics = null;
        loader?.Dispose();
        loader = null;
    }
}
