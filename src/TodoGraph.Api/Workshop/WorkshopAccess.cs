using Microsoft.EntityFrameworkCore;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Api.Development;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopAccessView(long? AssignmentId, IReadOnlyList<InboxNativePermission> Items);
public sealed record WorkshopAccessDecision(long AssignmentId, string Decision);

/// <summary>Workshop consumer/UI boundary. AInbox owns durable requests, delivery and addressed replies.</summary>
public sealed class WorkshopAccess(WorkshopService workshop, TodoGraphDbContext db, ISessionTransport transport,
    TaskSupplementGate gate, IServiceProvider services, IProjectRepository projects, IProcessRunRepository runs)
{
    public async Task<WorkshopAccessView> ReadAsync(Guid projectId, Guid id, CancellationToken token)
    {
        var row = await Current(projectId, id, token);
        if (row?.ExecutorChatId is not { } chatId) return new(row?.Id, []);
        using var native = await transport.ConnectChatAsync(chatId, token);
        return new(row.Id, (await Client().ListAsync(native.NativeSessionId, token)).Where(item => item.State != "sent").ToArray());
    }
    internal static async Task<bool> WasRejectedAsync(IServiceProvider services, DevelopmentAssignmentRecord row, CancellationToken token)
    {
        if (!WorkshopAuthoring.Scoped(row.ContextJson) || row.ExecutorChatId is not { } chatId || services.GetService<IInboxNativePermissions>() is not { } inbox) return false;
        using var native = await services.GetRequiredService<ISessionTransport>().ConnectChatAsync(chatId, token);
        // One assignment owns this native session. An explicit reject remains authoritative
        // if delivery was uncertain: after drain no work may auto-continue against it.
        return (await inbox.ListAsync(native.NativeSessionId, token)).Any(item => item.SessionId == native.NativeSessionId && item.Decision == "reject" && item.State is "sent" or "unknown");
    }
    public async Task<InboxNativePermission> ReplyAsync(Guid projectId, Guid id, long permissionId, WorkshopAccessDecision input, CancellationToken token)
    {
        if (permissionId <= 0 || input.Decision is not ("once" or "reject" or "reconcile")) throw new ArgumentException("Нужно явное решение по запросу доступа.");
        var prior = await Current(projectId, id, token) ?? throw new InvalidOperationException("Поручение уже не ожидает решения.");
        using var authority = await gate.EnterAsync(prior.TaskId, token);
        var row = await Current(projectId, id, token);
        if (row is not { ExecutorChatId: not null } || row.Id != input.AssignmentId || row.Id != prior.Id || row.RequestId != prior.RequestId || row.State != "Running")
            throw new InvalidOperationException("Поручение изменено или остановлено. Решение не перенесено на другую работу.");
        var owner = await projects.GetWorkContextAsync(row.ProjectId, row.TaskId, token);
        var run = await runs.GetForWorkContextAsync(row.TaskId, token);
        if (owner is null || owner.IsArchived || run?.Id != row.ContextRunId || run?.Status is ProcessRunStatus.Stopped or ProcessRunStatus.Stopping ||
            DevelopmentContext.Revision(owner, run, false) != row.ContextRevision)
            throw new InvalidOperationException("Контекст поручения изменился или остановлен. Запрос не получает разрешение для другой работы.");
        using var native = await transport.ConnectChatAsync(row.ExecutorChatId.Value, token);
        await WorkshopAuthoring.DemandCurrentPermissionsAsync(native, row, token);
        return await Client().ReplyAsync(native.NativeSessionId, permissionId, input.Decision, token);
    }
    private IInboxNativePermissions Client() => services.GetService<IInboxNativePermissions>() ?? throw new InvalidOperationException("AInbox не подключён. Запрос доступа не подтверждён; подключите сервис и повторите проверку.");
    private async Task<DevelopmentAssignmentRecord?> Current(Guid projectId, Guid id, CancellationToken token)
    {
        // This projection verifies the exact saved intent and host receipt, without re-running Git status.
        var view = await workshop.ReadAsync(projectId, id, token);
        var execution = view.Turns.LastOrDefault()?.Execution;
        if (execution?["status"]?.GetValue<string>() is not ("Running" or "CreatingChat")) return null;
        var assignmentId = execution["id"]!.GetValue<long>();
        return await db.DevelopmentAssignments.AsNoTracking().SingleOrDefaultAsync(row => row.Id == assignmentId && row.ProjectId == projectId && (row.State == "Running" || row.State == "CreatingChat"), token);
    }
}
