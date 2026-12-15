using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Inbox;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Vk;

public sealed class VkResolutionSync(TodoGraphDbContext db, VkBotClient bot, IInboxReplyRepository replies,
    IProcessRunRepository runs, OpenCodeInboxState nativeState)
{
    public async Task SynchronizeAsync(string token, VkSettingsRecord settings, IReadOnlyList<OpenCodeInboxItem> pending, CancellationToken ct)
    {
        var records = await db.VkInteractions.Where(record => record.ConnectionId == settings.ConnectionId &&
            record.PeerId == settings.PeerId && (!record.Completed || !record.ResolutionSynced)).ToArrayAsync(ct);
        foreach (var record in records)
        {
            var request = VkReplyJson.Read<VkRequestSnapshot>(record.RequestJson);
            var draft = VkReplyJson.Read<VkReplyDraft>(record.StateJson);
            if (draft.ResolutionStatus is null) await ResolveAsync(record, request, draft, pending, ct);
            if (draft.ResolutionStatus is not null)
            {
                record.Completed = true;
                record.NeedsPrompt = false;
                record.NeedsEdit = false;
            }
            record.StateJson = VkReplyJson.Write(draft);
            await db.SaveChangesAsync(ct);
            foreach (var prompt in draft.Prompts)
            {
                if (prompt.Replaced || draft.ResolutionStatus is null && prompt.Answer is null) continue;
                var text = VkReplyView.Resolution(request, draft, prompt);
                if (prompt.SyncedText == text) continue;
                if (!prompt.Uneditable)
                {
                    try { await bot.EditAsync(token, record.PeerId, prompt.MessageId, text, new([]), ct); }
                    catch (VkConnectionException exception) when (exception.MessageUnavailable) { prompt.Uneditable = true; }
                }
                if (prompt.Uneditable)
                {
                    var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
                    await bot.SendAsync(token, record.PeerId, text, new([]), $"{record.Id}:resolution:{prompt.MessageId}:{digest}", ct);
                }
                prompt.SyncedText = text;
                record.StateJson = VkReplyJson.Write(draft);
                await db.SaveChangesAsync(ct);
            }
            record.ResolutionSynced = record.Completed;
            record.StateJson = VkReplyJson.Write(draft);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task ResolveAsync(VkInteractionRecord record, VkRequestSnapshot request, VkReplyDraft draft,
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
            if (!record.Completed && (!item.IsDurable && !nativeState.TryGetConnectedSnapshot(out _) || pending.Any(current => OpenCodeInboxIdentity.For(current) == OpenCodeInboxIdentity.For(item)))) return;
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
                    { draft.ResolutionStatus = "Outdated"; draft.ResolutionText = "Действие было отправлено для другой версии документов."; return; }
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
        try { return newline < 0 ? null : VkReplyJson.Read<SubmittedStageAction>(text[(newline + 1)..]); }
        catch (JsonException) { return null; }
    }
}
