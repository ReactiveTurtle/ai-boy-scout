using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Workshop;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

// Controlled workflow transport only. Security/file operations still use the production WorkshopFileTools.
// Real native permissions/MCP discovery are independently exercised by --native, not claimed by this fixture.
internal sealed class ControlledWorkshopAuthoring(IServiceScopeFactory scopes, WorkshopExecutor executor, string preferredRepository) : IWorkshopAuthoring
{
    public async Task<IWorkshopAuthoringLease> OpenAsync(DevelopmentAssignmentRecord row, CancellationToken token)
    {
        if (!executor.ReadPermissions.Ready) throw new WorkshopAccessNotReadyException("Ожидаем подключения AInbox: controlled unavailable channel. Prompt was not sent.");
        var scope = scopes.CreateAsyncScope(); var services = scope.ServiceProvider; var db = services.GetRequiredService<TodoGraphDbContext>();
        var store = services.GetRequiredService<WorkshopStore>();
        var info = JsonSerializer.Deserialize<WorkshopInfo>(JsonNode.Parse(row.ContextJson!)!["approvedContext"]!["workshop"]!.ToJsonString(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var journal = WorkshopVerification.Journal(db, info.Id, row.RequestId);
        var userText = JsonNode.Parse(row.ContextJson!)!["userAction"]!["text"]!.GetValue<string>();
        executor.RequireHostWait = userText.StartsWith("Проверь host-ожидание", StringComparison.Ordinal);
        executor.RequireHostBlock = userText == "Проверь host-ожидание с блокером.";
        executor.RequireChecks = userText == "Проверь непрерывность разработки без новых сообщений." || executor.RequireHostWait;
        executor.RequireSetup = JsonNode.Parse(row.ContextJson!)!["userAction"]!["text"]!.GetValue<string>() == "Запроси настройку проверки.";
        var tools = new WorkshopFileTools(services.GetRequiredService<WorkshopPluginCatalog>(), journal,
            async ct => { var current = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(item => item.Id == row.Id, ct); if (current.State != "Running") throw new UnauthorizedAccessException("Fixture turn is not running."); return new Nothing(); },
            (_, _) => Task.CompletedTask,
            (id, ct) => store.SelectOwnerAsync(info.ProjectId, info.Id, id, ct),
            async (id, plugin, snapshot, receipts, current, ct) =>
            {
                await current(ct);
                var passed = snapshot.Files.TryGetValue("Plugin.cs", out var bytes) && System.Text.Encoding.UTF8.GetString(bytes).Contains("FIXED");
                var report = new WorkshopVerificationReport(id, plugin.Key, plugin.Name, snapshot.Revision, executor.RequireHostBlock ? "Blocked" : passed ? "Passed" : "Failed", executor.RequireHostBlock ? "Owned fixture: отсутствует поддерживаемая runtime capability." : "Изолированная проверка потока: транспорт исполнителя подменён. Фактические компиляторы и Docker проверяются отдельно.", [], ["Контролируемый исполнитель; не доказательство самостоятельной работы живой модели."], "");
                Directory.CreateDirectory(Path.Combine(receipts, "checks"));
                async Task Save(WorkshopVerificationReport value)
                {
                    var path = Path.Combine(receipts, "checks", id.ToString("N") + "-view.json");
                    await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(value, WorkshopVerification.Json), ct.IsCancellationRequested ? CancellationToken.None : ct); File.Move(path + ".tmp", path, true);
                }
                if (executor.RequireSetup)
                {
                    var inbox = services.GetRequiredService<ModuleContracts.Inbox.IInboxTextRequests>();
                    var message = "Проверка плагина ждёт настройки тестовой зависимости. После настройки можно повторно проверить условия либо отложить/отменить. Новые права, shell и установка плагина не разрешаются.";
                    report = report with { Status = "Publishing", Message = "Публикуем исходный запрос настройки.", SetupMessage = message }; await Save(report);
                    var request = await inbox.PublishAsync(new("workshop-check-" + id.ToString("N"), "Настройка проверки", message, executor.NativeSessionId), ct);
                    report = report with { Status = "Waiting", InboxRequestId = request.Id, Message = "Нужно ваше решение по настройке проверки." }; await Save(report);
                    while (request.Status == "pending") { await Task.Delay(500, ct); request = await inbox.GetAsync(request.Id, ct) ?? throw new IOException("Missing owned request"); }
                    await Task.Delay(6000, ct); // Preserve the answered/owner-processing state for recovery UI checks.
                    var status = request.Reply?.Text == "Продолжить" ? "Passed" : request.Reply?.Text == "Отложить" ? "Deferred" : "Cancelled";
                    if (status == "Passed") await inbox.ResolveAsync(request.Id, "applied", "Fixture conditions rechecked", ct); else await inbox.CancelAsync(request.Id, ct);
                    report = report with { Status = status, Message = "Адресный ответ обработан. Это controlled fixture, не проверка компилятора." }; await Save(report); return report;
                }
                await Save(report with { Status = "Running", Message = "Изолированная задержка проверки для UI-сценария." });
                try { await Task.Delay(6000, ct); await Save(report); }
                catch (OperationCanceledException) { await Save(report with { Status = "Interrupted", Message = "Проверка остановлена в owned fixture." }); throw; }
                return report;
            }, publicApi: services.GetRequiredService<ModuleContracts.Plugins.IPluginPublicApi>(), toolVersion: WorkshopPluginDiscovery.Version(row.ContextJson!),
            historyRead: WorkshopConversation.Version(row.ContextJson!) == 1 ? (turn, ct) => new WorkshopConversation(store, services.GetRequiredService<TodoGraph.Api.Development.PluginApprovedAssignmentAdmission>()).ReadAsync(
                info.ProjectId, info.Id, row.RequestId, JsonNode.Parse(row.ContextJson!)!["approvedContext"]!["historyAccess"]!["priorTurnCount"]!.GetValue<int>(), turn, ct) : null);
        executor.Tools = tools;
        var backend = services.GetRequiredService<Backend>();
        using (var native = await services.GetRequiredService<ModuleContracts.Sessions.Transport.ISessionTransport>().ConnectChatAsync(row.ExecutorChatId!.Value, token))
        {
            executor.NativeSessionId = native.NativeSessionId;
            var name = WorkshopClientMcp.NameFor(native.NativeSessionId, row.RequestId);
            backend.Sessions[native.NativeSessionId]["permissions"] = WorkshopAuthoring.PermissionRules(WorkshopClientMcp.ToolNamesForContext(row.ContextJson!).Select(tool => name + "_" + tool));
        }
        executor.SourceCatalog = services.GetRequiredService<WorkshopPluginCatalog>();
        executor.OwnerId = (await services.GetRequiredService<WorkshopOwners>().ListAsync(token)).Single(owner => owner.Directory == preferredRepository && owner.ProjectId == executor.PreferredProjectId).Id;
        return new Scope(scope, tools, backend, executor.NativeSessionId, executor.RequireChecks, executor.RequireHostWait);
    }
    private sealed class Nothing : IDisposable { public void Dispose() { } }
    private sealed class Scope(AsyncServiceScope scope, WorkshopFileTools tools, Backend backend, string nativeId, bool requireChecks, bool hostWait) : IWorkshopAuthoringLease
    {
        public Task Completion { get; } = new TaskCompletionSource().Task;
        public Task<string?> CompletionFeedbackAsync(CancellationToken token) => requireChecks ? tools.CompletionFeedbackAsync(token) : Task.FromResult<string?>(null);
        public async Task<string?> ProgressFingerprintAsync(CancellationToken token) => requireChecks ? await tools.ProgressFingerprintAsync(token) : null;
        public Task<WorkshopVerificationFeedback?> WaitForVerificationAsync(CancellationToken token) => hostWait ? tools.WaitForVerificationAsync(token) : Task.FromResult<WorkshopVerificationFeedback?>(null);
        public async ValueTask DisposeAsync()
        {
            await tools.DisposeAsync();
            backend.Sessions[nativeId]["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "deny" });
            await scope.DisposeAsync();
        }
    }
}
