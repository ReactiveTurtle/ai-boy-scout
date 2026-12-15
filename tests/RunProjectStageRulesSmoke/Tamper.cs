using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

static class Tamper
{
    public static async Task VerifyAsync(IServiceProvider services, Guid projectId, Guid taskId, Guid legacyTaskId)
    {
        RunProjectStageRules snapshot; string json, hash; Guid runId;
        await using (var scope = services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(taskId, default))!;
            snapshot = run.ProjectStageRules!; runId = run.Id; json = RuleReviewJson.Write(snapshot); hash = RuleReviewInputs.Hash(json);
            try { run.PinProjectStageRules(snapshot); throw new Exception("Run accepted replacement selection."); } catch (InvalidOperationException) { }
            try { ((IList<CollectedProjectRule>)snapshot.Rules)[0] = snapshot.Rules[0] with { Instruction = "Forged" }; throw new Exception("Caller mutated rule buffer."); } catch (NotSupportedException) { }
            try { ((IList<RuleCollectionStageBinding>)snapshot.Rules[0].Stages)[0] = new(Guid.NewGuid(), "Forged"); throw new Exception("Caller mutated nested stage buffer."); } catch (NotSupportedException) { }
            var stripped = ProcessRun.Rehydrate(run.Id, run.Snapshot, run.Status, run.CurrentBlockId, run.CurrentStageId,
                run.CurrentUserPrompt, run.PendingUserResponse, run.Error, run.BackwardLinkRepeatCounts, run.TaskLog, run.StageExecutions,
                run.CurrentStageExecutionId, run.CurrentGitLabDiscussionId, run.CurrentGitLabDiscussionThroughSequence, run.Artifacts, run.CurrentArtifactId,
                run.PendingInteractionId, run.LastUserAction);
            try { await runs.SaveAsync(taskId, stripped, default); throw new Exception("Save accepted removed pinned rules."); } catch (InvalidOperationException) { }
        }
        async Task Write(string content, string checksum)
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.RunProjectStageRules.Where(row => row.ProcessRunId == runId).ExecuteUpdateAsync(update => update.SetProperty(row => row.SnapshotJson, content));
            await db.ProcessRuns.Where(row => row.Id == runId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ProjectStageRulesSha256, checksum));
        }
        async Task RejectRead()
        {
            var rejected = false;
            try { await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default); }
            catch (Exception error) when (error is InvalidDataException or ArgumentException) { rejected = true; }
            if (!rejected) throw new Exception("Repository rehydrated corrupted/foreign/missing project rule snapshot.");
        }
        try
        {
            await Write(json.Replace("Project obligation 1", "Forged obligation", StringComparison.Ordinal), hash); await RejectRead();
            foreach (var forged in new[] { snapshot with { RunId = Guid.NewGuid() }, snapshot with { ProjectId = Guid.NewGuid() }, snapshot with { ProcessId = Guid.NewGuid() },
                snapshot with { Rules = snapshot.Rules.Select((rule, index) => index == 0 ? rule with { Stages = [new(Guid.NewGuid(), "Foreign stage")] } : rule).ToArray() } })
            {
                var content = RuleReviewJson.Write(forged); await Write(content, RuleReviewInputs.Hash(content)); await RejectRead();
            }
        }
        finally { await Write(json, hash); }
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.RunProjectStageRules.Where(row => row.ProcessRunId == runId).ExecuteDeleteAsync();
        }
        try { await RejectRead(); }
        finally
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            db.RunProjectStageRules.Add(new RunProjectStageRulesRecord { ProcessRunId = runId, SnapshotJson = json }); await db.SaveChangesAsync();
        }
        await using (var scope = services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var legacy = (await runs.GetForProjectTaskAsync(legacyTaskId, default))!;
            if (legacy.ProjectStageRules is not null) throw new Exception("Legacy fixture is not unknown.");
            legacy.PinProjectStageRules(new(legacy.Id, projectId, legacy.Snapshot.ProcessId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null, [], []));
            try { await runs.SaveAsync(legacyTaskId, legacy, default); throw new Exception("Legacy save acquired a new project set."); } catch (InvalidOperationException) { }
        }
    }
}
