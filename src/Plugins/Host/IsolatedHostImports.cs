using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;

namespace TodoGraph.Plugins.Host;

internal static class IsolatedHostImports
{
    private static readonly object EngineScope = new();
    internal static void Add(IServiceCollection services, bool importsEngine, IServiceScopeFactory hostScopes, string pluginId, string directory, Guid generationId)
    {
        // Intentionally explicit. Never import Sessions.Transport, a root IServiceProvider,
        // host implementations, or interfaces discovered in a package assembly.
        Add<IGitFileContextReader>(services); Add<IGitReviewFileReader>(services); Add<IGitParentDiffReader>(services); Add<IGitParentMetadataReader>(services);
        Add<IGitWorkspaceCreator>(services); Add<IGitWorktreeReader>(services); Add<IGitWorktreeSummaryReader>(services);
        Add<IGitWorktreeIdentityReader>(services);
        Add<IGitWorktreeMembershipReader>(services);
        Add<IInboxChoiceRequests>(services); Add<IInboxTextRequests>(services);
        Add<IDevelopmentDialog>(services); Add<IPluginApprovedAssignments>(services); Add<IPluginGitChangesReader>(services);
        Add<IPluginPackageScripts>(services); Add<IPluginWorktreePlanningAgent>(services);
        Add<IPluginTextAgent>(services); Add<IPluginCommitMessageAgent>(services);
        Add<IChatSessionCatalog>(services); Add<IChatSessions>(services); Add<IReadOnlyChatRuns>(services); Add<IUserChatSessions>(services);
        services.AddScoped<IExternalChatSessions>(provider => new IsolatedExternalChatSessions(provider.GetRequiredService<IsolatedHostScope>(), pluginId));
        services.AddScoped<IPluginAiProfiles>(provider => new IsolatedPluginAiProfiles(provider.GetRequiredService<IsolatedHostScope>(), pluginId));
        // Unlike generic bridges, this capability carries an immutable host-supplied caller ID.
        services.AddScoped<IPluginPublicApi>(provider => new IsolatedPluginPublicApi(provider.GetRequiredService<IsolatedHostScope>(), pluginId));
        services.AddScoped<IPluginWorktreeMutations>(provider => new IsolatedWorktreeMutations(provider.GetRequiredService<IsolatedHostScope>(), pluginId, generationId));
        var owner = PluginInstallation.Read(directory).ProjectId;
        services.AddScoped<IPluginImportSnapshots>(provider => new IsolatedPluginImportSnapshots(
            provider.GetRequiredService<IsolatedHostScope>(), pluginId, directory, owner));
        if (importsEngine)
        {
            // Engine is a singleton host proxy; singleton providers may import it. Its host
            // scope belongs to this generation and is disposed once, not captured from a request.
            services.AddKeyedSingleton<IsolatedHostScope>(EngineScope, (_, _) => new(hostScopes));
            services.AddSingleton<IApplicationLaunchEngine>(provider => IsolatedHostBridge<IApplicationLaunchEngine>.Create(
                provider.GetRequiredKeyedService<IsolatedHostScope>(EngineScope)));
        }
    }
    private static void Add<T>(IServiceCollection services) where T : class =>
        services.AddScoped<T>(provider => IsolatedHostBridge<T>.Create(provider.GetRequiredService<IsolatedHostScope>()));
}

// DispatchProxy's global generated-type cache sees only T from the shared ModuleContracts
// assembly and this host type. It never sees a private implementation Type or delegate.
internal class IsolatedHostBridge<T> : DispatchProxy where T : class
{
    private IsolatedHostScope scope = null!;
    internal static T Create(IsolatedHostScope scope)
    {
        var proxy = DispatchProxy.Create<T, IsolatedHostBridge<T>>();
        ((IsolatedHostBridge<T>)(object)proxy).scope = scope;
        return proxy;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        try { return method!.Invoke(scope.Resolve<T>(), args); }
        catch (TargetInvocationException error) when (error.InnerException is { } inner)
        { ExceptionDispatchInfo.Capture(inner).Throw(); throw; }
    }
}

internal sealed class IsolatedDevelopmentChatFeature : IDevelopmentChatFeature;
