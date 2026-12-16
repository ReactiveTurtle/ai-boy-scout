using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using ModuleContracts.Plugins;
using ModuleContracts.Applications;
using Microsoft.Extensions.DependencyInjection;

namespace TodoGraph.Plugins.Host;

public sealed partial class PluginCatalog
{
    internal const string PublicReadHeader = "X-TodoGraph-Public-Read";
    internal const string PublicCommandHeader = "X-TodoGraph-Public-Command";
    private readonly ConcurrentDictionary<string, PublicCallTicket> publicCalls = new(StringComparer.Ordinal);
    internal sealed record PublicCallTicket(string PluginId, string OperationId, string ContractVersion, Guid? ProjectId,
        string? CallerId, string RelativeUri, string Declaration, DateTimeOffset Expires,
        Guid? RequestId = null, int BodyLength = 0, string? BodyDigest = null);

    internal IEnumerable<PluginManifest> PublicManifests(Guid? projectId) => manifests.Keys
        .Where(id => projectId is { } project ? Allows(id, project) : installations[id].ProjectId is null)
        .Order(StringComparer.Ordinal).Select(PublicManifest);
    internal PluginManifest PublicManifest(string id)
    {
        if (!manifests.TryGetValue(id, out var manifest)) throw new KeyNotFoundException("Unknown plugin ID: " + id);
        var current = loaded.FirstOrDefault(item => item.Manifest.Id == id);
        return current is null ? manifest : CurrentManifest(current);
    }
    internal Guid? OwnerProjectId(string id) => installations[id].ProjectId;
    internal async Task<string?> PublicUnavailableAsync(string id, Guid? projectId, IPluginProjectSettings settings, CancellationToken token)
    {
        if (!manifests.ContainsKey(id)) return "Unknown plugin ID.";
        if (projectId is { } project)
        {
            if (!Allows(id, project)) return "Plugin belongs to another project.";
            var state = (await ProjectCatalog(project, settings, token)).Plugins.Single(item => item.Id == id);
            return state.Enabled ? null : state.Reason;
        }
        var visited = new HashSet<string>(StringComparer.Ordinal);
        bool Enabled(string target)
        {
            if (!visited.Add(target)) return false;
            var item = loaded.FirstOrDefault(candidate => candidate.Manifest.Id == target);
            var enabled = item is not null && installations[target].ProjectId is null && IsAvailable(item) && (CurrentManifest(item).Dependencies ?? []).All(Enabled);
            visited.Remove(target); return enabled;
        }
        return Enabled(id) ? null : "Plugin or a required dependency is not running in global context; check ownership, installation and enablement.";
    }
    internal async Task DemandPublicCallerAsync(string? caller, Guid? projectId, IPluginProjectSettings settings, CancellationToken token)
    {
        if (caller is null) return; // Trusted root/workshop injection, never selected by plugin arguments.
        var reason = await PublicUnavailableAsync(caller, projectId, settings, token);
        if (reason is not null) throw new UnauthorizedAccessException("Calling plugin is unavailable in this context: " + reason);
    }
    internal string RegisterPublicCall(PublicCallTicket ticket)
    { var key = Guid.NewGuid().ToString("N"); if (!publicCalls.TryAdd(key, ticket)) throw new InvalidOperationException("Public API admission failed."); return key; }
    internal void ForgetPublicCall(string key) => publicCalls.TryRemove(key, out _);

    // This runs AFTER acquiring the actual target generation, before private routing/handler.
    // The one-use host ticket closes the discovery-to-dispatch reload race without retaining a
    // plugin instance/delegate, and cannot be supplied through public API arguments.
    internal async Task<IDisposable?> DemandPublicCallAsync(string id, PluginManifest current, HttpContext http, IServiceProvider services)
    {
        var settings = services.GetRequiredService<IPluginProjectSettings>();
        var command = http.Request.Headers.ContainsKey(PublicCommandHeader);
        if (!command && PluginPublicApiDeclaration.RequiresCommandAdmission(current, http.Request))
            throw new UnauthorizedAccessException("Declared public commands require installed caller-bound admission; direct HTTP cannot bypass it.");
        if (command && http.Request.Headers.ContainsKey(PublicReadHeader)) throw new UnauthorizedAccessException("Ambiguous public API admission.");
        var header = command ? PublicCommandHeader : PublicReadHeader;
        if (!http.Request.Headers.TryGetValue(header, out var key)) return null;
        http.Request.Headers.Remove(header);
        if (key.Count != 1 || !publicCalls.TryRemove(key.ToString(), out var ticket) || ticket.PluginId != id || ticket.Expires <= DateTimeOffset.UtcNow ||
            (ticket.RequestId is not null) != command || http.Request.Method != (command ? "POST" : "GET") ||
            http.Request.GetEncodedPathAndQuery() != "/api/plugins/" + id + ticket.RelativeUri)
            throw new UnauthorizedAccessException("Invalid or expired public API admission.");
        await DemandPublicCallerAsync(ticket.CallerId, ticket.ProjectId, settings, http.RequestAborted);
        var reason = await PublicUnavailableAsync(id, ticket.ProjectId, settings, http.RequestAborted);
        if (reason is not null) throw new UnauthorizedAccessException(reason);
        var operation = DemandPublicOperation(current, ticket.OperationId, ticket.ContractVersion, ticket.ProjectId, command);
        if (operation.ToJsonString() != ticket.Declaration) throw new InvalidOperationException("Public API declaration changed during dispatch; describe the plugin again.");
        if (command)
        {
            if (ticket.CallerId is null || ticket.ProjectId is null || ticket.BodyDigest is null || ticket.RequestId is null)
                throw new UnauthorizedAccessException("Public command requires installed caller-bound project admission.");
            await PluginPublicCommand.DemandBodyAsync(http.Request, ticket.BodyLength, ticket.BodyDigest, http.RequestAborted);
            IDisposable? lease = null;
            try
            {
                var admission = operation["hostAdmission"]?.GetValue<string>();
                if (admission is not null)
                {
                    var guard = services.GetService<IApplicationCommandAdmission>() ?? throw new InvalidOperationException("Host admission недоступен. Требуется совместимый host; прямого callback fallback нет.");
                    using var input = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
                    http.Request.Body.Position = 0;
                    var worktreeGuardContract = current.Exports.Contains(IsolatedExports.WorktreeMutationGuard, StringComparer.Ordinal) ? IsolatedExports.WorktreeMutationGuard : null;
                    lease = await guard.EnterAsync(ticket.ProjectId.Value, id, input.RootElement, worktreeGuardContract, http.RequestAborted)
                        ?? throw new InvalidOperationException("Host admission не подтвердил короткий scope команды.");
                    await DemandPublicCallerAsync(ticket.CallerId, ticket.ProjectId, settings, http.RequestAborted);
                    if (await PublicUnavailableAsync(id, ticket.ProjectId, settings, http.RequestAborted) is { } changed) throw new UnauthorizedAccessException(changed);
                }
                http.RequestAborted.ThrowIfCancellationRequested();
                http.Features.Set(new PluginPublicCommandContext(ticket.CallerId, ticket.OperationId, ticket.ContractVersion, ticket.ProjectId.Value, ticket.RequestId.Value) { HostAdmission = admission });
                return lease;
            }
            catch { lease?.Dispose(); throw; }
        }
        else if (ticket.CallerId is { } caller)
            http.Features.Set(new PluginPublicReadContext(caller, ticket.OperationId, ticket.ContractVersion, ticket.ProjectId));
        return null;
    }
    internal static JsonObject DemandPublicOperation(PluginManifest manifest, string operationId, string contractVersion, Guid? projectId, bool command = false)
    {
        var api = manifest.Api ?? throw new InvalidOperationException("Plugin has not declared a public API; do not infer internal endpoints.");
        if (api["contractVersion"]!.GetValue<string>() != contractVersion) throw new InvalidOperationException("Public API contract changed; describe the plugin again before invoking it.");
        var operation = api["operations"]!.AsArray().Select(node => node!.AsObject()).SingleOrDefault(node => node["id"]!.GetValue<string>() == operationId)
            ?? throw new KeyNotFoundException("Undeclared public API operation: " + operationId);
        if (command)
        {
            if (projectId is null || operation["method"]!.GetValue<string>() != "POST" || operation["readOnly"]!.GetValue<bool>() || operation["requestSchema"] is null)
                throw new UnauthorizedAccessException("Controlled commands require an explicitly declared project POST, readOnly=false and requestSchema.");
        }
        else if (operation["method"]!.GetValue<string>() != "GET" || !operation["readOnly"]!.GetValue<bool>())
            throw new UnauthorizedAccessException("Controlled reads only permit explicitly readOnly GET operations.");
        if (operation["permissions"]!.AsArray().Count != 0) throw new UnauthorizedAccessException("This operation requires unsupported permissions; no permission is inferred from discovery or source grants.");
        if ((operation["context"]!.GetValue<string>() == "global") != (projectId is null)) throw new ArgumentException("Operation requires its declared global/project/worktree context.");
        if (manifest.RuntimeMode != "isolated-v1") throw new InvalidOperationException("Controlled public calls require a running isolated-v1 backend.");
        return operation;
    }
}
