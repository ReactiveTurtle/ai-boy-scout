using Microsoft.EntityFrameworkCore;
using ModuleContracts.Inbox;
using TodoGraph.Api.Development;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using System.Text.Json;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopSetupDecision(long AssignmentId, string Decision);
public sealed record WorkshopSetupState(string Status, string? Reply);

/// <summary>Local UI replies to the original AInbox request. Never grants native capabilities.</summary>
public sealed class WorkshopSetup(WorkshopService workshop, TodoGraphDbContext db, TaskSupplementGate gate,
    IServiceProvider services, IProjectRepository projects, IProcessRunRepository runs)
{
    public async Task<WorkshopSetupState> ReadAsync(Guid projectId, Guid chatId, Guid checkId, CancellationToken token)
    {
        var (_, report) = await Current(projectId, chatId, checkId, token);
        var request = await Original(report, token);
        return new(request.Status, request.Reply?.Text);
    }
    public async Task<WorkshopSetupState> ReplyAsync(Guid projectId, Guid chatId, Guid checkId, WorkshopSetupDecision input, CancellationToken token)
    {
        if (input.Decision == "close-stale") return await CloseStaleAsync(projectId, chatId, checkId, input, token);
        var text = input.Decision switch { "continue" => "Продолжить", "defer" => "Отложить", "cancel" => "Отмена", _ => throw new ArgumentException("Выберите продолжение, отсрочку или отмену.") };
        var (prior, _) = await Current(projectId, chatId, checkId, token);
        using var authority = await gate.EnterAsync(prior.TaskId, token);
        var (row, report) = await Current(projectId, chatId, checkId, token);
        if (row.Id != input.AssignmentId || row.Id != prior.Id || row.RequestId != prior.RequestId || row.State != "Running" || report.Status != "Waiting")
            throw new InvalidOperationException("Исходная проверка больше не ожидает этого решения. Обновите её состояние.");
        var owner = await projects.GetWorkContextAsync(row.ProjectId, row.TaskId, token);
        var run = await runs.GetForWorkContextAsync(row.TaskId, token);
        if (owner is null || owner.IsArchived || run?.Id != row.ContextRunId || run?.Status is ProcessRunStatus.Stopped or ProcessRunStatus.Stopping ||
            DevelopmentContext.Revision(owner, run, false) != row.ContextRevision)
            throw new InvalidOperationException("Контекст изменён или остановлен. Ответ не перенесён на другую работу.");
        var request = await Original(report, token);
        if (request.Status != "pending")
        {
            if (request.Reply?.Text != text) throw new InvalidOperationException("В AInbox уже сохранён другой ответ или обращение закрыто. Обновите исходный запрос.");
            return new(request.Status, request.Reply.Text);
        }
        var saved = await Client().ReplyAsync(request.Id, text, token);
        if (saved.Id != request.Id || saved.ExternalId != request.ExternalId) throw new IOException("Ответ AInbox относится к другому обращению. Применение не подтверждено.");
        return new(saved.Status, saved.Reply?.Text);
    }
    private async Task<WorkshopSetupState> CloseStaleAsync(Guid projectId, Guid chatId, Guid checkId, WorkshopSetupDecision input, CancellationToken token)
    {
        var (prior, _) = await Current(projectId, chatId, checkId, token);
        using var authority = await gate.EnterAsync(prior.TaskId, token);
        var (row, _) = await Current(projectId, chatId, checkId, token);
        if (row.Id != input.AssignmentId || row.Id != prior.Id || row.RequestId != prior.RequestId || !CanClose(row.State))
            throw new InvalidOperationException("Закрытие доступно только для исходного завершённого поручения. Неизвестный или активный исполнитель сначала требует сверки/Stop.");
        var journal = WorkshopVerification.Journal(db, chatId, row.RequestId);
        var report = WorkshopVerification.Reports(journal).Single(check => check.RequestId == checkId);
        if (report.Status is not ("Waiting" or "Publishing" or "Interrupted" or "Unknown") || report.InboxRequestId is null)
            throw new InvalidOperationException("Нет подтверждённого устаревшего запроса настройки. Неизвестное исполнение не повторяется.");
        var request = await Original(report, token);
        if (request.Status is "pending" or "answered")
        {
            await Client().CancelAsync(request.Id, token);
            request = await Original(report, token); // A lost POST never counts as confirmed closure.
        }
        if (request.Status is not ("cancelled" or "applied" or "rejected"))
            throw new IOException("AInbox не подтвердил закрытие исходного обращения. Сверьте тот же ID; новый запрос не создавался.");
        var closure = new SetupClosure(report.RequestId, report.Key, report.Revision, request.Id, request.Status, DateTimeOffset.UtcNow);
        var path = ClosurePath(journal, checkId); PluginGit.DemandPlain(path);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(closure, WorkshopVerification.Json), token);
        File.Move(temporary, path, true);
        return new(request.Status, request.Reply?.Text);
    }
    internal static bool CanClose(string? state) => state is "Completed" or "Blocked" or "Cancelled" or "Interrupted" or "AccessRejected";
    private sealed record SetupClosure(Guid RequestId, string Key, string Revision, long InboxRequestId, string Status, DateTimeOffset CheckedAt);
    private static string ClosurePath(string journal, Guid id) => Path.Combine(journal, "checks", id.ToString("N") + "-setup-closure.json");
    internal static WorkshopVerificationReport ProjectClosure(string journal, WorkshopVerificationReport report)
    {
        var path = ClosurePath(journal, report.RequestId);
        if (!File.Exists(path)) return report;
        PluginGit.DemandPlain(path);
        var closure = JsonSerializer.Deserialize<SetupClosure>(File.ReadAllText(path), WorkshopVerification.Json) ?? throw new IOException("Квитанция сверки запроса повреждена.");
        if (closure.RequestId != report.RequestId || closure.Key != report.Key || closure.Revision != report.Revision || closure.InboxRequestId != report.InboxRequestId || closure.Status is not ("cancelled" or "applied" or "rejected"))
            throw new IOException("Квитанция сверки относится к другому запросу.");
        return report with { Status = "Blocked", CanCloseSetup = false,
            Message = "Сверка завершена: исходное обращение AInbox №" + closure.InboxRequestId + " закрыто (" + closure.Status + "). Исполнитель остановлен, ответ не применяется и проверка не перезапускается. Старое предложение настройки больше не действует. Для дальнейшей разработки задайте новое явное поручение; отсутствие runtime-стенда не снимается согласием.",
            SetupMessage = report.SetupMessage is null ? null : "Историческое содержание закрытого запроса:\n" + report.SetupMessage };
    }
    private IInboxTextRequests Client() => services.GetService<IInboxTextRequests>() ?? throw new InvalidOperationException("AInbox не подключён. Ответ не отправлен; восстановите подключение и сверьте исходное обращение.");
    private async Task<InboxTextRequest> Original(WorkshopVerificationReport report, CancellationToken token)
    {
        if (report.InboxRequestId is not { } id) throw new InvalidOperationException("Публикация запроса ещё не подтверждена. Ответ недоступен до сохранения того же обращения в AInbox.");
        var request = await Client().GetAsync(id, token) ?? throw new KeyNotFoundException("Исходное обращение AInbox отсутствует.");
        if (request.ExternalId != "workshop-check-" + report.RequestId.ToString("N")) throw new InvalidOperationException("Обращение не связано с исходной проверкой. Чужой ответ не применяется.");
        return request;
    }
    private async Task<(DevelopmentAssignmentRecord Row, WorkshopVerificationReport Report)> Current(Guid projectId, Guid chatId, Guid checkId, CancellationToken token)
    {
        var view = await workshop.ReadAsync(projectId, chatId, token);
        var turn = view.Turns.SingleOrDefault(turn => turn.Checks.Any(check => check.RequestId == checkId)) ?? throw new KeyNotFoundException();
        var report = turn.Checks.SingleOrDefault(check => check.RequestId == checkId) ?? throw new KeyNotFoundException();
        var id = turn.Execution?["id"]?.GetValue<long>() ?? throw new InvalidOperationException("Нет исходного поручения проверки.");
        var row = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(row => row.Id == id && row.ProjectId == projectId, token);
        if (row.RequestId != turn.Input.RequestId) throw new InvalidOperationException("Поручение проверки изменено.");
        return (row, report);
    }
}
