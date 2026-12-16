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
using ModuleContracts.Applications;
using Microsoft.Extensions.Configuration;

namespace TodoGraph.Plugins.Host;

internal sealed class IsolatedPluginGeneration : IAsyncDisposable
{
    internal Guid Id { get; } = Guid.NewGuid();
    private PluginLoader? loader;
    private IHost? host;
    private Task? shutdown;
    private RequestDelegate? pipeline;
    private DiagnosticListener? diagnostics;
    private IHostedService[] workers = [];
    internal string? AssignmentGuardContract { get; private set; }
    internal IsolatedLaunchCapabilities? LaunchEngineCapabilities { get; private set; }
    internal bool LaunchProviderSupportsIndependentComponents { get; private set; }
    internal IReadOnlyList<ApplicationComponentAction> LaunchProviderComponentActions { get; private set; } = [];
    internal WeakReference Context { get; private set; } = null!;
    internal IServiceProvider Services => host?.Services ?? throw new ObjectDisposedException(nameof(IsolatedPluginGeneration));
    internal bool IsStopping => host?.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested == true;
    internal Task InvokeAsync(HttpContext context) => pipeline!(context);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static IsolatedPluginGeneration Load(PluginCatalog catalog, PluginManifest manifest, string directory, IServiceScopeFactory hostScopes)
    {
        var generation = new IsolatedPluginGeneration();
        try
        {
            var mainAssembly = PluginCatalog.PackageChild(directory, manifest.Assembly!);
            var sharing = PluginSharedLibraries.Prepare(hostScopes, mainAssembly, directory,
                [typeof(ITodoGraphPlugin), typeof(IServiceCollection), typeof(IEndpointRouteBuilder)]);
            generation.loader = PluginLoader.CreateFromAssemblyFile(mainAssembly, sharedTypes: sharing.SharedTypes,
                configure: options => { options.IsUnloadable = true; options.LoadInMemory = true; sharing.Configure(options); });
            generation.Context = new(generation.loader.LoadContext, trackResurrection: true);
            var type = generation.loader.LoadDefaultAssembly().GetExportedTypes().Single(item => typeof(ITodoGraphPlugin).IsAssignableFrom(item) && !item.IsAbstract);
            var plugin = (ITodoGraphPlugin)Activator.CreateInstance(type)!;
            var hostBuilder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
            var services = hostBuilder.Services;
            services.AddLogging(options => options.ClearProviders()); services.AddRouting(); services.AddMetrics();
            services.AddSingleton<IHostLifetime, IsolatedHostLifetime>();
            generation.diagnostics = new DiagnosticListener("TodoGraph.IsolatedPlugin." + manifest.Id);
            services.AddSingleton<DiagnosticListener>(generation.diagnostics);
            services.AddSingleton<DiagnosticSource>(generation.diagnostics);
            services.AddScoped(_ => new IsolatedHostScope(hostScopes));
            services.AddScoped<IPluginProjectContext, IsolatedProjectContext>();
            services.AddScoped<IPluginProjectSettings, IsolatedProjectSettings>();
            services.AddSingleton<IPluginProjectScope>(new IsolatedProjectScope(catalog));
            services.AddScoped<IPluginProjectAvailability, IsolatedProjectAvailability>();
            IsolatedHostImports.Add(services, manifest.LaunchCommands is null && !manifest.Exports.Contains(IsolatedExports.LaunchEngine, StringComparer.Ordinal), hostScopes, manifest.Id, directory, generation.Id);
            using (var scope = hostScopes.CreateScope())
            {
                if (scope.ServiceProvider.GetService<IConfiguration>() is { } configuration)
                    hostBuilder.Configuration.AddInMemoryCollection(configuration.AsEnumerable());
            }
            var imported = services.ToArray();
            plugin.ConfigureServices(services);
            // An owning engine has no same-interface import (no circular call back to its root proxy).
            var added = services.Except(imported).ToArray();
            IsolatedExports.ValidateRegistrations(manifest, added);
            // Mandatory registration boundary: do not let a package replace imported capabilities or
            // export services consumed by the root host without a separately supported proxy/lease path.
            if (imported.Any(item => services.Count(candidate => ReferenceEquals(candidate, item)) != 1) ||
                added.Any(item => item.ServiceType.Assembly == typeof(ITodoGraphPlugin).Assembly && item.ServiceType != typeof(IRepositoryCommentReviews) && item.ServiceType != typeof(IPluginAssignmentGuard) && item.ServiceType != typeof(IApplicationLaunchEngine) && item.ServiceType != typeof(IApplicationLaunchProvider) && item.ServiceType != typeof(IDevelopmentChatFeature) && item.ServiceType != typeof(IPluginWorktreeMutationGuard) ||
                    item.ServiceType == typeof(IConfiguration) ||
                    item.ServiceType == typeof(IHostApplicationLifetime) || item.ServiceType == typeof(IHostLifetime) || item.ServiceType == typeof(IHost)))
                throw new InvalidOperationException("isolated-v1 не заменяет host capabilities; ModuleContracts exports требуют поддержанного явного proxy/lifetime контракта.");
            hostBuilder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
            generation.host = hostBuilder.Build();
            generation.workers = generation.Services.GetServices<IHostedService>().ToArray();
            var builder = new ApplicationBuilder(generation.Services);
            builder.UseRouting();
            builder.UseEndpoints(routes =>
            {
                var group = routes.MapGroup("");
                group.AddEndpointFilter((context, next) => catalog.GuardProjectAsync(manifest.Id, context, next));
                plugin.MapEndpoints(group);
            });
            generation.pipeline = builder.Build();
            return generation;
        }
        catch { generation.DisposeAsync().AsTask().GetAwaiter().GetResult(); throw; }
    }

    internal async Task StartAsync(PluginManifest manifest, CancellationToken token)
    {
        if (manifest.Exports.Contains(IsolatedExports.WorktreeMutationGuard, StringComparer.Ordinal))
        {
            await using var scope = Services.CreateAsyncScope();
            IsolatedExports.DemandMutationGuard(scope.ServiceProvider.GetRequiredService<IPluginWorktreeMutationGuard>(), manifest.Id);
        }
        if (manifest.Exports.Contains(IsolatedExports.AssignmentGuard, StringComparer.Ordinal))
        {
            await using var scope = Services.CreateAsyncScope();
            AssignmentGuardContract = IsolatedExports.Contract(scope.ServiceProvider.GetRequiredService<IPluginAssignmentGuard>(), manifest.Id);
        }
        if (manifest.Exports.Contains(IsolatedExports.LaunchEngine, StringComparer.Ordinal))
        {
            var engine = Services.GetRequiredService<IApplicationLaunchEngine>();
            LaunchEngineCapabilities = new(engine.Supported, engine.SupportsPackageScripts);
        }
        if (manifest.Exports.Contains(IsolatedExports.DevelopmentChatFeature, StringComparer.Ordinal)) _ = Services.GetRequiredService<IDevelopmentChatFeature>();
        if (manifest.Exports.Contains(IsolatedExports.LaunchProvider, StringComparer.Ordinal))
        {
            await using var scope = Services.CreateAsyncScope();
            var provider = scope.ServiceProvider.GetRequiredService<IApplicationLaunchProvider>();
            if (provider.PluginId != manifest.Id)
                throw new InvalidOperationException("PluginId launch provider не совпадает с manifest.");
            LaunchProviderSupportsIndependentComponents = provider.SupportsIndependentComponents;
            LaunchProviderComponentActions = ApplicationComponentActionContracts.Snapshot(provider.ComponentActions);
            if (LaunchProviderComponentActions.Count > 0 && !LaunchProviderSupportsIndependentComponents)
                throw new InvalidOperationException("Действия требуют opt-in независимых компонентов.");
        }
        await host!.StartAsync(token);
        // Standard Generic Host supervises BackgroundService failures and stops only this private host.
        shutdown = host.WaitForShutdownAsync();
    }

    internal async Task<IsolatedGuardOutcome> ValidateAssignmentAsync(string id, string contract, Guid projectId,
        ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token)
    {
        AsyncServiceScope? scope = null;
        IPluginAssignmentGuard? guard = null;
        try
        {
            try
            {
                scope = Services.CreateAsyncScope();
                guard = scope.Value.ServiceProvider.GetRequiredService<IPluginAssignmentGuard>();
                if (IsolatedExports.Contract(guard, id) != contract)
                    throw new InvalidOperationException("Контракт assignment-guard изменился; перечитайте предложение и согласуйте актуальное действие.");
                // The guard may read/mutate its own JSON copy, never insert a plugin-owned value into
                // a caller-retained context (and thereby retain its ALC after this invocation).
                var privateRequest = request with { Context = request.Context.DeepClone().AsObject() };
                await guard.ValidateAsync(projectId, privateRequest, beforeSubmission, token);
            }
            finally
            {
                guard = null;
                try { if (scope is { } owned) await owned.DisposeAsync(); }
                finally { scope = null; }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { return IsolatedGuardOutcome.Failure(error); }
        return new();
    }

    internal async Task StopAsync(CancellationToken token)
    {
        if (shutdown is null) await host!.StopAsync(token); // Partially failed startup still needs cleanup.
        else
        {
            host!.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
            await shutdown.WaitAsync(token);
        }
        foreach (var worker in workers)
        {
            // Returning from StopAsync on its deadline does not prove ExecuteAsync has stopped.
            if (worker is BackgroundService { ExecuteTask: { } execution })
            {
                try { await execution.WaitAsync(token); }
                catch when (execution.IsCompleted && !token.IsCancellationRequested) { /* Faulted/cancelled is stopped, not live code. */ }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        pipeline = null; workers = []; shutdown = null; AssignmentGuardContract = null; LaunchEngineCapabilities = null; LaunchProviderSupportsIndependentComponents = false; LaunchProviderComponentActions = [];
        if (host is { } owned)
        {
            host = null;
            if (owned is IAsyncDisposable asyncOwned) await asyncOwned.DisposeAsync(); else owned.Dispose();
        }
        diagnostics?.Dispose(); diagnostics = null;
        loader?.Dispose(); loader = null;
    }
}

internal sealed class IsolatedHostLifetime : IHostLifetime
{
    public Task WaitForStartAsync(CancellationToken token) => Task.CompletedTask;
    public Task StopAsync(CancellationToken token) => Task.CompletedTask;
}
