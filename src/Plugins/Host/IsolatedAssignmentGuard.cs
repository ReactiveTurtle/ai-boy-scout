using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using ModuleContracts.Applications;

namespace TodoGraph.Plugins.Host;

internal static class IsolatedExports
{
    internal const string AssignmentGuard = "assignment-guard";
    internal const string LaunchEngine = "application-launch-engine";
    internal const string LaunchProvider = "application-launch-provider";
    internal const string DevelopmentChatFeature = "development-chat-feature";
    internal const string WorktreeMutationGuard = IPluginWorktreeMutationGuard.ContractId;
    internal static void Validate(PluginManifest manifest)
    {
        if (manifest.Exports is null || manifest.Exports.Any(item => item is not (AssignmentGuard or LaunchEngine or LaunchProvider or DevelopmentChatFeature or WorktreeMutationGuard)) ||
            manifest.Exports.Distinct(StringComparer.Ordinal).Count() != manifest.Exports.Count ||
            manifest.Exports.Count != 0 && manifest.RuntimeMode != "isolated-v1")
            throw new InvalidDataException("exports: только поддержанные уникальные capabilities у isolated-v1; неизвестные capabilities и startup exports не поддержаны.");
    }

    internal static void ValidateRegistrations(PluginManifest manifest, ServiceDescriptor[] added)
    {
        var mutationGuards = added.Where(item => item.ServiceType == typeof(IPluginWorktreeMutationGuard)).ToArray();
        if (mutationGuards.Length != (manifest.Exports.Contains(WorktreeMutationGuard, StringComparer.Ordinal) ? 1 : 0) ||
            mutationGuards.Any(item => item.IsKeyedService || item.Lifetime != ServiceLifetime.Scoped))
            throw new InvalidOperationException("worktree-mutation-guard-v1 требует ровно одну обычную scoped регистрацию своего guard в private DI.");
        var guards = added.Where(item => item.ServiceType == typeof(IPluginAssignmentGuard)).ToArray();
        var declared = manifest.Exports.Contains(AssignmentGuard, StringComparer.Ordinal);
        if (guards.Length != (declared ? 1 : 0) || guards.Any(item => item.IsKeyedService || item.Lifetime != ServiceLifetime.Scoped))
            throw new InvalidOperationException("assignment-guard требует exports и ровно одну обычную scoped IPluginAssignmentGuard регистрацию в private DI.");
        var engines = added.Where(item => item.ServiceType == typeof(IApplicationLaunchEngine)).ToArray();
        if (engines.Length != (manifest.Exports.Contains(LaunchEngine, StringComparer.Ordinal) ? 1 : 0) ||
            engines.Any(item => item.IsKeyedService || item.Lifetime != ServiceLifetime.Singleton))
            throw new InvalidOperationException("application-launch-engine требует exports и ровно одну обычную singleton IApplicationLaunchEngine регистрацию в private DI.");
        var providers = added.Where(item => item.ServiceType == typeof(IApplicationLaunchProvider)).ToArray();
        if (providers.Length != (manifest.Exports.Contains(LaunchProvider, StringComparer.Ordinal) ? 1 : 0) || providers.Any(item => item.IsKeyedService))
            throw new InvalidOperationException("application-launch-provider требует exports и ровно одну обычную IApplicationLaunchProvider регистрацию в private DI.");
        if (providers.Length > 0 && !manifest.Exports.Contains(LaunchEngine, StringComparer.Ordinal) && (manifest.Dependencies?.Count ?? 0) == 0)
            throw new InvalidOperationException("Launch provider должен экспортировать собственный движок либо объявлять зависимость на пакет движка. Доступность capability проверяется host при обращении.");
        var markers = added.Where(item => item.ServiceType == typeof(IDevelopmentChatFeature)).ToArray();
        if (markers.Length != (manifest.Exports.Contains(DevelopmentChatFeature, StringComparer.Ordinal) ? 1 : 0) ||
            markers.Any(item => item.IsKeyedService || item.Lifetime != ServiceLifetime.Singleton))
            throw new InvalidOperationException("development-chat-feature требует exports и ровно одну обычную singleton marker регистрацию в private DI.");
    }

    internal static string Contract(IPluginAssignmentGuard guard, string id)
    {
        var contract = guard.Contract;
        if (guard.PluginId != id || string.IsNullOrWhiteSpace(contract) || Encoding.UTF8.GetByteCount(contract) > 64 * 1024)
            throw new InvalidOperationException("assignment-guard должен подтвердить manifest PluginId и непустой Contract до 64 КиБ UTF-8.");
        return contract;
    }

    internal static void DemandMutationGuard(IPluginWorktreeMutationGuard guard, string id)
    {
        if (guard.PluginId != id || guard.Contract != WorktreeMutationGuard)
            throw new InvalidOperationException("Guard должен подтвердить manifest PluginId и точный worktree-mutation-guard-v1 контракт.");
    }
}

// Scoped host object, never a plugin instance, Type, delegate, Task or exception. Pin only shared
// string metadata so a reload between ValidateAsync and Contract cannot change an approved contract.
internal sealed class IsolatedAssignmentGuard(string id, IsolatedPluginRuntime runtime) : IPluginAssignmentGuard
{
    private readonly object sync = new();
    private string? contract;
    public string PluginId => id;
    public string Contract { get { lock (sync) return contract ??= runtime.AssignmentGuardContract(id); } }
    public Task ValidateAsync(Guid projectId, ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token) =>
        runtime.ValidateAssignmentAsync(id, Contract, projectId, request, beforeSubmission, token);
}

// Only host-owned data crosses the private execution boundary, including failed tasks.
internal sealed record IsolatedGuardOutcome(string? Kind = null, string? Message = null)
{
    internal static IsolatedGuardOutcome Failure(Exception error) => new(error switch
    {
        OperationCanceledException => "Cancelled", UnauthorizedAccessException => "Unauthorized",
        ArgumentException => "Argument", KeyNotFoundException => "NotFound", IOException => "IO", _ => "Invalid"
    }, error.Message);
    internal void DemandSuccess(CancellationToken token)
    {
        if (Kind is null) return;
        throw Kind switch
        {
            "Cancelled" => new OperationCanceledException(Message, token),
            "Unauthorized" => new UnauthorizedAccessException(Message),
            "Argument" => new ArgumentException(Message),
            "NotFound" => new KeyNotFoundException(Message),
            "IO" => new IOException(Message),
            _ => new InvalidOperationException(Message)
        };
    }
}
