using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Inbox;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Applications;

/// <summary>Addressed recovery of a prior runtime's original claim; owns neither native resources nor Inbox decisions.</summary>
public sealed class ApplicationLaunchRecovery(IServiceScopeFactory scopes, ApplicationLaunchAttempts attempts,
    TaskApplicationRuntime runtime, ApplicationLaunchBindings bindings, TimeProvider clock)
{
    private readonly SemaphoreSlim budget = new(1, 1);
    private int workerOffset;
    private static bool Terminal(ApplicationLaunchAttempt row) => row.State is "Completed" or "Cancelled";
    private static string Address(ApplicationLaunchAttempt row, ApplicationLaunchRecoveryState state) => $"application-launch-recovery:{row.Key.ProjectId:N}:{row.Key.Id:N}:{state.DecisionId:N}";
    private static InboxChoiceOption[] Options(ApplicationLaunchRecoveryState state) => [
        .. (state.Fingerprint is null ? Array.Empty<InboxChoiceOption>() : [new InboxChoiceOption("close", "Завершить учёт старой попытки", "Я проверил остальные эффекты. Только исходная запись, без Stop и повторного запуска.")]),
        new("defer", "Отложить", "Сохранить блокировку и вернуться позже."), new("cancel", "Отменить сверку", "Старый claim и история остаются; никаких процессов не останавливаем.")];

    public async Task<ApplicationLaunchRecoveryView[]> ReadAsync(Guid projectId, string directory, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        _ = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var path = WorktreeApplicationAddress.Full(directory);
        return (await attempts.ReadRecoveriesAsync(projectId, path, token)).Select(pair => View(pair.Attempt, pair.Recovery)).ToArray();
    }

    private static ApplicationLaunchRecoveryView View(ApplicationLaunchAttempt row, ApplicationLaunchRecoveryState? state) =>
        new(row.Key.Id, row.Key.Revision, row.Intent.Action?.Component ?? row.Intent.Services[0].ComponentName ?? "Весь запуск", row.Intent.Services[0].WorktreePath,
            row.PluginId, !Terminal(row) && !row.OwnedByCurrentRuntime && (state is null || !state.ResolutionPending &&
                (state.State is "Deferred" or "Cancelled" or "Changed" || state.State == "Blocked" && state.InboxId is null)), state);

    private async Task<(ApplicationLaunchAttempt Row, ApplicationLaunchRecoveryState? State)> Current(Guid projectId, Guid id, CancellationToken token)
    {
        return await attempts.ReadRecoveryAsync(projectId, id, token);
    }

    public async Task<ApplicationLaunchRecoveryView> CheckAsync(Guid projectId, Guid id, CheckApplicationLaunchRecovery input, CancellationToken token)
    {
        if (input.RequestId == Guid.Empty) throw new ArgumentException("Сохраните UUID сверки до её отправки.");
        if (!await budget.WaitAsync(0, token)) throw Busy();
        try
        {
            var (row, old) = await Current(projectId, id, token);
            if (old?.DecisionId == input.RequestId) return View(row, old);
            if (row.Key.Revision != input.ExpectedRevision || !View(row, old).CanCheck) throw new InvalidOperationException("Попытка или адресный запрос изменились. Перечитайте исходный статус.");
            await using var scope = scopes.CreateAsyncScope();
            var project = await Project(scope.ServiceProvider, projectId, token);
            using var admission = runtime.BeginRecovery(row);
            var history = old is null ? [] : (old.PreviousDecisions ?? []).Append(new ApplicationLaunchRecoveryHistory(old.DecisionId, old.InboxId, old.State)).ToArray();
            if (history.Length > 32) throw new InvalidOperationException("Достигнут лимит32 сверок исходной попытки. Сохраните историю перед отдельным решением; исходный claim не изменён.");
            var state = new ApplicationLaunchRecoveryState(input.RequestId, project.FullPath, "Checking", "Сверяем исходные ресурсы; процессы не останавливаем.", PreviousDecisions: history);
            row = await attempts.WriteRecoveryAsync(row.Key, old?.DecisionId, state, false, token);
            await InspectAsync(row, state, scope.ServiceProvider, token);
            var current = await Current(projectId, id, token);
            return View(current.Row, current.State);
        }
        finally { budget.Release(); }
    }

    private async Task InspectAsync(ApplicationLaunchAttempt row, ApplicationLaunchRecoveryState state, IServiceProvider services, CancellationToken token)
    {
        try
        {
            var result = await Evidence(row, state, services, token);
            state = state with { State = result.Check.CanClose ? "AwaitingDelivery" : "Blocked", Message = result.Check.Summary,
                Fingerprint = result.Check.CanClose ? result.Check.Fingerprint : null, ProviderVersion = result.Version, CheckedAt = clock.GetUtcNow(), DeliveryError = null };
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException or ArgumentException or HttpRequestException)
        { state = state with { State = "Blocked", Message = "Проверка не подтверждена. Исходная попытка сохранена. " + error.Message, CheckedAt = clock.GetUtcNow() }; }
        state = state with { RequestMessage = Draft(row, state).Message };
        await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state, false, token);
    }

    private async Task<(ApplicationLaunchRecoveryCheck Check, string Version)> Evidence(ApplicationLaunchAttempt row, ApplicationLaunchRecoveryState state, IServiceProvider services, CancellationToken token)
    {
        // Never reuse a tracked Project across an await/check/restart boundary.
        await using var freshScope = scopes.CreateAsyncScope();
        services = freshScope.ServiceProvider;
        var project = await Project(services, row.Key.ProjectId, token);
        if (!WorktreeApplicationAddress.Same(project.FullPath, state.Repository)) throw new InvalidOperationException("Корень проекта изменился; восстановите исходный контекст, не переносите старую попытку.");
        var binding = bindings.Read(project.Id);
        if (binding.PluginId != row.PluginId || binding.Revision != row.BindingRevision) throw new InvalidOperationException("Выбран другой владелец или версия binding. Исходная запись не освобождена.");
        if (row.Intent.Action is not null) return (new(false, "unsupported", "Нужно отдельное подтверждение завершения исходной build операции. Отсутствие приложения не доказывает её завершение."), "unsupported");
        var providers = services.GetRequiredService<IApplicationLaunchProviders>();
        var owner = (await providers.ReadAsync(project.Id, token)).SingleOrDefault(value => value.PluginId == row.PluginId);
        if (owner is not { Enabled: true }) throw new InvalidOperationException(owner?.Reason ?? "Исходный владелец недоступен. Восстановите его совместимое подключение.");
        var common = await PluginGit.Required(project.FullPath, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        using var repositoryLease = PluginGit.Lease(common);
        var check = await providers.CheckRecoveryAsync(row.PluginId, row.Intent.Services[0], token);
        if (string.IsNullOrWhiteSpace(check.Summary) || check.Summary.Length > 8000 || check.Fingerprint.Length > 512 || check.CanClose && string.IsNullOrWhiteSpace(check.Fingerprint))
            throw new IOException("Владелец вернул неподтверждённое evidence.");
        var after = (await providers.ReadAsync(project.Id, token)).SingleOrDefault(value => value.PluginId == row.PluginId);
        if (after is not { Enabled: true } || after.Version != owner.Version) throw new InvalidOperationException("Владелец изменился во время проверки. Повторите только сверку.");
        await using (var afterScope = scopes.CreateAsyncScope())
        {
            var actual = await Project(afterScope.ServiceProvider, project.Id, token);
            if (!WorktreeApplicationAddress.Same(actual.FullPath, state.Repository) || bindings.Read(project.Id) != binding)
                throw new InvalidOperationException("Контекст или привязка изменились во время сверки; исходная попытка сохранена.");
        }
        var bound = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            { row.Intent, row.State, row.ReceivedHandles, state.Repository, Owner = row.PluginId, Version = owner.Version, Evidence = check.Fingerprint }))));
        return (check with { Fingerprint = bound }, owner.Version);
    }

    public async Task<ApplicationLaunchRecoveryView> ReplyAsync(Guid projectId, Guid id, ReplyApplicationLaunchRecovery input, CancellationToken token)
    {
        if (!await budget.WaitAsync(0, token)) throw Busy();
        try
        {
            var (row, state) = await Current(projectId, id, token);
            if (state?.DecisionId != input.DecisionId || row.Key.Revision != input.ExpectedRevision || state.InboxId is null ||
                state.State is not ("AwaitingDecision" or "Blocked") || !Options(state).Any(option => option.Id == input.OptionId)) throw new InvalidOperationException("Адресное решение изменилось или ещё не доставлено в AInbox.");
            await using var scope = scopes.CreateAsyncScope();
            _ = await Project(scope.ServiceProvider, projectId, token);
            var inbox = scope.ServiceProvider.GetRequiredService<IInboxChoiceRequests>();
            var reply = await inbox.ReplyAsync(state.InboxId.Value, input.OptionId, token);
            DemandReply(row, state, reply);
            if (reply.Reply?.OptionId != input.OptionId) throw new IOException("AInbox не подтвердил адресный ответ. Не создавайте другой запрос.");
            row = await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state with { State = "ApplyingDecision", Choice = input.OptionId, DeliveryError = null }, false, token);
            var current = await Current(projectId, id, token);
            return View(current.Row, current.State);
        }
        finally { budget.Release(); }
    }

    public async Task SynchronizeAsync(CancellationToken token)
    {
        if (!await budget.WaitAsync(0, token)) return;
        try
        {
            var work = await attempts.ReadRecoveriesAsync(null, null, token, workerOffset);
            if (work.Length == 0 && workerOffset > 0) { workerOffset = 0; work = await attempts.ReadRecoveriesAsync(null, null, token); }
            workerOffset += work.Length;
            await using var scope = scopes.CreateAsyncScope();
            var inbox = scope.ServiceProvider.GetService<IInboxChoiceRequests>();
            foreach (var pair in work)
            {
                token.ThrowIfCancellationRequested();
                var (row, state) = await Current(pair.Attempt.Key.ProjectId, pair.Attempt.Key.Id, token);
                if (state is null) continue;
                try
                {
                    if (state.State == "Checking")
                    {
                        using var admission = runtime.BeginRecovery(row);
                        await InspectAsync(row, state, scope.ServiceProvider, token); continue;
                    }
                    if (inbox is null) throw new IOException("AInbox не подключён. Содержание запроса сохранено; восстановите подключение для адресного ответа.");
                    var addressed = await inbox.PublishAsync(Draft(row, state), token);
                    DemandReply(row, state, addressed);
                    if (state.ResolutionPending)
                    {
                        await inbox.ResolveAsync(addressed.Id, state.Choice!, state.State == "Changed" ? "rejected" : "applied", state.Message, token);
                        await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state with { ResolutionPending = false, DeliveryError = null }, false, token); continue;
                    }
                    if (addressed.Status == "cancelled")
                    { await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state with { InboxId = addressed.Id, State = "Cancelled", DeliveryError = null }, false, token); continue; }
                    if (state.InboxId is null || state.DeliveryError is not null || addressed.Reply is not null && state.State != "ApplyingDecision")
                    {
                        state = state with { InboxId = addressed.Id, State = addressed.Reply is null ? state.Fingerprint is null ? "Blocked" : "AwaitingDecision" : "ApplyingDecision", Choice = addressed.Reply?.OptionId, DeliveryError = null };
                        row = await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state, false, token);
                    }
                    if (state.State != "ApplyingDecision" || state.Choice is null) continue;
                    if (addressed.Reply?.OptionId != state.Choice || addressed.Status is not ("answered" or "applied") || !Options(state).Any(option => option.Id == state.Choice))
                        throw new IOException("AInbox не подтвердил сохранённое адресное решение.");
                    if (state.Choice != "close")
                    {
                        await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state with { State = state.Choice == "defer" ? "Deferred" : "Cancelled", ResolutionPending = true,
                            Message = "Сверка " + (state.Choice == "defer" ? "отложена" : "отменена") + ". Исходная попытка и её блокировка сохранены." }, false, token); continue;
                    }
                    using var lease = runtime.BeginRecovery(row);
                    (ApplicationLaunchRecoveryCheck Check, string Version) evidence;
                    try { evidence = await Evidence(row, state, scope.ServiceProvider, token); }
                    catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException or ArgumentException or HttpRequestException)
                    {
                        await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state with { State = "Changed", ResolutionPending = true,
                            Message = "Повторная сверка не подтверждена; прежнее согласие не применено. " + error.Message }, false, token); continue;
                    }
                    if (!evidence.Check.CanClose || evidence.Check.Fingerprint != state.Fingerprint || evidence.Version != state.ProviderVersion)
                    { await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state with { State = "Changed", ResolutionPending = true, Message = "Ресурсы или владелец изменились. Старое согласие не применено. " + evidence.Check.Summary }, false, token); continue; }
                    var completed = await attempts.WriteRecoveryAsync(row.Key, state.DecisionId, state with { State = "Completed", ResolutionPending = true, CheckedAt = clock.GetUtcNow(),
                        Message = "Учёт исходной попытки завершён по адресному решению и повторной сверке. UUID и история сохранены; Start/Stop не выполнялись." }, true, token);
                    runtime.ObserveRecoveryCompletion(completed);
                }
                catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException or ArgumentException or HttpRequestException)
                {
                    var current = await Current(row.Key.ProjectId, row.Key.Id, token);
                    if (current.State?.DecisionId == state.DecisionId)
                        await attempts.WriteRecoveryAsync(current.Row.Key, state.DecisionId, current.State with { DeliveryError = error.Message }, false, token);
                }
            }
        }
        finally { budget.Release(); }
    }

    private static void DemandReply(ApplicationLaunchAttempt row, ApplicationLaunchRecoveryState state, InboxChoiceRequest reply)
    { if (reply.ExternalId != Address(row, state) || reply.Id <= 0 || state.InboxId is { } known && known != reply.Id) throw new IOException("AInbox вернул другое адресное обращение."); }
    private static PublishChoiceRequest Draft(ApplicationLaunchAttempt row, ApplicationLaunchRecoveryState state) => new(Address(row, state), "Сверка старого запуска",
        state.RequestMessage ?? $"Проект {row.Key.ProjectId}, попытка {row.Key.Id}, компонент {row.Intent.Services[0].ComponentName ?? "весь запуск"}, папка {row.Intent.Services[0].WorktreePath}.\n{state.Message}\n" +
        "Предлагается завершить только учёт исходной попытки, если это разрешено результатом сверки. Процессы и контейнеры не останавливаются, запуск не повторяется. Остальные эффекты (БД, сообщения, внешние сервисы) проверяет человек.", null, Options(state));
    private static async Task<Project> Project(IServiceProvider services, Guid projectId, CancellationToken token) =>
        await services.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
    private static InvalidOperationException Busy() => new("Другая адресная сверка уже выполняется. Дождитесь её результата; очередь и повторная команда не созданы.");
}
