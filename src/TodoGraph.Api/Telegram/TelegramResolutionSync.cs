using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Inbox;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Telegram;

public sealed class TelegramResolutionSync(TodoGraphDbContext db, TelegramBotClient bot,
    IInboxReplyRepository replies, IProcessRunRepository runs, OpenCodeInboxState nativeState)
{
    public async Task SynchronizeAsync(string token, TelegramSettingsRecord settings,
        IReadOnlyList<OpenCodeInboxItem> pending, CancellationToken ct)
    {
        var records = await db.TelegramInteractions.Where(record => record.BotUsername == settings.BotUsername &&
            record.ChatId == settings.ChatId && (!record.Completed || !record.ResolutionSynced)).ToArrayAsync(ct);
        foreach (var record in records)
        {
            var request = TelegramReplyJson.Read<TelegramRequestSnapshot>(record.RequestJson);
            var draft = TelegramReplyJson.Read<TelegramReplyDraft>(record.StateJson);
            EnsurePromptHistory(record, request, draft, settings.AppUrl);
            if (draft.ResolutionStatus is null)
                await ResolveAsync(record, request, draft, pending, ct);
            if (draft.ResolutionStatus is not null)
            {
                record.Completed = true;
                record.NeedsPrompt = false;
                record.NeedsKeyboard = false;
            }
            // A business reply is durable before any edit; failed edits can never cause its resubmission.
            record.StateJson = TelegramReplyJson.Write(draft);
            await db.SaveChangesAsync(ct);
            foreach (var prompt in draft.Prompts)
            {
                if (prompt.Uneditable) continue;
                if (draft.ResolutionStatus is null && prompt.Answer is null)
                {
                    // Upgrade already sent pending prompts in place as well as newly created ones.
                    if (prompt.MessageId != record.MessageId || prompt.Text.StartsWith(TelegramReplyView.PendingTitle + "\n\n", StringComparison.Ordinal)) continue;
                    var view = TelegramReplyView.Render(record, request, draft, settings.AppUrl);
                    try { await bot.EditMessageAsync(token, record.ChatId, prompt.MessageId, view.Text, view.Keyboard, ct); }
                    catch (TelegramConnectionException exception) when (exception.MessageUnavailable) { prompt.Uneditable = true; }
                    prompt.Text = view.Text;
                    record.StateJson = TelegramReplyJson.Write(draft);
                    await db.SaveChangesAsync(ct);
                    continue;
                }
                var text = TelegramReplyView.Resolution(request, draft, prompt);
                if (prompt.SyncedText == text) continue;
                try { await bot.EditMessageAsync(token, record.ChatId, prompt.MessageId, text, new([]), ct); }
                catch (TelegramConnectionException exception) when (exception.MessageUnavailable) { prompt.Uneditable = true; }
                prompt.SyncedText = text;
                record.StateJson = TelegramReplyJson.Write(draft);
                await db.SaveChangesAsync(ct);
            }
            record.ResolutionSynced = record.Completed;
            record.StateJson = TelegramReplyJson.Write(draft);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task ResolveAsync(TelegramInteractionRecord record, TelegramRequestSnapshot request, TelegramReplyDraft draft,
        IReadOnlyList<OpenCodeInboxItem> pending, CancellationToken ct)
    {
        var item = request.Item;
        if (item.Kind != "ProcessState")
        {
            var reply = await replies.FindAsync(OpenCodeInboxIdentity.For(item), ct);
            if (reply is not null)
            {
                draft.ResolutionStatus = reply.Rejected ? "Rejected" : "Resolved";
                draft.ResolutionText = reply.Text;
                draft.Answers = reply.Answers.Select(answer => answer.ToArray()).ToList();
                return;
            }
            if (record.Completed && item.Kind == "Question" && draft.Answers.Count == item.Question!.Questions.Length)
            {
                draft.ResolutionStatus = "Resolved";
                draft.ResolutionText = string.Join("\n", draft.Answers.Select(answer => string.Join("; ", answer)));
                return;
            }
            // A disconnected native snapshot does not prove that a request was answered or closed.
            if (!record.Completed && (!item.IsDurable && !nativeState.TryGetConnectedSnapshot(out _) || pending.Any(current =>
                OpenCodeInboxIdentity.For(current) == OpenCodeInboxIdentity.For(item)))) return;
        }
        else if (item.ProjectTaskId is { } taskId && item.ProcessRunId is { } runId)
        {
            var run = await runs.GetForProjectTaskAsync(taskId, ct);
            if (run?.Id != runId) run = (await runs.ListSupersededAsync(taskId, ct)).SingleOrDefault(previous => previous.Id == runId);
            var parts = item.Id.Split('_');
            if (run is not null && parts.Length == 5 && int.TryParse(parts[3], out var sequence))
            {
                var response = run.TaskLog.OrderBy(entry => entry.Sequence).FirstOrDefault(entry => entry.Sequence > sequence &&
                    entry.StageExecutionId == request.ExecutionId && entry.Kind is ProcessRunLogEntryKind.UserComment or ProcessRunLogEntryKind.UserPromptReformulationRequested);
                if (response is not null)
                {
                    if (response.Kind == ProcessRunLogEntryKind.UserPromptReformulationRequested)
                    {
                        draft.ResolutionStatus = "Reformulated";
                        draft.ResolutionText = "Пользователь нажал «Запрос непонятен». Агенту запрошено уточнение вопроса.";
                        return;
                    }
                    var action = ReadAction(response.Text);
                    if (action is not null && !action.ArtifactIds.ToHashSet().SetEquals(request.ArtifactIds))
                    {
                        draft.ResolutionStatus = "Outdated";
                        draft.ResolutionText = "Действие было отправлено для другой версии документов.";
                        return;
                    }
                    draft.ResolutionStatus = "Resolved";
                    draft.ResolutionText = response.Text;
                    if (action is not null && request.EffectiveForm is { } workflow)
                    {
                        draft.ActionId = action.ActionId;
                        draft.Values = action.Values.ToDictionary(pair => pair.Key, pair => pair.Value);
                        draft.ResolutionText = "Действие: " + (workflow.Actions.SingleOrDefault(value => value.Id == action.ActionId)?.Label ?? action.ActionId) +
                            "\n" + string.Join("\n", workflow.Fields.Select(field => $"{field.Label}: {action.Values.GetValueOrDefault(field.Id)}"));
                    }
                    return;
                }
                if (!record.Completed && pending.Any(current => current.Id == item.Id) && run.PendingInteractionId == request.InteractionId &&
                    run.LatestMarkdownArtifactIds().ToHashSet().SetEquals(request.ArtifactIds)) return;
            }
        }
        draft.ResolutionStatus = "Outdated";
        draft.ResolutionText = "Запрос больше не ожидает ответа. Подтверждённый текст ответа в TodoGraph отсутствует.";
    }

    private static SubmittedStageAction? ReadAction(string text)
    {
        if (!text.StartsWith("Действие пользователя: ", StringComparison.Ordinal)) return null;
        var newline = text.IndexOf('\n');
        try { return newline < 0 ? null : TelegramReplyJson.Read<SubmittedStageAction>(text[(newline + 1)..]); }
        catch (JsonException) { return null; }
    }

    private static void EnsurePromptHistory(TelegramInteractionRecord record, TelegramRequestSnapshot request, TelegramReplyDraft draft, string? appUrl)
    {
        if (draft.Prompts.Count > 0) return;
        var step = request.Item.Kind == "Question" ? Math.Min(draft.Step, request.Item.Question!.Questions.Length - 1) : draft.Step;
        var legacy = new TelegramReplyDraft { Step = Math.Max(0, step), Revision = draft.Revision, Values = draft.Values, Selected = draft.Selected };
        var view = TelegramReplyView.Render(record, request, legacy, appUrl);
        // Older stored records predate the explicit pending heading; force one in-place upgrade for an open legacy prompt.
        draft.Prompts.Add(new() { MessageId = record.MessageId, Step = legacy.Step, Text = view.Text[(TelegramReplyView.PendingTitle.Length + 2)..] });
    }
}
