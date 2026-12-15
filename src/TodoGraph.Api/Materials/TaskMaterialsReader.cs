using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Materials;

/// <summary>One read transaction, metadata projections for index, full editions only on explicit content reads.</summary>
public sealed class TaskMaterialsReader(TodoGraphDbContext db, ISessionTransport? transport = null)
{
    public async Task<JsonObject?> ReadArtifactAsync(Guid project, Guid task, Guid artifact, CancellationToken ct)
    {
        var ownsTask = await db.Projects.AnyAsync(p => p.Id == project && p.Tasks.Any(t => t.Id == task), ct);
        if (!ownsTask) return null;
        var value = await db.ProcessArtifacts.AsNoTracking().Where(a => a.Id == artifact &&
                db.ProcessRuns.Any(r => r.Id == a.ProcessRunId && r.ProjectTaskId == task))
            .Select(a => new { a.Id, RunId = a.ProcessRunId, a.StageExecutionId, a.Kind, a.Name, a.ContentType,
                a.DocumentType, a.Role, a.SourceArtifactId, a.SourceSystem, a.SourceId, a.SourceGroupId, a.Status,
                a.CreatedAt, a.CompletedAt, Characters = a.Content.Length, a.Content, a.ReviewDetailsJson }).SingleOrDefaultAsync(ct);
        if (value is null) return null;
        var comments = await db.ArtifactComments.AsNoTracking().Where(c => c.ArtifactId == artifact && c.ProcessRunId == value.RunId).ToArrayAsync(ct);
        return (JsonObject)MaterialsRedaction.Sanitize(new JsonObject { ["artifact"] = MaterialsJson.Node(value), ["comments"] = MaterialsJson.Node(comments) });
    }

    public async Task<TaskMaterialsDocument?> ReadAsync(Guid projectId, Guid taskId, bool content, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var task = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).SelectMany(p => p.Tasks)
            .Where(t => t.Id == taskId).Select(t => new
            {
                t.Id, t.Title, t.TaskNumber, t.ParentBranch, t.WorktreePath, t.WorktreeBranch, t.GitLabMergeRequestUrl,
                t.IsArchived, t.UpdatedAt, Description = content ? t.Description : null,
                InitialDescription = content ? t.InitialDescription : null,
                Images = t.Images.Select(i => new { i.Id, i.FileName, i.ContentType, i.Role, Bytes = i.Content.Length }).ToArray(),
            }).SingleOrDefaultAsync(ct);
        if (task is null) return null;
        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId)
            .Select(p => new { p.Id, p.Name, p.FullPath }).SingleAsync(ct);
        var runs = await db.ProcessRuns.AsNoTracking().Where(r => r.ProjectTaskId == taskId)
            .Select(r => new { r.Id, r.ProcessId, r.ProcessName, r.Status, r.CompletedAt, r.CompletionTimeSource, r.CurrentStageExecutionId }).ToArrayAsync(ct);
        var ids = runs.Select(r => r.Id).ToArray();
        var history = await db.ProcessRunHistory.AsNoTracking().Where(h => h.ProjectTaskId == taskId)
            .OrderBy(h => h.Id).ToArrayAsync(ct);
        var executions = await db.ProcessRunStageExecutions.AsNoTracking().Where(e => ids.Contains(e.ProcessRunId))
            .OrderBy(e => e.Sequence).ToArrayAsync(ct);
        var definitions = await (from s in db.ProcessRunStages.AsNoTracking()
                                 join d in db.ProcessStageSnapshots.AsNoTracking() on s.StageHash equals d.Hash
                                 join b in db.ProcessRunBlocks.AsNoTracking() on new { s.ProcessRunId, s.BlockId } equals new { b.ProcessRunId, b.BlockId }
                                 where ids.Contains(s.ProcessRunId)
                                 orderby b.Position, s.Position
                                 select new { RunId = s.ProcessRunId, s.StageId, d.Hash, d.Title, BlockPosition = b.Position,
                                     s.Position, d.Model, d.Variant, d.Role,
                                     Instructions = content ? d.Instructions : null, BasePrompt = content ? d.BasePrompt : null,
                                      CompletionCriteria = content ? d.CompletionCriteria : null,
                                      RulesJson = content ? d.RulesJson : null,
                                     WorkflowJson = content ? d.WorkflowJson : null, d.BackwardTargetStageId, d.BackwardMaxRepeats }).ToArrayAsync(ct);
        var artifacts = await db.ProcessArtifacts.AsNoTracking().Where(a => ids.Contains(a.ProcessRunId))
            .Select(a => new { a.Id, RunId = a.ProcessRunId, a.StageExecutionId, a.Kind, a.Name, a.ContentType,
                a.DocumentType, a.Role, a.SourceArtifactId, a.SourceSystem, a.SourceId, a.SourceGroupId, a.Status,
                a.CreatedAt, a.CompletedAt, Characters = a.Content.Length, Content = content ? a.Content : null,
                ReviewDetailsJson = content ? a.ReviewDetailsJson : null }).ToArrayAsync(ct);
        var logs = await db.ProcessRunLogEntries.AsNoTracking().Where(e => ids.Contains(e.ProcessRunId))
            .OrderBy(e => e.Sequence).Select(e => new { RunId = e.ProcessRunId, e.Sequence, e.StageExecutionId,
                e.StageId, e.ExecutionNumber, e.Kind, Text = content || e.Kind == ProcessRunLogEntryKind.ProcessRefreshed ? e.Text : null }).ToArrayAsync(ct);
        var comments = await db.ArtifactComments.AsNoTracking().Where(c => ids.Contains(c.ProcessRunId))
            .Select(c => new { RunId = c.ProcessRunId, c.Id, c.ArtifactId, c.CreatedAt, c.StartLine, c.EndLine,
                Text = content ? c.Text : null, QuotedText = content ? c.QuotedText : null }).ToArrayAsync(ct);
        var refreshes = await db.ProcessRefreshOperations.AsNoTracking().Where(r => r.ProjectTaskId == taskId)
            .OrderBy(r => r.Id).Select(r => new { r.Id, r.RunId, r.Status, r.SessionId, r.StartedAt,
                r.MessageId, r.ResumeCount, InputJson = content ? r.InputJson : null }).ToArrayAsync(ct);
        var roots = executions.Where(e => e.OpenCodeSessionId is not null).Select(e => new MaterialSessionLink(
            e.OpenCodeSessionId!, "stage", e.ProcessRunId, e.Id, null)).ToList();
        var toolRuns = await db.ToolWorkRuns.AsNoTracking().Where(item => ids.Contains(item.RunId)).ToArrayAsync(ct);
        var toolTurns = await db.ToolWorkTurns.AsNoTracking().Where(item => ids.Contains(item.RunId)).ToArrayAsync(ct);
        var toolActions = await db.ToolWorkActions.AsNoTracking().Where(item => ids.Contains(item.RunId)).OrderBy(item => item.Sequence)
            .Select(item => new { item.RunId, item.TurnId, item.Sequence, item.RequestId, item.Kind, item.InputSha256, item.CreatedAt,
                ResultJson = content ? item.ResultJson : null }).ToArrayAsync(ct);
        var toolGaps = new List<MaterialGap>();
        var scriptPlans = await db.StageAutomationPlans.AsNoTracking().Where(item => item.ProjectId == projectId && item.TaskId == taskId)
            .Select(item => new { item.ExecutionId, item.RunId, item.ConfigurationRevision, item.Directory, item.Sha256, item.CreatedAt,
                DefinitionJson = content ? item.DefinitionJson : null }).ToArrayAsync(ct);
        var scriptExecutionIds = scriptPlans.Select(item => item.ExecutionId).ToArray();
        var scriptAttempts = await db.StageAutomationAttempts.AsNoTracking().Where(item => scriptExecutionIds.Contains(item.ExecutionId))
            .Select(item => new { item.Id, item.ExecutionId, item.ScriptId, item.Phase, item.State, item.ExitCode, item.StartedAt, item.CompletedAt,
                Error = content ? item.Error : null, Output = content ? item.Output : null }).ToArrayAsync(ct);
        foreach (var turn in toolTurns)
        foreach (var link in new[] { (turn.CoordinatorChatId, "task-coordinator", turn.CoordinatorChatCreationStarted),
                                     (turn.ExecutorChatId, "artifact-executor", turn.ExecutorChatCreationStarted) })
        {
            if (link.Item1 is not { } chatId)
            {
                if (link.Item3) toolGaps.Add(new("tool-work/" + turn.Id, "unknown-chat-creation", "Создание registered чата начато, но его результат не сохранён."));
                continue;
            }
            try
            {
                if (transport is null) throw new InvalidOperationException("Registered session transport unavailable.");
                using var native = await transport.ConnectChatAsync(chatId, ct);
                roots.Add(new(native.NativeSessionId, link.Item2, turn.RunId, turn.ExecutionId, null));
            }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or HttpRequestException or IOException)
            { toolGaps.Add(new("tool-work/chat/" + chatId, "unavailable", "Не удалось разрешить зарегистрированный чат роли; он не считается отсутствующей или изученной работой.")); }
        }
        roots.AddRange(refreshes.Where(r => r.SessionId is not null).Select(r => new MaterialSessionLink(r.SessionId!, "refresh", r.RunId, null, r.Id)));
        foreach (var log in logs.Where(l => l.Kind == ProcessRunLogEntryKind.ProcessRefreshed && l.Text is not null))
        {
            var match = Regex.Match(log.Text!, @"Сессия оценки: (ses[A-Za-z0-9_-]+)\.");
            if (match.Success && !roots.Any(r => r.SessionId == match.Groups[1].Value))
                roots.Add(new(match.Groups[1].Value, "legacy-refresh", log.RunId, null, null));
        }
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { project.FullPath };
        if (task.WorktreePath is { } worktree) directories.Add(worktree);
        // WorkingDirectory is an immutable artifact, not necessarily the old ProjectTask worktree column.
        if (content)
            foreach (var a in artifacts.Where(a => a.Kind == ProcessArtifactKind.WorkingDirectory && a.Content is not null)) directories.Add(a.Content!);
        else
            foreach (var dir in await db.ProcessArtifacts.Where(a => ids.Contains(a.ProcessRunId) && a.Kind == ProcessArtifactKind.WorkingDirectory)
                         .Select(a => a.Content).ToArrayAsync(ct)) directories.Add(dir);
        var current = runs.SingleOrDefault(r => r.Status != ProcessRunStatus.Superseded);
        var data = new JsonObject
        {
            ["schemaVersion"] = 1, ["asOf"] = DateTimeOffset.UtcNow, ["project"] = MaterialsJson.Node(project),
            ["task"] = MaterialsJson.Node(task), ["runs"] = MaterialsJson.Node(runs), ["history"] = MaterialsJson.Node(history),
            ["executions"] = MaterialsJson.Node(executions), ["definitions"] = MaterialsJson.Node(definitions),
            ["artifacts"] = MaterialsJson.Node(artifacts), ["logs"] = MaterialsJson.Node(logs.Select(l => new
                { l.RunId, l.Sequence, l.StageExecutionId, l.StageId, l.ExecutionNumber, l.Kind, Text = content ? l.Text : null })),
            ["comments"] = MaterialsJson.Node(comments), ["refreshes"] = MaterialsJson.Node(refreshes),
            ["stageScripts"] = new JsonObject { ["plans"] = MaterialsJson.Node(scriptPlans), ["attempts"] = MaterialsJson.Node(scriptAttempts) },
            ["toolWork"] = new JsonObject
            {
                ["runs"] = MaterialsJson.Node(toolRuns),
                ["turns"] = MaterialsJson.Node(toolTurns.Select(item => new { item.Id, item.RunId, item.ExecutionId, item.ResumeSequence,
                    item.State, item.CoordinatorChatId, item.ExecutorChatId, item.CoordinatorChatCreationStarted, item.ExecutorChatCreationStarted,
                    AssignmentJson = content ? item.AssignmentJson : null, ExecutorResult = content ? item.ExecutorResult : null,
                    Error = content ? item.Error : null })),
                ["actions"] = MaterialsJson.Node(toolActions), ["sessionGaps"] = MaterialsJson.Node(toolGaps),
            },
            ["watermarks"] = MaterialsJson.Node(new { historySequence = history.LastOrDefault()?.Id,
                logSequences = logs.GroupBy(l => l.RunId).Select(g => new { runId = g.Key, sequence = g.Max(l => l.Sequence) }) }),
        };
        if (content)
        {
            data["inboxReplies"] = await ReadRepliesAsync(roots.Select(r => r.SessionId), ct);
            data["gitLab"] = MaterialsJson.Node(new
            {
                reviews = await db.GitLabMergeRequestReviews.AsNoTracking().Where(r => r.ProjectTaskId == taskId).ToArrayAsync(ct),
                approvals = await db.GitLabApprovals.AsNoTracking().Where(r => r.ProjectTaskId == taskId).ToArrayAsync(ct),
                entries = await db.GitLabReviewThreadEntries.AsNoTracking().Where(r => r.ProjectTaskId == taskId).ToArrayAsync(ct),
            });
        }
        await transaction.CommitAsync(ct);
        return new(projectId, taskId, current?.Id, current?.Status.ToString(), current?.CompletedAt, data, roots, directories.ToArray());
    }

    public async Task<JsonArray> ReadRepliesAsync(IEnumerable<string> sessions, CancellationToken ct)
    {
        var result = new JsonArray();
        foreach (var batch in sessions.Distinct().Chunk(100))
        {
            var parameters = batch.Select((id, i) => new Microsoft.Data.Sqlite.SqliteParameter("@s" + i, id)).ToArray();
            var sql = "SELECT ReplyJson AS Value FROM inbox_replies WHERE json_valid(ReplyJson) AND json_extract(ReplyJson, '$.Request.SessionId') IN (" +
                string.Join(",", parameters.Select(p => p.ParameterName)) + ")";
            foreach (var json in await db.Database.SqlQueryRaw<string>(sql, parameters.Cast<object>().ToArray()).ToArrayAsync(ct))
                result.Add(JsonNode.Parse(json));
        }
        return result;
    }
}
