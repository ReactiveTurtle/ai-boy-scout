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

namespace TodoGraph.Api.Vk;

/// <summary>VK holds transport drafts; Inbox and Process handlers remain authoritative.</summary>
public sealed class VkInboxReplies(TodoGraphDbContext db, VkBotClient bot, OpenCodeInboxCoordinator inbox,
    IProcessRunRepository runs, ProcessRunHandler processes, ProcessRunCancellation changes)
{
    public static bool CanReply(OpenCodeInboxItem item) => item.Kind == "Permission" || item.Kind == "Question" && item.Question?.Questions.Length > 0 ||
        item.Kind == "ProcessState" && item.ProcessStatus == "WaitingForUser";

    public async Task<bool> NotifyAsync(string token, VkSettingsRecord settings, OpenCodeInboxItem item, string deliveryId, CancellationToken ct)
    {
        var run = item.Kind == "ProcessState" && item.ProjectTaskId is { } taskId ? await runs.GetForProjectTaskAsync(taskId, ct) : null;
        if (item.Kind == "ProcessState" && (run is null || run.Id != item.ProcessRunId || run.Status != ProcessRunStatus.WaitingForUser)) return false;
        var artifacts = run?.LatestMarkdownArtifactIds().ToArray() ?? [];
        var snapshot = new VkRequestSnapshot(item, run?.CurrentStageExecutionId, run?.PendingInteractionId, artifacts,
            artifacts.Select(id => $"{run!.Artifacts.Single(artifact => artifact.Id == id).Name} ({id})").ToArray(), null) { Form = run?.CurrentInboxForm };
        var identity = VkReplyJson.Write(new { deliveryId, item.Permission, item.Question, snapshot.ExecutionId, snapshot.InteractionId, snapshot.ArtifactIds });
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32].ToLowerInvariant();
        if (await db.VkInteractions.AnyAsync(record => record.Id == id, ct)) return false;
        var draft = new VkReplyDraft();
        var record = new VkInteractionRecord { Id = id, ConnectionId = settings.ConnectionId, PeerId = settings.PeerId!.Value,
            RequestJson = VkReplyJson.Write(snapshot), StateJson = VkReplyJson.Write(draft) };
        var view = VkReplyView.Render(record, snapshot, draft, settings.AppUrl);
        record.MessageId = await bot.SendAsync(token, record.PeerId, view.Text, view.Keyboard, id + ":0", ct);
        draft.Prompts.Add(new() { MessageId = record.MessageId, Step = draft.Step, Text = view.Text });
        record.StateJson = VkReplyJson.Write(draft);
        db.VkInteractions.Add(record);
        return true;
    }

    public async Task ResumePromptsAsync(string token, VkSettingsRecord settings, CancellationToken ct)
    {
        var pending = await db.VkInteractions.Where(record => !record.Completed && record.ConnectionId == settings.ConnectionId &&
            record.PeerId == settings.PeerId && (record.NeedsPrompt || record.NeedsEdit)).ToArrayAsync(ct);
        foreach (var record in pending)
            await RefreshPromptAsync(token, settings, record, VkReplyJson.Read<VkRequestSnapshot>(record.RequestJson), VkReplyJson.Read<VkReplyDraft>(record.StateJson), ct);
    }

    public async Task HandleAsync(string token, VkSettingsRecord settings, JsonElement message, CancellationToken ct)
    {
        if (settings.PeerId is not { } peer || message.GetProperty("peer_id").GetInt64() != peer ||
            message.GetProperty("from_id").GetInt64() != peer || message.TryGetProperty("out", out var outgoing) && outgoing.GetInt32() != 0) return;
        var updateId = message.GetProperty("conversation_message_id").GetInt64();
        var text = message.TryGetProperty("text", out var content) ? content.GetString()?.Trim() : null;
        var isReply = message.TryGetProperty("reply_message", out var replied) && replied.ValueKind == JsonValueKind.Object;
        if (!isReply && text?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() == "/start") return;
        VkInteractionRecord? record = null;
        string? command = null;
        int? revision = null;
        if (message.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.String)
        {
            try
            {
                using var json = JsonDocument.Parse(payload.GetString()!);
                if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("command", out var value) || value.ValueKind != JsonValueKind.String) return;
                var parts = value.GetString()?.Split(':');
                if (parts is not ["r", var id, var version, var action] || id.Length != 32 ||
                    !int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) return;
                record = await db.VkInteractions.SingleOrDefaultAsync(item => item.Id == id, ct);
                command = action;
                revision = parsed;
                text = null; // A button label is never a custom answer or approval.
            }
            catch (JsonException) { return; }
        }
        else if (isReply && replied.TryGetProperty("conversation_message_id", out var cmid))
        {
            var messageId = cmid.GetInt64();
            record = await db.VkInteractions.SingleOrDefaultAsync(item => item.ConnectionId == settings.ConnectionId &&
                item.PeerId == peer && item.MessageId == messageId, ct);
        }
        var feedback = "Ответьте на актуальное сообщение бота функцией «Ответить» или используйте его кнопки.";
        if (record is not null && record.ConnectionId == settings.ConnectionId && record.PeerId == peer)
        {
            if (record.LastMessageId >= updateId) return;
            if (record.Completed) feedback = "Этот запрос уже обработан или больше не ожидает ответа.";
            else
            {
                var request = VkReplyJson.Read<VkRequestSnapshot>(record.RequestJson);
                var draft = VkReplyJson.Read<VkReplyDraft>(record.StateJson);
                if (revision is not null && revision != draft.Revision) feedback = "Кнопки обновились. Используйте актуальные кнопки этого вопроса.";
                else
                {
                    async Task<string> Apply() => await ApplyAsync(token, settings, record, request, draft, updateId, command, text, ct);
                    feedback = request.Item.ProjectTaskId is { } taskId ? await changes.ChangeAsync(taskId, Apply, ct) : await Apply();
                }
            }
        }
        await bot.SendAsync(token, peer, feedback, new([]), $"{settings.ConnectionId}:feedback:{updateId}", ct);
    }

    private async Task<string> ApplyAsync(string token, VkSettingsRecord settings, VkInteractionRecord record,
        VkRequestSnapshot request, VkReplyDraft draft, long updateId, string? command, string? text, CancellationToken ct)
    {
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
                    if (TryIndex(command, 'p', out var page) && page <= (question.Options.Length - 1) / VkReplyView.PageSize)
                    { draft.Page = page; changed = true; }
                    else
                    {
                        string? answer = null;
                        if (TryIndex(command, 'o', out var option) && option < question.Options.Length) answer = question.Options[option].Label;
                        else if (text is not null && question.Custom && !string.IsNullOrWhiteSpace(text)) answer = text;
                        else if (command != "done" || !question.Multiple) throw new ReplyInputException(question.Custom ? "Выберите вариант или ответьте текстом на сообщение вопроса." : "Этот вопрос принимает только варианты с кнопок.");
                        if (question.Multiple && command != "done")
                        {
                            if (draft.Selected.Contains(answer!, StringComparer.Ordinal)) draft.Selected.Remove(answer!); else draft.Selected.Add(answer!);
                            changed = true;
                            feedback = "Выбор обновлён. Когда закончите, нажмите «Готово».";
                        }
                        else
                        {
                            var answers = question.Multiple ? draft.Selected.ToArray() : [answer!];
                            if (answers.Length == 0) throw new ReplyInputException("Выберите хотя бы один ответ перед «Готово».");
                            draft.Answers.Add(answers);
                            SetPromptAnswer(draft, record.MessageId, string.Join("; ", answers));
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
                        throw new ReplyInputException("Заполните поле корректно. Обязательный флажок подтвердите кнопкой «Да».");
                    draft.Values[field.Id] = value;
                    SetPromptAnswer(draft, record.MessageId, field.Kind == StageInputKind.Checkbox ? value == "true" ? "Да" : "Нет" : value);
                    draft.Step++;
                    draft.Page = 0;
                    nextPrompt = true;
                    feedback = "Поле сохранено. Отправлен следующий шаг.";
                }
                else if (TryIndex(command, 'p', out var page) && page <= (workflow.Actions.Count - 1) / VkReplyView.PageSize)
                { draft.Page = page; changed = true; }
                else
                {
                    if (!TryIndex(command, 'a', out var action) || action >= workflow.Actions.Count) throw new ReplyInputException("Выберите действие кнопкой. Текст сам по себе не является одобрением.");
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
                var result = await processes.SubmitUserResponseAsync(request.Item.ProjectId!.Value, request.Item.ProjectTaskId!.Value, text, ct);
                if (result is null) throw new StaleReplyException();
                record.Completed = true;
                feedback = "Ответ отправлен. Этап продолжит работу.";
            }
            draft.Revision++;
            record.StateJson = VkReplyJson.Write(draft);
            record.LastMessageId = updateId;
            record.NeedsPrompt = nextPrompt;
            record.NeedsEdit = changed;
            await db.SaveChangesAsync(ct);
            if (nextPrompt || changed) await RefreshPromptAsync(token, settings, record, request, draft, ct);
            return feedback;
        }
        catch (StaleReplyException)
        {
            record.Completed = true;
            record.LastMessageId = updateId;
            await db.SaveChangesAsync(ct);
            return "Запрос уже обработан или изменился. Используйте новое сообщение бота.";
        }
        catch (ReplyInputException exception) { return "❌ " + exception.Message; }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            record.Completed = true;
            record.LastMessageId = updateId;
            await db.SaveChangesAsync(ct);
            return "Запрос уже обработан или больше не ожидает ответа.";
        }
        catch (Exception exception) when (exception is HttpRequestException || exception is OperationCanceledException && !ct.IsCancellationRequested)
        {
            record.StateJson = previousState;
            record.LastMessageId = updateId;
            await db.SaveChangesAsync(ct);
            return "❌ OpenCode недоступен. Ответ не подтверждён; повторите действие после восстановления связи.";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or DbUpdateConcurrencyException or ProcessRunStoppedException)
        { return "❌ Не удалось принять ответ: данные этапа изменились или не прошли проверку. Обновите запрос в TodoGraph."; }
    }

    private async Task<OpenCodeInboxItem?> FindCurrentAsync(VkRequestSnapshot request, CancellationToken ct)
    {
        var original = request.Item;
        var current = original.Kind == "ProcessState" ? (await inbox.GetPendingAsync(ct)).SingleOrDefault(item => item.Id == original.Id && item.Kind == original.Kind)
            : await inbox.FindPendingRequestAsync(original.Id, original.Kind, ct);
        if (current is null || current.SessionId != original.SessionId || current.ProjectDirectory != original.ProjectDirectory ||
            current.ProcessRunId != original.ProcessRunId || current.ProjectTaskId != original.ProjectTaskId ||
            VkReplyJson.Write(current.Question) != VkReplyJson.Write(original.Question) || VkReplyJson.Write(current.Permission) != VkReplyJson.Write(original.Permission)) return null;
        if (original.Kind == "ProcessState")
        {
            var run = await runs.GetForProjectTaskAsync(original.ProjectTaskId!.Value, ct);
            if (run is null || run.Id != original.ProcessRunId || run.Status != ProcessRunStatus.WaitingForUser ||
                run.CurrentStageExecutionId != request.ExecutionId || run.PendingInteractionId != request.InteractionId ||
                !run.LatestMarkdownArtifactIds().ToHashSet().SetEquals(request.ArtifactIds)) return null;
        }
        return current;
    }

    private async Task RefreshPromptAsync(string token, VkSettingsRecord settings, VkInteractionRecord record, VkRequestSnapshot request, VkReplyDraft draft, CancellationToken ct)
    {
        var view = VkReplyView.Render(record, request, draft, settings.AppUrl);
        if (record.NeedsPrompt)
        {
            record.MessageId = await bot.SendAsync(token, record.PeerId, view.Text, view.Keyboard, $"{record.Id}:{draft.Step}", ct);
            draft.Prompts.Add(new() { MessageId = record.MessageId, Step = draft.Step, Text = view.Text });
        }
        else
        {
            var prompt = draft.Prompts.SingleOrDefault(item => item.MessageId == record.MessageId);
            try
            {
                await bot.EditAsync(token, record.PeerId, record.MessageId, view.Text, view.Keyboard, ct);
                if (prompt is not null) prompt.Text = view.Text;
            }
            catch (VkConnectionException exception) when (exception.MessageUnavailable)
            {
                // VK cannot edit old messages. Keep the draft and move its active reply target.
                record.MessageId = await bot.SendAsync(token, record.PeerId, view.Text, view.Keyboard, $"{record.Id}:{draft.Step}:replacement:{draft.Revision}", ct);
                if (prompt is not null) prompt.Replaced = true;
                draft.Prompts.Add(new() { MessageId = record.MessageId, Step = draft.Step, Text = view.Text });
            }
        }
        record.NeedsPrompt = false;
        record.NeedsEdit = false;
        record.StateJson = VkReplyJson.Write(draft);
        await db.SaveChangesAsync(ct);
    }

    private static bool TryIndex(string? value, char prefix, out int index)
    {
        index = -1;
        return value?.Length > 1 && value[0] == prefix && int.TryParse(value.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private static void SetPromptAnswer(VkReplyDraft draft, long messageId, string answer)
    {
        var prompt = draft.Prompts.SingleOrDefault(item => item.MessageId == messageId);
        if (prompt is not null) prompt.Answer = string.IsNullOrWhiteSpace(answer) ? "Пропущено" : answer;
    }

    private sealed class StaleReplyException : Exception;
    private sealed class ReplyInputException(string message) : Exception(message);
}
