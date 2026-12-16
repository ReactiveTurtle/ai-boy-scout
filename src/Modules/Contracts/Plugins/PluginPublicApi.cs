using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModuleContracts.Plugins;

/// <summary>Host-owned discovery and controlled calls of explicitly declared public plugin APIs.
/// Discovery is not permission, installation or activation. Values are detached JSON snapshots,
/// not endpoint metadata or plugin-owned CLR objects. Unsupported permissions fail closed.</summary>
public interface IPluginPublicApi
{
    Task<JsonObject> CatalogAsync(Guid? projectId, CancellationToken token);
    Task<JsonObject> DescribeAsync(string pluginId, Guid? projectId, CancellationToken token);
    Task<JsonObject> ReadAsync(string pluginId, string operationId, string contractVersion,
        Guid? projectId, JsonObject arguments, CancellationToken token);

    /// <summary>Caller-bound installed-plugin SDK only, not a workshop/model tool or consent grant.
    /// Project POST requires readOnly=false, requestSchema and a nonempty UUID requestId in input.
    /// The owner validates its actual authority/input and persists idempotent receipts. No automatic
    /// transport retry: after PluginCommandOutcomeUnknownException reconcile the owner's receipt
    /// using the ORIGINAL RequestId, never a new command. A response is not proof of completion.</summary>
    Task<JsonObject> CommandAsync(string pluginId, string operationId, string contractVersion,
        Guid projectId, JsonObject arguments, JsonElement input, CancellationToken token) =>
        throw new NotSupportedException("Host не поддерживает публичные команды плагинов. Требуется совместимое обновление; прямого HTTP/shell fallback нет.");
}

/// <summary>Host-attached feature on the actual target HTTP request, never read from client input.
/// Attribution is not human approval; owners must check their own bounded, current authority.</summary>
public sealed record PluginPublicCommandContext(string CallerId, string OperationId, string ContractVersion,
    Guid ProjectId, Guid RequestId)
{
    /// <summary>Exact host-enforced admission contract, or null. Never read from caller input.
    /// Presence is not user consent, native ownership or proof of command completion.</summary>
    public string? HostAdmission { get; init; }
}

/// <summary>The POST may have executed. Preserve its input/address and reconcile with the owner;
/// neither cancellation nor a missing/malformed response authorizes resubmission.</summary>
/// <summary>Present only for a host-admitted installed plugin read. Never inferred from HTTP input.</summary>
public sealed record PluginPublicReadContext(string CallerId, string OperationId, string ContractVersion, Guid? ProjectId);

public sealed class PluginCommandOutcomeUnknownException(string pluginId, string operationId, string contractVersion,
    Guid projectId, Guid requestId) : InvalidOperationException(
        "Исход публичной команды не подтверждён. Сверьте квитанцию владельца по исходному RequestId; не создавайте новую команду.")
{
    public string PluginId { get; } = pluginId;
    public string OperationId { get; } = operationId;
    public string ContractVersion { get; } = contractVersion;
    public Guid ProjectId { get; } = projectId;
    public Guid RequestId { get; } = requestId;
}
