using System.Text;
using ModuleContracts.Inbox;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopIntegrationView(WorkshopBuildWriteReport Report, string? RequestStatus, string? Reply,
    IReadOnlyList<string> Actions, string? Notice);

internal sealed partial class WorkshopProjectWrite
{
    internal static bool Active(string receipts, Guid id)
    {
        var path = Path.Combine(receipts, "integrations", id.ToString("N") + "-active.lock"); PluginGit.DemandPlain(path);
        if (!File.Exists(path)) return false;
        try { using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33) { return true; }
    }
    private static FileStream Operation(string receipts, Guid id)
    {
        var path = Path.Combine(receipts, "integrations", id.ToString("N") + "-active.lock"); PluginGit.DemandPlain(path);
        try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33)
        { throw new InvalidOperationException("Исходная интеграция ещё выполняется/ожидает ответа. Остановите её штатно перед адресным восстановлением.", error); }
    }
    internal async Task<WorkshopIntegrationView> ViewAsync(string receipts, Guid id, CancellationToken token)
    {
        var (state, kernel) = await Stored(receipts, id, token);
        var report = state.Report with { InboxRequestId = kernel.ApprovalRequestId, RepairRequestId = kernel.RepairRequestId };
        var repair = report.RepairMessage is not null;
        var requestId = repair ? kernel.RepairRequestId : kernel.ApprovalRequestId;
        var request = requestId is { } saved ? await Address(saved, id, repair, token) : null;
        var actions = new List<string>();
        var active = Active(receipts, id);
        var terminal = report.Status is "Completed" or "Rejected" or "Deferred" or "Cancelled" or "RepairRejected" or "RepairDeferred" or "RepairCancelled";
        if (!terminal && request?.Status == "pending") actions.AddRange(["agree", "reject", "defer", "cancel"]);
        if (!active)
        {
            actions.Add("reconcile");
            if (!terminal && requestId is null && !state.Dispatched && kernel.State == "Proposed") actions.Add("publish");
            if (!terminal && !state.Dispatched && kernel.State == "Proposed" && Positive(request, report, false)) actions.Add("apply");
            if (!terminal && kernel.State == "Applying" && (report.Status is "RepairRequired" or "RepairPublishing") &&
                (report.RepairMessage is null || requestId is null)) actions.Add("prepare-repair");
            if (!terminal && !state.RepairDispatched && kernel.State == "Applying" && Positive(request, report, true)) actions.Add("repair");
        }
        if (!active && request is { Status: "answered" or "rejected" or "cancelled" } && !Positive(request, report, repair) && report.Status != "Completed")
            report = report with { Status = Negative(request, repair), Message = "Решение не разрешает продолжение. Файлы не повторяются и новое согласие не запрашивается." };
        return new(report, request?.Status, request?.Reply?.Text, actions, active ? "Операцию ведёт исходный host. Ответ относится к тому же обращению AInbox." :
            "Исходный агент не запускается. Сверка только наблюдает файлы; применение и восстановление — отдельные явные действия над исходным планом.");
    }
    internal async Task<WorkshopIntegrationView> ReplyAsync(string receipts, Guid id, string decision, CancellationToken token)
    {
        var view = await ViewAsync(receipts, id, token);
        var repair = view.Report.RepairMessage is not null;
        var text = decision switch
        {
            "agree" => (repair ? "Завершить интеграцию " : "Включить в сборку ") + view.Report.Fingerprint,
            "reject" => "Отказаться", "defer" => "Отложить", "cancel" => "Отмена",
            _ => throw new ArgumentException("Выберите согласие, отказ, отсрочку или отмену.")
        };
        if (!view.Actions.Contains(decision))
        {
            if (view.Reply == text && view.RequestStatus is "answered" or "applied" or "rejected" or "cancelled") return view;
            throw new InvalidOperationException("Исходное обращение больше не допускает этот ответ. Сверьте его состояние; другой ответ не перезаписан.");
        }
        var requestId = (repair ? view.Report.RepairRequestId : view.Report.InboxRequestId) ?? throw new InvalidOperationException("Сохранение обращения не подтверждено.");
        var saved = await Client().ReplyAsync(requestId, text, token);
        if (saved.Id != requestId || saved.ExternalId != External(id, repair) || saved.Reply?.Text != text)
            throw new IOException("Ответ не подтверждён для исходного обращения AInbox.");
        if (!Active(receipts, id))
        {
            using var operation = Operation(receipts, id);
            var (state, _) = await Stored(receipts, id, token);
            state = state with { Report = state.Report with { Status = decision == "agree" ? repair ? "RepairRequired" : "Ready" : Negative(saved, repair),
                Message = decision == "agree" ? "Ответ сохранён в AInbox. Применение не началось: выполните отдельное действие по исходному плану." : "Интеграция отклонена/отложена. Исходный intent и данные сохранены; повторного запроса нет." } };
            await Save(Path.Combine(receipts, "integrations"), state, token);
            if (decision != "agree" && saved.Status == "answered")
            {
                try
                {
                    if (decision is "defer" or "cancel") await Client().CancelAsync(requestId, token);
                    else await Client().ResolveAsync(requestId, "rejected", "Пользователь не разрешил эту фазу source-интеграции; исходники сохранены.", token);
                }
                catch (Exception error) when (error is IOException or HttpRequestException or NotSupportedException or OperationCanceledException)
                {
                    state = state with { Report = state.Report with { Message = state.Report.Message + " Закрытие AInbox не подтверждено; решение не повторяется. " + error.Message } };
                    await Save(Path.Combine(receipts, "integrations"), state, CancellationToken.None);
                }
            }
        }
        return await ViewAsync(receipts, id, token);
    }
    internal async Task<WorkshopIntegrationView> RecoverAsync(string receipts, Guid id, WorkshopSourcePlugin plugin, string action,
        Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        using var operation = Operation(receipts, id);
        var journalPath = Path.Combine(receipts, "integrations");
        var (state, kernel) = await Stored(receipts, id, token);
        if (kernel.Plan.Key != plugin.Key || kernel.Plan.ProjectId != plugin.ProjectId || !PluginGit.Same(kernel.Plan.Root, plugin.Repository))
            throw new UnauthorizedAccessException("План относится к другому владельцу/пакету.");
        await demandCurrent(token);
        var journal = new WorkshopBuildIntegrationJournal(journalPath);
        var runner = process ?? new WorkshopBuildIntegrationProcess(platform);
        try
        {
            if (action == "reconcile")
            {
                var result = await runner.RunAsync(id, "reconcile", journalPath, plugin, null, demandCurrent, token);
                if (!result.Confirmed) throw new IOException(result.Error);
                var terminal = state.Report.Status is "Rejected" or "Deferred" or "Cancelled" or "RepairRejected" or "RepairDeferred" or "RepairCancelled";
                state = state with
                {
                    Dispatched = result.State != "Proposed", RepairDispatched = false,
                    Report = state.Report with { Status = result.State == "Completed" ? "Completed" : terminal ? state.Report.Status : result.State == "Proposed" ? "Ready" : result.State!,
                        Message = result.State switch { "Completed" => "Все три файла подтверждены по исходному плану; записи не повторялись.", "Proposed" => "Побочных эффектов плана не обнаружено. Проверьте адресный ответ перед явным применением.",
                            "RepairRequired" => "Запись частичная. Сверка ничего не дописала; требуется отдельное адресное согласие на завершение тех же трёх файлов.", _ => "Файлы отличаются от согласованного pre/post состояния. Чужие изменения сохранены; требуется разбор конфликта и отдельный актуальный план." } }
                };
                await Save(journalPath, state, token);
                if (result.State == "Completed") await CompleteReceipt(receipts, kernel, state, token);
            }
            else if (action is "publish" or "prepare-repair")
            {
                var repair = action == "prepare-repair";
                if (state.Report.Status is "Rejected" or "Deferred" or "Cancelled" or "RepairRejected" or "RepairDeferred" or "RepairCancelled")
                    throw new InvalidOperationException("Отказ/отсрочка/отмена сохранены; повторного запроса согласия нет.");
                if (repair ? kernel.State != "Applying" || state.Report.Status is not ("RepairRequired" or "RepairPublishing") : kernel.State != "Proposed" || state.Dispatched)
                    throw new InvalidOperationException("Сначала выполните адресную сверку исходной интеграции.");
                if (repair && state.Report.RepairMessage is null)
                {
                    state = state with { Report = state.Report with { Status = "RepairPublishing", RepairMessage = "Завершить частичную source-интеграцию плагина «" + plugin.Name + "» в проекте «" + plugin.OwnerName + "».\n" +
                        string.Join("\n", kernel.Plan.Files.Select(file => "• " + file.Path)) + "\nТолько оставшиеся записи исходного плана, без отката чужих изменений, установки, включения или запуска. Исходный агент не возобновляется.\nОтвет для согласия: Завершить интеграцию " + kernel.Plan.Fingerprint + "\nМожно ответить: Отказаться / Отложить / Отмена." } };
                    await Save(journalPath, state, token); // Show the repair request before publish acknowledgement.
                }
                var bound = repair ? kernel.RepairRequestId : kernel.ApprovalRequestId;
                var request = bound is { } saved ? await Address(saved, id, repair, token) : await Client().PublishAsync(new(External(id, repair), repair ? "Мастерская: восстановить интеграцию" : "Мастерская: включить проект в сборку",
                    repair ? state.Report.RepairMessage! : state.Report.RequestMessage, state.SessionId), token);
                await journal.BindRequestAsync(id, request, repair, token);
                state = state with { Report = repair ? state.Report with { Status = "RepairRequired", RepairRequestId = request.Id, Message = "Отдельный запрос восстановления сохранён в AInbox. Ответьте здесь; применение — отдельным действием." }
                    : state.Report with { Status = "Waiting", InboxRequestId = request.Id, Message = "Исходный запрос восстановлен в AInbox; source не записан. Ответьте здесь, затем явно примените план." } };
                await Save(journalPath, state, token);
            }
            else if (action is "apply" or "repair")
            {
                var repair = action == "repair";
                if (repair ? state.RepairDispatched || kernel.State != "Applying" : state.Dispatched || kernel.State != "Proposed")
                    throw new InvalidOperationException("Неизвестную/частичную запись нельзя повторить без адресной сверки.");
                if (state.Report.Status is "Rejected" or "Deferred" or "Cancelled" or "RepairRejected" or "RepairDeferred" or "RepairCancelled" or "Conflict")
                    throw new InvalidOperationException("Решение/конфликт запрещает применение плана.");
                var bound = (repair ? kernel.RepairRequestId : kernel.ApprovalRequestId) ?? throw new InvalidOperationException("Исходное обращение не сохранено.");
                var answer = await Address(bound, id, repair, token);
                if (!Positive(answer, state.Report, repair)) throw new UnauthorizedAccessException("Нет точного действующего согласия AInbox на эту фазу.");
                state = state with { Dispatched = true, RepairDispatched = repair, Report = state.Report with { Status = repair ? "RepairQueued" : "Queued", Message = "Ожидаем очередь сборок. Свежие предусловия и согласие будут проверены перед каждой фазой; агент не запускается." } };
                await Save(journalPath, state, token);
                var result = await runner.RunAsync(id, repair ? "repair" : "apply", journalPath, plugin, answer, async ct =>
                {
                    await demandCurrent(ct);
                    if (!Positive(await Address(bound, id, repair, ct), state.Report, repair)) throw new UnauthorizedAccessException("Согласие больше не действует.");
                }, token);
                if (!result.Confirmed || result.State != "Completed") throw new IOException(result.Error ?? "Применение не подтверждено.");
                state = state with { Report = state.Report with { Status = "Completed", Message = "Исходная source-интеграция завершена. Агент, плагин и приложение не запускались; установка/включение не выполнялись." } };
                await Save(journalPath, state, token);
                await CompleteReceipt(receipts, kernel, state, token);
                try { await Client().ResolveAsync(bound, "applied", "Завершён только исходный source-план.", token); }
                catch (Exception error) when (error is IOException or HttpRequestException or NotSupportedException or OperationCanceledException)
                { state = state with { Report = state.Report with { Message = state.Report.Message + " Подтверждение AInbox не получено; файлы повторять нельзя. " + error.Message } }; await Save(journalPath, state, CancellationToken.None); }
            }
            else throw new ArgumentException("Неизвестное действие интеграции.");
        }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException)
        {
            state = state with { Report = state.Report with { Status = state.Report.Status == "Completed" ? "Completed" : "Unknown", Message = "Исход действия требует сверки того же плана/обращения. Автоматического повтора нет. " + error.Message } };
            await Save(journalPath, state, CancellationToken.None); throw;
        }
        // The lease belongs to this request, so do not expose actions based on its
        // transient handle. The caller reads a fresh projection after it is released.
        return new(state.Report, null, null, [], "Действие закончено. Обновите адресный статус обращения.");
    }
    private async Task<(WorkshopBuildWriteState State, WorkshopIntegrationReceipt Kernel)> Stored(string receipts, Guid id, CancellationToken token)
    {
        var path = Path.Combine(receipts, "integrations");
        var state = await Read<WorkshopBuildWriteState>(Flow(path, id), token) ?? throw new KeyNotFoundException("Исходный project-write не найден.");
        var kernel = await new WorkshopBuildIntegrationJournal(path).InspectAsync(id, token);
        if (state.Intent.RequestId != id || state.Report.RequestId != id || state.Intent.Key != kernel.Plan.Key || state.Report.Fingerprint != kernel.Plan.Fingerprint || !PluginGit.Same(kernel.Plan.Root, platform))
            throw new UnauthorizedAccessException("Исходный intent, план и проекция не совпадают.");
        return (state, kernel);
    }
    private IInboxTextRequests Client() => inbox ?? throw new InvalidOperationException("AInbox не подключён. Восстановите HTTP-адаптер и сверьте исходное обращение; ответ не сохранён.");
    private static string External(Guid id, bool repair) => (repair ? "workshop-build-repair-" : "workshop-build-") + id.ToString("N");
    private async Task<InboxTextRequest> Address(long requestId, Guid id, bool repair, CancellationToken token)
    {
        var request = await Client().GetAsync(requestId, token) ?? throw new IOException("Исходное обращение AInbox отсутствует.");
        if (request.Id != requestId || request.ExternalId != External(id, repair)) throw new IOException("AInbox ID относится к другому обращению/фазе.");
        return request;
    }
    private static bool Positive(InboxTextRequest? request, WorkshopBuildWriteReport report, bool repair) => request?.Status is "answered" or "applied" &&
        request.Reply?.Text == (repair ? "Завершить интеграцию " : "Включить в сборку ") + report.Fingerprint;
    private static string Negative(InboxTextRequest request, bool repair) => (repair ? "Repair" : "") + (request.Reply?.Text switch
    { "Отложить" => "Deferred", "Отмена" => "Cancelled", _ => request.Status == "cancelled" ? "Cancelled" : "Rejected" });
    private static async Task CompleteReceipt(string receipts, WorkshopIntegrationReceipt kernel, WorkshopBuildWriteState state, CancellationToken token)
    {
        var content = new UTF8Encoding(false, true).GetString(kernel.Plan.Files[^1].After);
        if (Digest(kernel.Plan.Files[^1].After) != state.Intent.ContentHash) throw new IOException("Content intent отличается от исходного плана.");
        await MutationJournal.Execute(receipts, state.Intent.RequestId, new { kind = "write", key = state.Intent.Key, relative = state.Intent.Relative, expectedRevision = state.Intent.ExpectedRevision, content },
            _ => Task.FromResult<object>(new { key = state.Intent.Key, ownerId = "todograph", id = kernel.Plan.Plugin, path = state.Intent.Relative, revision = state.Intent.ContentHash }), token);
    }
}
