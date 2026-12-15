using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;

namespace TodoGraph.SafeRebase;

// Only the existing addressed AInbox request may receive a human reply. No local approval ledger.
internal static class RebaseInbox
{
    public static string ExternalId(RebaseOperation op, string kind) => "safe-rebase:" + op.Id.ToString("N") +
        (kind == "text" ? ":question:" + op.Cycle : ":wait:" + op.Cycle + ":" + op.WaitingPhase);
    public static string Message(RebaseOperation op) => "Проект: " + op.ProjectId + "\nWorktree: " + op.Input.Directory + "\n" +
        (op.State == "Question" ? op.Question + "\nОтвет уточняет план, но не разрешает Git-действия."
        : op.Message + "\nRecheck означает только повторную проверку условий в прежних границах; не выдаёт недостающие разрешения и не повторяет неизвестную Git-команду. Отмена не выполняет rebase --abort и сохраняет файлы.");
    private static IResult Json(JsonObject value, int status = 200) => Results.Text(value.ToJsonString(OperationStore.Json), "application/json", statusCode: status);
    private static IResult Failure(string message, int status = 409) => Json(new JsonObject { ["error"] = message }, status);
    private static IResult Unknown(Guid id, string message) => Json(new JsonObject { ["requestId"] = id, ["state"] = "Unknown", ["error"] = message }, 409);
    private static IResult Receipt(Guid id, bool matched) => Json(new JsonObject
    {
        ["requestId"] = id, ["state"] = "Completed", ["result"] = new JsonObject { ["replyObserved"] = true, ["requestedValueObserved"] = matched }
    });
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/operations/{id:guid}/inbox", async (Guid projectId, Guid id, [FromServices] RebaseWorkflow workflow, [FromServices] OperationStore store, CancellationToken ct) =>
        {
            await workflow.Enabled(projectId, ct); var op = store.Get(projectId, id);
            return Json(new JsonObject { ["id"] = op.InboxId, ["kind"] = op.State == "Question" ? "text" : "choice",
                ["message"] = Message(op), ["waiting"] = op.State is "Question" or "Waiting" });
        });
        endpoints.MapPost("/projects/{projectId:guid}/operations/{id:guid}/inbox-reply", async (Guid projectId, Guid id, HttpContext http,
            [FromServices] OperationStore store, [FromServices] RebaseWorkflow workflow, [FromServices] IServiceProvider services, CancellationToken ct) =>
        {
            var input = await http.Request.ReadFromJsonAsync(RebaseJson.Default.InboxReplyInput, ct) ?? throw new BadHttpRequestException("Нужен адресный ответ.");
            if (input.RequestId == Guid.Empty || input.InboxId <= 0 || input.Kind is not ("text" or "choice") ||
                string.IsNullOrWhiteSpace(input.Value) || input.Value.Length > 8000 || input.Kind == "choice" && input.Value is not ("recheck" or "defer" or "cancel"))
                return Failure("Нужны RequestId, адрес обращения и допустимый ответ.", 400);
            await workflow.Enabled(projectId, ct);
            using var lease = store.Lease(id); var op = store.Get(projectId, id);
            var intents = op.InboxReplies ?? [];
            var prior = intents.SingleOrDefault(x => x.Input.RequestId == input.RequestId);
            if (prior is not null && prior.Input != input) return Failure("RequestId уже связан с другим ответом.");
            if (prior is null && (op.Revision != input.ExpectedRevision || op.InboxId != input.InboxId ||
                op.State != (input.Kind == "text" ? "Question" : "Waiting")))
                return Failure("Обращение или версия операции изменились. Обновите состояние, черновик сохранён.");
            if (prior is null && intents.Any(x => x.Input.InboxId == input.InboxId))
                return Failure("Ответ на это обращение уже имеет исходный RequestId. Сверьте его, не создавайте новый.");
            var external = prior is null ? ExternalId(op, input.Kind) : null;
            var expectedPrefix = "safe-rebase:" + op.Id.ToString("N") + (input.Kind == "text" ? ":question:" : ":wait:");
            try
            {
                string actualExternal, status; string? observed;
                var text = services.GetService<IInboxTextRequests>(); var choice = services.GetService<IInboxChoiceRequests>();
                if (input.Kind == "text")
                {
                    if (text is null) return Failure("AInbox text API недоступен. Восстановите подключение; ответ не отправлен.", 503);
                    var request = await text.GetAsync(input.InboxId, ct) ?? throw new InvalidOperationException("Обращение AInbox не найдено.");
                    actualExternal = request.ExternalId; status = request.Status; observed = request.Reply?.Text;
                }
                else
                {
                    if (choice is null) return Failure("AInbox choice API недоступен. Восстановите подключение; ответ не отправлен.", 503);
                    var request = (await choice.ListAsync(null, ct)).SingleOrDefault(x => x.Id == input.InboxId) ?? throw new InvalidOperationException("Обращение AInbox не найдено.");
                    actualExternal = request.ExternalId; status = request.Status; observed = request.Reply?.OptionId;
                }
                if (external is not null ? actualExternal != external : !actualExternal.StartsWith(expectedPrefix, StringComparison.Ordinal))
                    return Failure("Обращение не принадлежит этой операции. Ответ не отправлен.");
                if (observed is not null || status is "Cancelled" or "Resolved")
                {
                    // Another channel may have answered first. Do not overwrite that decision.
                    if (prior is not null && !prior.Confirmed)
                        store.Save(op with { InboxReplies = intents.Select(x => x.Input.RequestId == input.RequestId ? x with { Confirmed = true } : x).ToArray() });
                    return Receipt(input.RequestId, observed == input.Value);
                }
                if (prior is not null)
                    return Unknown(input.RequestId, "Ответ ещё не подтверждён AInbox. Отправка не повторена; сохранён исходный RequestId. Проверьте то же обращение после восстановления связи.");
                if (intents.Length >= 256) return Failure("Достигнут лимит адресных ответов; история не удалена.");
                op = store.Save(op with { InboxReplies = [.. intents, new(input)] });
                // Save before dispatch. Replay only observes this same request, never sends again after uncertainty.
                bool matched;
                if (input.Kind == "text")
                {
                    var result = await text!.ReplyAsync(input.InboxId, input.Value, ct);
                    matched = result.Id == input.InboxId && result.ExternalId == actualExternal && result.Reply?.Text == input.Value;
                }
                else
                {
                    var result = await choice!.ReplyAsync(input.InboxId, input.Value, ct);
                    matched = result.Id == input.InboxId && result.ExternalId == actualExternal && result.Reply?.OptionId == input.Value;
                }
                if (!matched) return Unknown(input.RequestId, "AInbox не подтвердил точный адресный ответ. Проверьте исходный запрос; новый не создаётся.");
                store.Save(op with { InboxReplies = op.InboxReplies!.Select(x => x.Input.RequestId == input.RequestId ? x with { Confirmed = true } : x).ToArray() });
                return Receipt(input.RequestId, true);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return store.Get(projectId, id).InboxReplies?.Any(x => x.Input.RequestId == input.RequestId) == true
                    ? Unknown(input.RequestId, "Ответ не подтверждён: " + error.Message + ". Повторная отправка запрещена; доступна адресная сверка.")
                    : Failure("Ответ не отправлен: " + error.Message + ". Восстановите штатный AInbox API и повторите действие.", 503);
            }
        });
    }
}
