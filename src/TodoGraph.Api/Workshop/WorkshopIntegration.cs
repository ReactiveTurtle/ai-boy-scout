using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.Api.Development;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopIntegrationDecision(long AssignmentId, string Action);
// Trusted constructor/DI-only harness seam, never a config/env/API admission switch.
internal sealed record WorkshopIntegrationFixture(Func<string, WorkshopBuildIntegrationProcess> Process);

/// <summary>Addressed human decisions and bounded source maintenance, never a native-agent restart.</summary>
public sealed class WorkshopIntegration(WorkshopService workshop, WorkshopStore store, WorkshopOwners owners, WorkshopPluginCatalog catalog,
    TodoGraphDbContext db, TaskSupplementGate gate, IServiceProvider services, IHostApplicationLifetime lifetime)
{
    public async Task<WorkshopIntegrationView> ReadAsync(Guid projectId, Guid chatId, Guid id, CancellationToken token)
    {
        var current = await Current(projectId, chatId, id, token);
        var view = await Engine(current.Platform).ViewAsync(current.Receipts, id, token);
        return current.Row.State is "Running" or "CreatingChat" or "Queued" or "Uncertain"
            ? view with { Actions = view.Actions.Where(action => action is "agree" or "reject" or "defer" or "cancel").ToArray(),
                Notice = view.Notice + " Адресное maintenance-восстановление станет доступно после штатной остановки/сверки исходного исполнителя." } : view;
    }
    public async Task<WorkshopIntegrationView> ActAsync(Guid projectId, Guid chatId, Guid id, WorkshopIntegrationDecision input, CancellationToken token)
    {
        var initial = await Current(projectId, chatId, id, token);
        if (initial.Row.Id != input.AssignmentId) throw new InvalidOperationException("Решение относится к другому исходному поручению.");
        if (input.Action is "agree" or "reject" or "defer" or "cancel")
        {
            using var guard = await gate.EnterAsync(initial.Row.TaskId, token);
            var current = await Current(projectId, chatId, id, token);
            if (current.Row.Id != input.AssignmentId || current.Row.ContextJson != initial.Row.ContextJson)
                throw new UnauthorizedAccessException("Контекст решения изменился.");
            if (current.Row.State is "Uncertain" or "CreatingChat" or "Queued") throw new InvalidOperationException("Сначала сверьте/остановите исходного исполнителя. Решение не перенесено на неизвестное исполнение.");
            return await Engine(current.Platform).ReplyAsync(current.Receipts, id, input.Action, token);
        }
        if (input.Action is not ("reconcile" or "publish" or "prepare-repair" or "apply" or "repair")) throw new ArgumentException("Неизвестное действие source-интеграции.");
        // Keep the managed directory admission, not the task-input/build lock, while
        // waiting for the queue. A navigation disconnect is not a server-side Stop.
        using var repository = services.GetRequiredService<DevelopmentWorktreeGate>().TryEnter(initial.Plugin.Repository)
            ?? throw new InvalidOperationException("Репозиторий занят. Дождитесь завершения/штатной остановки его работы, затем сверьте тот же план.");
        await DemandCurrent(token);
        await Engine(initial.Platform).RecoverAsync(initial.Receipts, id, initial.Plugin, input.Action, DemandCurrent, lifetime.ApplicationStopping);
        return await ReadAsync(projectId, chatId, id, lifetime.ApplicationStopping);

        async Task DemandCurrent(CancellationToken ct)
        {
            using var authority = await gate.EnterAsync(initial.Row.TaskId, ct);
            var current = await Current(projectId, chatId, id, ct);
            if (current.Row.Id != input.AssignmentId || current.Row.ContextJson != initial.Row.ContextJson || current.Plugin != initial.Plugin)
                throw new UnauthorizedAccessException("Владелец/исходное поручение изменились после решения.");
            if (current.Row.State is "Running" or "CreatingChat" or "Queued" or "Uncertain")
                throw new InvalidOperationException("Исходный агент ещё работает либо его исход неизвестен. Сначала штатно остановите/сверьте его; maintenance не продолжает старую сессию.");
            var owner = await services.GetRequiredService<IProjectRepository>().GetWorkContextAsync(current.Row.ProjectId, current.Row.TaskId, ct);
            var run = await services.GetRequiredService<IProcessRunRepository>().GetForWorkContextAsync(current.Row.TaskId, ct);
            if (owner is null || owner.IsArchived || run?.Id != current.Row.ContextRunId)
                throw new UnauthorizedAccessException("Исходный контекст недоступен/архивирован/сменился. План не применяется в другом контексте; восстановите исходный либо подготовьте отдельный актуальный план.");
            PluginGit.DemandPlain(current.Plugin.Repository);
            if (!Directory.Exists(Path.Combine(current.Plugin.Repository, ".git")) ||
                !PluginGit.Same(await PluginGit.Required(current.Plugin.Repository, ["rev-parse", "--show-toplevel"], ct), current.Plugin.Repository))
                throw new UnauthorizedAccessException("Source maintenance разрешён только основной Git-копии владельца.");
            await services.GetRequiredService<IPluginProjectContext>().DemandIdleAsync(current.Plugin.ProjectId, current.Plugin.Repository, ct);
            if (!await services.GetRequiredService<DevelopmentExecutionAccess>().CanUseAsync(current.Plugin.Repository, null, null, null, ct))
                throw new InvalidOperationException("Есть незавершённое исполнение в репозитории. Сначала завершите/сверьте его; исходный план сохранён.");
        }
    }
    private WorkshopProjectWrite Engine(string platform) => new(platform, Path.Combine(WorkshopVerification.DataRoot(db), "workshop-build-fences"), services.GetService<IInboxTextRequests>(), null,
        services.GetService<WorkshopIntegrationFixture>()?.Process(platform));
    private async Task<Context> Current(Guid projectId, Guid chatId, Guid id, CancellationToken token)
    {
        var view = await workshop.ReadAsync(projectId, chatId, token);
        var matches = view.Turns.Where(turn => turn.Integrations.Any(item => item.RequestId == id)).ToArray();
        if (matches.Length != 1) throw new KeyNotFoundException("Исходная интеграция недоступна/неоднозначна.");
        var turn = matches[0]; var report = turn.Integrations.Single(item => item.RequestId == id);
        var assignment = turn.Execution?["id"]?.GetValue<long>() ?? throw new InvalidOperationException("Нет исходного assignment.");
        var row = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(item => item.Id == assignment && item.ProjectId == projectId, token);
        var record = await store.ReadForDisplayAsync(projectId, chatId, token);
        var original = record.Turns.Single(item => item.Input.RequestId == turn.Input.RequestId);
        var source = await db.TaskSupplements.AsNoTracking().SingleAsync(item => item.Id == row.SourceSupplementId, token);
        if (row.RequestId != turn.Input.RequestId || !WorkshopAuthoring.Scoped(row.ContextJson) || source.RequestId != row.RequestId || source.ProjectId != projectId ||
            source.Source is not ("WorkshopChat" or "PluginAction") || JsonSerializer.Serialize(original.Assignment, WorkshopStore.Json) != source.ContextJson)
            throw new UnauthorizedAccessException("Нет точного исходного host-поручения/источника мастерской.");
        var platform = (await owners.ListAsync(token)).Single(item => item.Id == "todograph").Directory ?? throw new InvalidOperationException("Корень TodoGraph не настроен.");
        var plugin = (await catalog.PluginsAsync(token)).SingleOrDefault(item => item.Key == report.Key && item.OwnerId == "todograph") ?? throw new InvalidOperationException("Исходный source-пакет недоступен. Восстановите исходники; обращение и история сохранены.");
        if (!PluginGit.Same(plugin.Repository, platform)) throw new UnauthorizedAccessException("Корень source-пакета изменился.");
        return new(row, plugin, platform, WorkshopVerification.Journal(db, chatId, row.RequestId));
    }
    private sealed record Context(DevelopmentAssignmentRecord Row, WorkshopSourcePlugin Plugin, string Platform, string Receipts);
}
