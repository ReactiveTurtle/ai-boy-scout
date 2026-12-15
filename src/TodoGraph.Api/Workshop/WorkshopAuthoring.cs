using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Development;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopVerificationFeedback(bool CanContinue, string Summary, string Instructions);
public interface IWorkshopAuthoringLease : IAsyncDisposable
{
    Task Completion { get; }
    Task<string?> CompletionFeedbackAsync(CancellationToken token) => Task.FromResult<string?>(null);
    Task<string?> ProgressFingerprintAsync(CancellationToken token) => Task.FromResult<string?>(null);
    Task<WorkshopVerificationFeedback?> WaitForVerificationAsync(CancellationToken token) => Task.FromResult<WorkshopVerificationFeedback?>(null);
}
public interface IWorkshopAuthoring { Task<IWorkshopAuthoringLease> OpenAsync(DevelopmentAssignmentRecord row, CancellationToken token); }
public sealed class WorkshopAccessNotReadyException(string message) : InvalidOperationException(message) { }

public sealed class WorkshopAuthoring(IServiceScopeFactory scopes, ISessionTransport transport,
    Func<string, IInboxTextRequests?, string, WorkshopVerification>? verificationFactory = null) : IWorkshopAuthoring
{
    public static readonly IReadOnlyList<string> ReadPermissionActions = Array.AsReadOnly(new[] { "read", "glob", "grep", "external_directory" });
    public static JsonArray PermissionRules(IEnumerable<string> tools)
    {
        var result = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "deny" });
        foreach (var action in tools.Order(StringComparer.Ordinal)) result.Add(new JsonObject { ["action"] = action, ["resource"] = "*", ["effect"] = "allow" });
        foreach (var action in ReadPermissionActions) result.Add(new JsonObject { ["action"] = action, ["resource"] = "*", ["effect"] = "ask" });
        return result;
    }
    public static bool Scoped(string? context)
    {
        if (context is null) return false;
        var value = JsonNode.Parse(context);
        return value?["userAction"]?["pluginId"]?.GetValue<string>() == "plugin-workshop" &&
            value["userAction"]?["source"]?.GetValue<string>() is "WorkshopChat" or "PluginAction" &&
            value["approvedContext"]?["authoring"]?["version"] is JsonValue version && version.TryGetValue<int>(out var number) && number == 1;
    }
    public static string RuntimeDirectory(string context) => JsonNode.Parse(context)!["approvedContext"]!["authoring"]!["directory"]!.GetValue<string>();
    internal static Task DemandCurrentPermissionsAsync(IRegisteredChatConnection native, DevelopmentAssignmentRecord row, CancellationToken token)
    {
        if (!Scoped(row.ContextJson)) throw new UnauthorizedAccessException("У поручения нет ограниченного контракта мастерской.");
        var name = WorkshopClientMcp.NameFor(native.NativeSessionId, row.RequestId);
        var expected = WorkshopClientMcp.ToolNamesForContext(row.ContextJson!).Select(tool => name + "_" + tool).ToHashSet(StringComparer.Ordinal);
        return NativePermissions(native, RuntimeDirectory(row.ContextJson!), expected, allowInitial: false, token);
    }
    public async Task<IWorkshopAuthoringLease> OpenAsync(DevelopmentAssignmentRecord row, CancellationToken token)
    {
        var scope = scopes.CreateAsyncScope(); IRegisteredChatConnection? native = null; WorkshopClientMcp? bridge = null; WorkshopFileTools? tools = null;
        var leases = new Dictionary<string, IDisposable>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try
        {
            var services = scope.ServiceProvider; var store = services.GetRequiredService<WorkshopStore>();
            var info = JsonNode.Parse(row.ContextJson!)!["approvedContext"]!["workshop"]!.Deserialize<WorkshopInfo>(WorkshopStore.Json)!;
            var source = await services.GetRequiredService<TodoGraphDbContext>().TaskSupplements.AsNoTracking().SingleAsync(item => item.Id == row.SourceSupplementId, token);
            var saved = await store.ReadForDisplayAsync(info.ProjectId, info.Id, token);
            if (source.Source is not ("WorkshopChat" or "PluginAction") || source.ProjectId != row.ProjectId || source.RequestId != row.RequestId ||
                !saved.Turns.Any(turn => turn.Input.RequestId == row.RequestId && turn.Assignment.PluginId == "plugin-workshop" && JsonSerializer.Serialize(turn.Assignment, WorkshopStore.Json) == source.ContextJson))
                throw new UnauthorizedAccessException("Нет исходного host-поручения мастерской.");
            native = await transport.ConnectChatAsync(row.ExecutorChatId!.Value, token);
            var toolVersion = WorkshopPluginDiscovery.Version(row.ContextJson!);
            var historyVersion = WorkshopConversation.Version(row.ContextJson!);
            var priorCount = historyVersion == 1 ? JsonNode.Parse(row.ContextJson!)!["approvedContext"]!["historyAccess"]!["priorTurnCount"]!.GetValue<int>() : 0;
            var name = WorkshopClientMcp.NameFor(native.NativeSessionId, row.RequestId); var expected = WorkshopClientMcp.ToolNamesFor(toolVersion, historyVersion).Select(tool => name + "_" + tool).ToHashSet(StringComparer.Ordinal);
            var runtime = RuntimeDirectory(row.ContextJson!);
            await NativePermissions(native, runtime, expected, allowInitial: true, token);
            try
            {
                var permissionsClient = services.GetService<IInboxNativePermissions>() ?? throw new IOException("AInbox не подключён.");
                // Do not start a model capable of asking before the addressed human channel
                // is available. This read never grants access or creates a second request.
                await permissionsClient.ListAsync(native.NativeSessionId, token);
            }
            catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                throw new WorkshopAccessNotReadyException("Ожидаем подключения AInbox для разрешений чтения/поиска. Доступность канала и доставка сейчас не подтверждены; новый или повторный prompt не отправлен. Подключите/обновите AInbox с API native permissions для TodoGraph. Исходное поручение сохранено: после восстановления проверим доступ повторно; можно отменить его кнопкой «Остановить».");
            }
            var journal = WorkshopVerification.Journal(services.GetRequiredService<TodoGraphDbContext>(), info.Id, row.RequestId);
            // Constructor-only harness seam. Production has no configuration, env or
            // API switch for bypassing the verification queue.
            var verification = verificationFactory?.Invoke(runtime, services.GetService<IInboxTextRequests>(), native.NativeSessionId)
                ?? new WorkshopVerification(runtime, services.GetService<IInboxTextRequests>(), native.NativeSessionId);
            var integration = new WorkshopProjectWrite(runtime, Path.Combine(WorkshopVerification.DataRoot(services.GetRequiredService<TodoGraphDbContext>()), "workshop-build-fences"),
                services.GetService<IInboxTextRequests>(), native.NativeSessionId);
            tools = new WorkshopFileTools(services.GetRequiredService<WorkshopPluginCatalog>(), journal, async ct =>
            {
                var authority = await services.GetRequiredService<TaskSupplementGate>().EnterAsync(row.TaskId, ct);
                try
                {
                    var db = services.GetRequiredService<TodoGraphDbContext>();
                    var current = await db.DevelopmentAssignments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == row.Id, ct);
                    if (current is null || current.State is not ("Running" or "CreatingChat") || current.RequestId != row.RequestId || current.SourceSupplementId != row.SourceSupplementId || current.ExecutorChatId != row.ExecutorChatId || current.ContextJson != row.ContextJson)
                        throw new UnauthorizedAccessException("Поручение мастерской завершено, изменено или остановлено.");
                    var record = await store.ReadForDisplayAsync(info.ProjectId, info.Id, ct);
                    if (!record.Turns.Any(turn => (turn.AssignmentId is null || turn.AssignmentId == row.Id) && turn.Input.RequestId == row.RequestId)) throw new UnauthorizedAccessException("Нет точного сообщения мастерской.");
                    var owner = await services.GetRequiredService<IProjectRepository>().GetWorkContextAsync(row.ProjectId, row.TaskId, ct);
                    var run = await services.GetRequiredService<IProcessRunRepository>().GetForWorkContextAsync(row.TaskId, ct);
                    if (owner is null || owner.IsArchived || run?.Id != row.ContextRunId || run?.Status is ProcessRunStatus.Stopped or ProcessRunStatus.Stopping)
                        throw new UnauthorizedAccessException("Контекст поручения изменён или остановлен.");
                    await NativePermissions(native, runtime, expected, allowInitial: false, ct); return authority;
                }
                catch { authority.Dispose(); throw; }
            }, async (plugin, ct) =>
            {
                PluginGit.DemandPlain(plugin.Repository);
                if (!Directory.Exists(Path.Combine(plugin.Repository, ".git")) || !PluginGit.Same(await PluginGit.Required(plugin.Repository, ["rev-parse", "--show-toplevel"], ct), plugin.Repository))
                    throw new UnauthorizedAccessException("Запись разрешена только в основную Git-копию владельца исходников.");
                await services.GetRequiredService<IPluginProjectContext>().DemandIdleAsync(plugin.ProjectId, plugin.Repository, ct);
                if (PluginGit.Same(plugin.Repository, row.Directory!)) return; // Existing driver holds this exact directory lease.
                if (leases.ContainsKey(plugin.Repository)) return;
                var lease = services.GetRequiredService<DevelopmentWorktreeGate>().TryEnter(plugin.Repository) ?? throw new InvalidOperationException("Репозиторий выбранного плагина занят исполнением.");
                try
                {
                    if (!await services.GetRequiredService<DevelopmentExecutionAccess>().CanUseAsync(plugin.Repository, row.Id, null, null, ct))
                        throw new InvalidOperationException("В выбранном репозитории есть незавершённое исполнение.");
                    leases.Add(plugin.Repository, lease);
                }
                catch { lease.Dispose(); throw; }
            }, (ownerId, ct) => store.SelectOwnerAsync(info.ProjectId, info.Id, ownerId, ct), verification.RunAsync, integration.WriteAsync,
                toolVersion == WorkshopPluginDiscovery.CurrentVersion ? services.GetRequiredService<IPluginPublicApi>() : null, toolVersion,
                historyVersion == 1 ? (turn, ct) => new WorkshopConversation(store, services.GetRequiredService<PluginApprovedAssignmentAdmission>()).ReadAsync(info.ProjectId, info.Id, row.RequestId, priorCount, turn, ct) : null);
            bridge = await WorkshopClientMcp.ConnectAsync(native, row.RequestId, runtime, tools, token, toolVersion, historyVersion);
            var permissions = PermissionRules(expected);
            using (var granted = await native.Client.PatchAsJsonAsync("api/session/" + Uri.EscapeDataString(native.NativeSessionId), new { permissions }, token)) granted.EnsureSuccessStatusCode();
            await NativePermissions(native, runtime, expected, allowInitial: false, token);
            return new Lease(scope, native, bridge, leases, tools);
        }
        catch
        {
            try { if (bridge is not null) await bridge.DisposeAsync(); else if (tools is not null) await tools.DisposeAsync(); }
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceError("Secondary workshop startup cleanup failed: {0}", cleanup.Message); }
            foreach (var lease in leases.Values) lease.Dispose(); native?.Dispose(); await scope.DisposeAsync(); throw;
        }
    }
    private static async Task NativePermissions(IRegisteredChatConnection native, string directory, HashSet<string> expected, bool allowInitial, CancellationToken token)
    {
        var value = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(native.NativeSessionId), token))?["data"];
        if (value?["id"]?.GetValue<string>() != native.NativeSessionId || value["location"]?["directory"]?.GetValue<string>() is not { } actual || !PluginGit.Same(actual, directory) || value["permissions"] is not JsonArray saved ||
            !(allowInitial && saved.Count == 1 && saved[0]?["action"]?.GetValue<string>() == "*" && saved[0]?["resource"]?.GetValue<string>() == "*" && saved[0]?["effect"]?.GetValue<string>() == "deny" ||
                JsonNode.DeepEquals(saved, PermissionRules(expected))))
            throw new UnauthorizedAccessException("Каталог или технические ограничения native-мастерской изменены. Свободные права не принимаются.");
    }
    private sealed class Lease(AsyncServiceScope scope, IRegisteredChatConnection native, WorkshopClientMcp bridge, Dictionary<string, IDisposable> leases, WorkshopFileTools tools) : IWorkshopAuthoringLease
    {
        public Task Completion => bridge.Completion;
        public Task<string?> CompletionFeedbackAsync(CancellationToken token) => tools.CompletionFeedbackAsync(token);
        public async Task<string?> ProgressFingerprintAsync(CancellationToken token) => await tools.ProgressFingerprintAsync(token);
        public Task<WorkshopVerificationFeedback?> WaitForVerificationAsync(CancellationToken token) => tools.WaitForVerificationAsync(token);
        public async ValueTask DisposeAsync()
        {
            try { await bridge.DisposeAsync(); }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { using var denied = await native.Client.PatchAsJsonAsync("api/session/" + Uri.EscapeDataString(native.NativeSessionId), new { permissions = new[] { new { action = "*", resource = "*", effect = "deny" } } }, cleanup.Token); denied.EnsureSuccessStatusCode(); }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { System.Diagnostics.Trace.TraceError("Workshop tools revoked; native permission cleanup failed: {0}", error.Message); }
                foreach (var lease in leases.Values) lease.Dispose(); native.Dispose(); await scope.DisposeAsync();
            }
        }
    }
}
