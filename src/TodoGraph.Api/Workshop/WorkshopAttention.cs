namespace TodoGraph.Api.Workshop;

public sealed record WorkshopAttentionItem(Guid ProjectId, Guid ChatId, string Reason, int Requests);
public sealed record WorkshopAttentionView(IReadOnlyList<WorkshopAttentionItem> Items, IReadOnlyList<string> Errors);

/// <summary>Read-only host navigation projection, never a second request/session store.</summary>
public sealed class WorkshopAttention(WorkshopService workshop, WorkshopAccess access, WorkshopSetup setup, WorkshopIntegration integration)
{
    public async Task<WorkshopAttentionView> ReadAsync(CancellationToken token)
    {
        var catalog = await workshop.CatalogAsync(token);
        var items = new List<WorkshopAttentionItem>();
        var errors = catalog.Owners.Where(owner => owner.Error is not null).Select(owner => owner.Name + ": " + owner.Error).ToList();
        foreach (var chat in catalog.Items)
        {
            try
            {
                var reports = await workshop.IntegrationReportsAsync(chat.ProjectId, chat.Id, token);
                var unresolved = reports.Where(report => report.Status is not ("Completed" or "Rejected" or "Deferred" or "Cancelled" or "RepairRejected" or "RepairDeferred" or "RepairCancelled")).ToArray();
                var requiring = false;
                foreach (var report in unresolved)
                {
                    var state = await integration.ReadAsync(chat.ProjectId, chat.Id, report.RequestId, token);
                    if (state.Report.Status is "Rejected" or "Deferred" or "Cancelled" or "RepairRejected" or "RepairDeferred" or "RepairCancelled") continue;
                    items.Add(new(chat.ProjectId, chat.Id, state.RequestStatus == "pending" ? "Нужно решение по включению source-проекта в сборку." : "Source-интеграция требует адресной сверки/восстановления.", state.RequestStatus == "pending" ? 1 : 0));
                    requiring = true; break;
                }
                if (requiring) continue;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException || error is OperationCanceledException && !token.IsCancellationRequested)
            { items.Add(new(chat.ProjectId, chat.Id, "Статус source-интеграции не подтверждён. Восстановите доступ и сверьте исходный план.", 0)); errors.Add(error.Message); continue; }
            var reason = chat.Status switch
            {
                "Blocked" => "Работа приостановлена: нужны вводные или устранение причины.",
                "Uncertain" or "Unconfirmed" => "Исход действия требует сверки.",
                "Interrupted" => "Работа прервана: проверьте результат перед продолжением.",
                "Rejected" => "Поручение не принято: исправьте причину.",
                _ => null
            };
            if (reason is not null && chat.Status != "Blocked") { items.Add(new(chat.ProjectId, chat.Id, reason, 0)); continue; }
            if (chat.Status is not ("Running" or "CreatingChat" or "Queued" or "Blocked")) continue;
            try
            {
                var view = await workshop.ReadAsync(chat.ProjectId, chat.Id, token);
                var turn = view.Turns.LastOrDefault();
                var latestChecks = turn?.Checks.GroupBy(check => check.Key).Select(group => group.Last()).ToArray() ?? [];
                if (chat.Status == "Blocked")
                {
                    var deferred = latestChecks.Any(check => check.Status is "Cancelled" or "Deferred") && latestChecks.All(check => check.Status is "Passed" or "Cancelled" or "Deferred");
                    if (!deferred) items.Add(new(chat.ProjectId, chat.Id, reason!, 0));
                    continue;
                }
                var waiting = latestChecks.FirstOrDefault(check => check.Status == "Waiting");
                if (waiting is not null)
                {
                    var source = await setup.ReadAsync(chat.ProjectId, chat.Id, waiting.RequestId, token);
                    if (source.Status == "pending") items.Add(new(chat.ProjectId, chat.Id, "Нужно решение по настройке проверки.", 1));
                    continue;
                }
                if (latestChecks.Any(check => check.Status is "Unknown" or "Blocked"))
                { items.Add(new(chat.ProjectId, chat.Id, "Проверка требует восстановления или настройки. Сверьте её исходное состояние.", 0)); continue; }
                if (chat.Status == "Queued" && turn?.Execution?["error"]?.GetValue<string>() is { Length: > 0 } error)
                { items.Add(new(chat.ProjectId, chat.Id, error, 0)); continue; }
                var permissions = await access.ReadAsync(chat.ProjectId, chat.Id, token);
                var requests = permissions.Items.Count(item => item.State is "pending" or "unknown");
                if (requests > 0) items.Add(new(chat.ProjectId, chat.Id, permissions.Items.Any(item => item.State == "unknown")
                    ? "Исход ответа на разрешение требует сверки." : "Нужно ваше разрешение на чтение или поиск.", requests));
            }
            catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                items.Add(new(chat.ProjectId, chat.Id, "Статус запросов неизвестен: восстановите доступ к источнику.", 0));
                errors.Add("Не удалось проверить запросы чата «" + chat.Title + "»: " + error.Message);
            }
        }
        return new(items.OrderByDescending(item => item.Requests > 0).ToArray(), errors);
    }
}
