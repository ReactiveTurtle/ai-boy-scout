using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

public sealed partial class PluginCatalog
{
    internal bool HasLaunchEngineCapability(PluginManifest provider, ProjectPluginCatalog state) =>
        loaded.Where(IsAvailable).Select(CurrentManifest).Any(candidate => ApplicationLaunchCapabilityContracts.Allows(provider, candidate, state));

    private void RegisterLaunchProviders(IServiceCollection services, IReadOnlyList<(PluginManifest Manifest, ServiceDescriptor Descriptor)> registrations)
    {
        var entries = new List<LaunchProviderRegistration>();
        foreach (var (manifest, descriptor) in registrations)
        {
            // A later package must not silently replace another package's capability.
            if (services.Count(item => ReferenceEquals(item, descriptor)) != 1)
                throw new InvalidOperationException("Регистрация launch-провайдера изменена другим пакетом: " + manifest.Id);
            if (descriptor.IsKeyedService)
            {
                entries.Add(new(manifest, new object(), "Провайдер должен быть зарегистрирован как обычный IApplicationLaunchProvider, без service key."));
                continue;
            }
            var key = new object();
            var keyed = descriptor.ImplementationType is { } type
                ? new ServiceDescriptor(typeof(IApplicationLaunchProvider), key, type, descriptor.Lifetime)
                : descriptor.ImplementationInstance is { } instance
                    ? new ServiceDescriptor(typeof(IApplicationLaunchProvider), key, instance)
                    : new ServiceDescriptor(typeof(IApplicationLaunchProvider), key, (provider, _) => descriptor.ImplementationFactory!(provider), descriptor.Lifetime);
            services[services.IndexOf(descriptor)] = ServiceDescriptor.Describe(typeof(IApplicationLaunchProvider),
                provider => new LaunchProviderReference(provider.GetRequiredKeyedService<IApplicationLaunchProvider>(key)), descriptor.Lifetime);
            services.Add(keyed);
            entries.Add(new(manifest, key, null));
        }
        services.AddSingleton<IApplicationLaunchProviders>(provider => new ApplicationLaunchProviders(this,
            provider.GetRequiredService<IServiceScopeFactory>(), entries.ToArray()));
    }
}

internal sealed record LaunchProviderRegistration(PluginManifest Manifest, object Key, string? Error);

// Preserve the old unkeyed provider SDK without letting DI dispose the same provider twice.
internal sealed class LaunchProviderReference(IApplicationLaunchProvider provider) : IApplicationLaunchProvider
{
    public string PluginId => provider.PluginId;
    public bool SupportsIndependentComponents => provider.SupportsIndependentComponents;
    public Task<ApplicationLaunchRecoveryCheck> CheckRecoveryAsync(ApplicationServiceLaunchRequest request, CancellationToken token) => provider.CheckRecoveryAsync(request, token);
    public Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token) => provider.StartAsync(request, token);
}
