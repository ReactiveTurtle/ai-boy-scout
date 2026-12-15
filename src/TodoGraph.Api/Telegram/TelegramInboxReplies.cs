using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Telegram;

/// <summary>Telegram conversations are transport drafts; the existing Inbox/Process handlers own submission.</summary>
public sealed class TelegramInboxReplies(TodoGraphDbContext db, TelegramBotClient bot,
    OpenCodeInboxCoordinator inbox, IProcessRunRepository runs, ProcessRunHandler processes,
    ProcessRunCancellation changes)
{
    public static bool CanReply(OpenCodeInboxItem item) => item.Kind == "Permission" || item.Kind == "Question" && item.Question?.Questions.Length > 0 ||
        item.Kind == "ProcessState" && item.ProcessStatus == "WaitingForUser";

    public async Task<bool> NotifyAsync(string token, TelegramSettingsRecord settings, OpenCodeInboxItem item,
        string deliveryId, CancellationToken ct)
    {
        var run = item.Kind == "ProcessState" && item.ProjectTaskId is { } taskId
            ? await runs.GetForProjectTaskAsync(taskId, ct) : null;
        if (item.Kind == "ProcessState" && (run is null || run.Id != item.ProcessRunId || run.Status != ProcessRunStatus.WaitingForUser)) return false;
        var artifacts = run?.LatestMarkdownArtifactIds().ToArray() ?? [];
        var snapshot = new TelegramRequestSnapshot(item, run?.CurrentStageExecutionId, run?.PendingInteractionId,
            artifacts, artifacts.Select(artifactId => $"{run!.Artifacts.Single(artifact => artifact.Id == artifactId).Name} ({artifactId})").ToArray(),
            null) { Form = run?.CurrentInboxForm };
        var identity = TelegramReplyJson.Write(new { deliveryId, item.Permission, item.Question, snapshot.ExecutionId, snapshot.InteractionId, snapshot.ArtifactIds });
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32].ToLowerInvariant();
        if (await db.TelegramInteractions.AnyAsync(record => record.Id == id, ct)) return false;
        var draft = new TelegramReplyDraft();
        var record = new TelegramInteractionRecord
        {
            Id = id, BotUsername = settings.BotUsername!, ChatId = settings.ChatId!.Value,
            RequestJson = TelegramReplyJson.Write(snapshot), StateJson = TelegramReplyJson.Write(draft),
        };
        var view = TelegramReplyView.Render(record, snapshot, draft, settings.AppUrl);
        if (run is not null)
        {
            foreach (var image in run.PendingPromptImages())
            {
                var imageDeliveryId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{deliveryId}:{snapshot.InteractionId}:{image.Id}")));
                if (await db.TelegramDeliveries.AnyAsync(delivery => delivery.Id == imageDeliveryId, ct)) continue;
                var label = TelegramReplyView.ImageCaption(item, image.Name);
                await bot.SendImageAsync(token, record.ChatId, label, new ArtifactImage(image.ContentType, image.Content).ReadValidated(), image.ContentType, ct);
                db.TelegramDeliveries.Add(new() { Id = imageDeliveryId, SentAt = DateTimeOffset.UtcNow });
                await db.SaveChangesAsync(ct);
            }
        }
        var message = await bot.SendAsync(token, record.ChatId, view.Text, ct, view.Keyboard);
        record.MessageId = message.GetProperty("message_id").GetInt64();
        draft.Prompts.Add(new() { MessageId = record.MessageId, Step = draft.Step, Text = view.Text });
        record.StateJson = TelegramReplyJson.Write(draft);
        db.TelegramInteractions.Add(record);
        return true;
    }

    public async Task ResumePromptsAsync(string token, TelegramSettingsRecord settings, CancellationToken ct)
    {
        var pending = await db.TelegramInteractions.Where(record => !record.Completed && record.BotUsername == settings.BotUsername &&
            record.ChatId == settings.ChatId && (record.NeedsPrompt || record.NeedsKeyboard)).ToArrayAsync(ct);
        foreach (var record in pending)
            await RefreshPromptAsync(token, settings, record, TelegramReplyJson.Read<TelegramRequestSnapshot>(record.RequestJson),
                TelegramReplyJson.Read<TelegramReplyDraft>(record.StateJson), ct);
    }

    public async Task HandleAsync(string token, TelegramSettingsRecord settings, JsonElement update, CancellationToken ct)
    {
        if (settings.ChatId is not { } chatId) return;
        var isCallback = update.TryGetProperty("callback_query", out var callback);
        var callbackId = isCallback && callback.TryGetProperty("id", out var callbackIdValue) ? callbackIdValue.GetString() : null;
        var source = isCallback ? callback : update;
        if (!source.TryGetProperty("message", out var message) || !message.TryGetProperty("chat", out var chat) ||
            chat.GetProperty("type").GetString() != "private" || chat.GetProperty("id").GetInt64() != chatId ||
            !(isCallback ? callback : message).TryGetProperty("from", out var from) ||
            from.GetProperty("id").GetInt64() != chatId) return;

        TelegramInteractionRecord? record;
        string? command = null;
        string? text = null;
        int? revision = null;
        if (isCallback)
        {
            var parts = callback.TryGetProperty("data", out var data) ? data.GetString()?.Split(':') : null;
            if (parts is not ["r", var id, var version, var action] || id.Length != 32 ||
                !int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRevision)) return;
            record = await db.TelegramInteractions.SingleOrDefaultAsync(item => item.Id == id, ct);
            revision = parsedRevision;
            command = action;
            if (record?.MessageId != message.GetProperty("message_id").GetInt64()) record = null;
        }
        else
        {
            if (!message.TryGetProperty("text", out var content)) return;
            text = content.GetString()?.Trim();
            var isReply = message.TryGetProperty("reply_to_message", out var replied) && replied.ValueKind == JsonValueKind.Object;
            var firstWord = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!isReply && (firstWord == "/start" || firstWord == $"/start@{settings.BotUsername}")) return;
            record = isReply
                ? await db.TelegramInteractions.SingleOrDefaultAsync(item => item.BotUsername == settings.BotUsername &&
                    item.ChatId == chatId && item.MessageId == replied.GetProperty("message_id").GetInt64(), ct) : null;
        }
        var feedback = "Ответьте на актуальное сообщение бота функцией «Ответить» или используйте его кнопки.";
        if (record is not null && record.ChatId == chatId && record.BotUsername == settings.BotUsername)
        {
            var updateId = update.GetProperty("update_id").GetInt64();
            if (record.Completed) feedback = "Этот запрос уже обработан или больше не ожидает ответа.";
            else if (record.LastUpdateId >= updateId) feedback = "Этот ответ уже учтён.";
            else
            {
                var request = TelegramReplyJson.Read<TelegramRequestSnapshot>(record.RequestJson);
                var draft = TelegramReplyJson.Read<TelegramReplyDraft>(record.StateJson);
                if (revision is not null && revision != draft.Revision)
                    feedback = "Кнопки обновились. Используйте актуальные кнопки этого вопроса.";
                else
                {
                    async Task<string> Apply() => await ApplyAsync(token, settings, record, request, draft, updateId, command, text, ct);
                    feedback = request.Item.ProjectTaskId is { } taskId
                        ? await changes.ChangeAsync(taskId, Apply, ct) : await Apply();
                }
            }
        }
        if (callbackId is not null)
        {
            // Telegram expires callback queries quickly. Failure to dismiss its spinner must not replay a submitted answer.
            try { await bot.AnswerCallbackAsync(token, callbackId, feedback, ct); }
            catch (TelegramConnectionException) { }
        }
        else await bot.SendAsync(token, chatId, feedback, ct);
    }

    private async Task<string> ApplyAsync(string token, TelegramSettingsRecord settings, TelegramInteractionRecord record,
        TelegramRequestSnapshot request, TelegramReplyDraft draft, long updateId, string? command, string? text, CancellationToken ct)
    {
        var oldMessage = record.MessageId;
        var previousState = record.StateJson;
        try
        {
            var current = await FindCurrentAsync(request, ct);
            if (current is null) throw new StaleReplyException();
            var nextPrompt = false;
            var changed = false;
            var feedback = "Ответ учтён.";
            if (request.Item.Kind == "Permission")
            {
                if (command is not ("once" or "always" or "reject")) throw new ReplyInputException("Выберите разрешение кнопкой.");
                await inbox.ReplyToPermissionAsync(current, command, ct);
                record.Completed = true;
                feedback = "Ответ на запрос разрешения отправлен.";
            }
            else if (request.Item.Kind == "Question")
            {
                if (command == "reject")
                {
                    await inbox.RejectQuestionAsync(current, ct);
                    record.Completed = true;
                    feedback = "Запрос отклонён.";
                }
                else
                {
                    var question = request.Item.Question!.Questions[draft.Step];
                    if (TryIndex(command, 'p', out var page) && page <= (question.Options.Length - 1) / TelegramReplyView.PageSize)
                    {
                        draft.Page = page;
                        changed = true;
                    }
                    else
                    {
                        string? answer = null;
                        if (TryIndex(command, 'o', out var option) && option < question.Options.Length) answer = question.Options[option].Label;
                        else if (text is not null && question.Custom && !string.IsNullOrWhiteSpace(text)) answer = text;
                        else if (command != "done" || !question.Multiple)
                            throw new ReplyInputException(question.Custom ? "Выберите вариант или ответьте текстом на сообщение вопроса." : "Этот вопрос принимает только варианты с кнопок.");
                        if (question.Multiple && command != "done")
                        {
                            if (draft.Selected.Contains(answer!, StringComparer.Ordinal)) draft.Selected.Remove(answer!);
                            else draft.Selected.Add(answer!);
                            changed = true;
                            feedback = "Выбор обновлён. Когда закончите, нажмите «Готово».";
                        }
                        else
                        {
                            var answers = question.Multiple ? draft.Selected.ToArray() : [answer!];
                            if (answers.Length == 0) throw new ReplyInputException("Выберите хотя бы один ответ перед «Готово».");
                            draft.Answers.Add(answers);
                            SetPromptAnswer(draft, oldMessage, string.Join("; ", answers));
                            draft.Step++;
                            draft.Page = 0;
                            draft.Selected.Clear();
                            if (draft.Step == request.Item.Question.Questions.Length)
                            {
                                await inbox.ReplyToQuestionAsync(current, draft.Answers, ct);
                                record.Completed = true;
                                feedback = "Все ответы отправлены агенту.";
                            }
                            else { nextPrompt = true; feedback = "Ответ сохранён. Отправлен следующий вопрос."; }
                        }
                    }
                }
            }
            else if (request.EffectiveForm is { Actions.Count: > 0 } workflow)
            {
                if (draft.Step < workflow.Fields.Count)
                {
                    var field = workflow.Fields[draft.Step];
                    var value = field.Kind == StageInputKind.Checkbox ? command : text;
                    if (command == "skip" && !field.Required) value = "";
                    if (value is null || value.Length > 8000 || field.Required && (string.IsNullOrWhiteSpace(value) || field.Kind == StageInputKind.Checkbox && value != "true") ||
                        field.Kind == StageInputKind.Checkbox && value is not ("" or "true" or "false"))
                        throw new ReplyInputException("Заполните поле корректно. Обязательный флажок нужно подтвердить кнопкой «Да».");
                    draft.Values[field.Id] = value;
                    SetPromptAnswer(draft, oldMessage, field.Kind == StageInputKind.Checkbox ? value == "true" ? "Да" : "Нет" : value);
                    draft.Step++;
                    nextPrompt = true;
                    feedback = "Поле сохранено. Отправлен следующий шаг.";
                }
                else
                {
                    if (!TryIndex(command, 'a', out var action) || action >= workflow.Actions.Count)
                        throw new ReplyInputException("Выберите действие кнопкой под сообщением. Текст сам по себе не является одобрением.");
                    var result = await processes.ContinueAsync(request.Item.ProjectId!.Value, request.Item.ProjectTaskId!.Value,
                        request.Item.ProcessRunId!.Value, request.ExecutionId!.Value, request.InteractionId!.Value,
                        workflow.Actions[action].Id, draft.Values, request.ArtifactIds, ct);
                    if (result is null) throw new StaleReplyException();
                    record.Completed = true;
                    draft.ActionId = workflow.Actions[action].Id;
                    feedback = "Действие отправлено. Этап продолжит работу.";
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(text)) throw new ReplyInputException("Ответьте текстом на сообщение вопроса.");
                var result = await processes.SubmitUserResponseAsync(request.Item.ProjectId!.Value, request.Item.ProjectTaskId!.Value, text!, ct);
                if (result is null) throw new StaleReplyException();
                record.Completed = true;
                feedback = "Ответ отправлен. Этап продолжит работу.";
            }
            draft.Revision++;
            record.StateJson = TelegramReplyJson.Write(draft);
            record.LastUpdateId = updateId;
            record.NeedsPrompt = nextPrompt;
            record.NeedsKeyboard = changed;
            // Persist effects before Telegram acknowledgements. Retrying an update must never repeat the backend action.
            await db.SaveChangesAsync(ct);
            if (nextPrompt || changed) await RefreshPromptAsync(token, settings, record, request, draft, ct);
            if (record.Completed) await ClearKeyboardAsync(token, record.ChatId, oldMessage, ct);
            return feedback;
        }
        catch (StaleReplyException)
        {
            record.Completed = true;
            record.LastUpdateId = updateId;
            await db.SaveChangesAsync(ct);
            await ClearKeyboardAsync(token, record.ChatId, oldMessage, ct);
            return "Запрос уже обработан или изменился. Используйте новое сообщение бота.";
        }
        catch (ReplyInputException exception) { return "❌ " + exception.Message; }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            record.Completed = true;
            record.LastUpdateId = updateId;
            await db.SaveChangesAsync(ct);
            await ClearKeyboardAsync(token, record.ChatId, oldMessage, ct);
            return "Запрос уже обработан или больше не ожидает ответа.";
        }
        catch (Exception exception) when (exception is HttpRequestException || exception is OperationCanceledException && !ct.IsCancellationRequested)
        {
            record.StateJson = previousState;
            record.LastUpdateId = updateId;
            await db.SaveChangesAsync(ct);
            return "❌ OpenCode недоступен. Ответ не подтверждён; повторите действие после восстановления связи.";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or DbUpdateConcurrencyException or ProcessRunStoppedException)
        {
            // Domain rules remain authoritative (including exact-version approval); don't expose raw implementation errors.
            return "❌ Не удалось принять ответ: данные этапа изменились или не прошли проверку. Обновите запрос в TodoGraph.";
        }
    }

    private async Task<OpenCodeInboxItem?> FindCurrentAsync(TelegramRequestSnapshot request, CancellationToken ct)
    {
        var original = request.Item;
        var current = original.Kind == "ProcessState"
            ? (await inbox.GetPendingAsync(ct)).SingleOrDefault(item => item.Id == original.Id && item.Kind == original.Kind)
            : await inbox.FindPendingRequestAsync(original.Id, original.Kind, ct);
        if (current is null || current.SessionId != original.SessionId || current.ProjectDirectory != original.ProjectDirectory ||
            current.ProcessRunId != original.ProcessRunId || current.ProjectTaskId != original.ProjectTaskId ||
            TelegramReplyJson.Write(current.Question) != TelegramReplyJson.Write(original.Question) ||
            TelegramReplyJson.Write(current.Permission) != TelegramReplyJson.Write(original.Permission)) return null;
        if (original.Kind == "ProcessState")
        {
            var run = await runs.GetForProjectTaskAsync(original.ProjectTaskId!.Value, ct);
            if (run is null || run.Id != original.ProcessRunId || run.Status != ProcessRunStatus.WaitingForUser ||
                run.CurrentStageExecutionId != request.ExecutionId || run.PendingInteractionId != request.InteractionId ||
                !run.LatestMarkdownArtifactIds().ToHashSet().SetEquals(request.ArtifactIds)) return null;
        }
        return current;
    }

    private async Task ClearKeyboardAsync(string token, long chatId, long messageId, CancellationToken ct)
    {
        try { await bot.EditKeyboardAsync(token, chatId, messageId, new([]), ct); }
        catch (TelegramConnectionException) { }
    }

    private async Task RefreshPromptAsync(string token, TelegramSettingsRecord settings, TelegramInteractionRecord record,
        TelegramRequestSnapshot request, TelegramReplyDraft draft, CancellationToken ct)
    {
        var view = TelegramReplyView.Render(record, request, draft, settings.AppUrl);
        var oldMessage = record.MessageId;
        if (record.NeedsPrompt)
        {
            var message = await bot.SendAsync(token, record.ChatId, view.Text, ct, view.Keyboard);
            record.MessageId = message.GetProperty("message_id").GetInt64();
            draft.Prompts.Add(new() { MessageId = record.MessageId, Step = draft.Step, Text = view.Text });
        }
        else
        {
            await bot.EditMessageAsync(token, record.ChatId, record.MessageId, view.Text, view.Keyboard, ct);
            var prompt = draft.Prompts.SingleOrDefault(item => item.MessageId == record.MessageId);
            if (prompt is not null) prompt.Text = view.Text;
        }
        record.NeedsPrompt = false;
        record.NeedsKeyboard = false;
        record.StateJson = TelegramReplyJson.Write(draft);
        await db.SaveChangesAsync(ct);
        if (oldMessage != record.MessageId) await ClearKeyboardAsync(token, record.ChatId, oldMessage, ct);
    }

    private static bool TryIndex(string? value, char prefix, out int index)
    {
        index = -1;
        return value?.Length > 1 && value[0] == prefix && int.TryParse(value.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private static void SetPromptAnswer(TelegramReplyDraft draft, long messageId, string answer)
    {
        var prompt = draft.Prompts.SingleOrDefault(item => item.MessageId == messageId);
        if (prompt is not null) prompt.Answer = string.IsNullOrWhiteSpace(answer) ? "Пропущено" : answer;
    }

    private sealed class StaleReplyException : Exception;
    private sealed class ReplyInputException(string message) : Exception(message);
}
