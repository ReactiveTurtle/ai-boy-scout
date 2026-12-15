using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

static class Faults
{
    public static async Task RunAsync(DispatchFlow dispatch)
    {
        var flow = dispatch.Flow; var probe = dispatch.Probe; var item = await dispatch.NewAsync();
        foreach (var trigger in new[] {
            "CREATE TRIGGER fixture_recheck_dispatch_failure BEFORE INSERT ON stage_rule_finding_recheck_dispatches BEGIN SELECT RAISE(ABORT, 'fixture dispatch failure'); END;",
            "CREATE TRIGGER fixture_recheck_dispatch_failure AFTER INSERT ON stage_rule_finding_recheck_dispatches BEGIN DELETE FROM stage_rule_finding_recheck_dispatches WHERE RecheckId = NEW.RecheckId; END;",
            "CREATE TRIGGER fixture_recheck_dispatch_failure AFTER INSERT ON stage_rule_finding_recheck_dispatches BEGIN UPDATE stage_rule_finding_recheck_dispatches SET DispatchSha256 = 'corrupt' WHERE RecheckId = NEW.RecheckId; END;" })
        {
            await flow.SqlAsync(trigger);
            try { await StatusAsync(await dispatch.QueueAsync(item), HttpStatusCode.Conflict); await dispatch.AbsentAsync(item); }
            finally { await flow.SqlAsync("DROP TRIGGER fixture_recheck_dispatch_failure;"); }
        }
        var file = Path.Combine(flow.DirectoryPath, "dispatch-fix.txt"); const string text = "Pinned correction 😀"; await File.WriteAllTextAsync(file, text);
        var withFile = await dispatch.NewAsync(new StageRuleSelectedFile("dispatch-fix.txt", RuleReviewInputs.Hash(text)));
        if (flow.IsWorkspace) file = Path.Combine(withFile.Subject.Case.Source.Target.Run.WorkingDirectory!, "dispatch-fix.txt");
        var hold = flow.Fixture.Gate.ArmFindingRecheckDispatch(); var queuing = dispatch.QueueAsync(withFile);
        try { await hold.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); File.Delete(file); } finally { hold.Release.TrySetResult(); }
        await StatusAsync(await queuing, HttpStatusCode.Conflict); await dispatch.AbsentAsync(withFile);
        await File.WriteAllTextAsync(file, text); await BodyAsync(await dispatch.QueueAsync(withFile));
        var answerGate = flow.Fixture.Gate.ArmFindingRecheckAnswer(); var work = dispatch.Runner().ProcessAsync(withFile.Job.RecheckId, default);
        try { await answerGate.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); File.Delete(file); } finally { answerGate.Release.TrySetResult(); }
        await work; var row = await dispatch.EntryAsync(withFile.Job.RecheckId);
        Check(row.Phase == "NeedsReconciliation" && row.AnswerText is null && row.AnswerSha256 is null, "File changed during final SQL write but raw opinion committed.");
        var replay = await BodyAsync(await dispatch.QueueAsync(withFile));
        Check(replay == await BodyAsync(await flow.Fixture.Http.GetAsync(withFile.Url)), "Historical dispatch replay read deleted live file.");
        foreach (var trigger in new[] {
            "CREATE TRIGGER fixture_recheck_answer_failure BEFORE UPDATE OF AnswerText ON stage_rule_finding_recheck_dispatches BEGIN SELECT RAISE(IGNORE); END;",
            "CREATE TRIGGER fixture_recheck_answer_failure AFTER UPDATE OF AnswerText ON stage_rule_finding_recheck_dispatches BEGIN UPDATE stage_rule_finding_recheck_dispatches SET AnswerSha256 = 'corrupt' WHERE RecheckId = NEW.RecheckId; END;" })
        {
            var failure = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(failure)); await flow.SqlAsync(trigger);
            try
            {
                await dispatch.Runner().ProcessAsync(failure.Job.RecheckId, default); var saved = await dispatch.EntryAsync(failure.Job.RecheckId);
                Check(saved.Phase == "NeedsReconciliation" && saved.AnswerText is null && saved.AnswerSha256 is null, "Ignored/tampered final SQL update survived rollback.");
            }
            finally { await flow.SqlAsync("DROP TRIGGER fixture_recheck_answer_failure;"); }
        }
        var freshBeforeModel = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(freshBeforeModel));
        var creates = probe.Creates; var sends = probe.Sends;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.StageRuleFindingRechecks.Where(job => job.Id == freshBeforeModel.Job.RecheckId).ExecuteUpdateAsync(update => update.SetProperty(job => job.InputsSha256, "corrupt"));
        }
        await dispatch.Runner().ProcessAsync(freshBeforeModel.Job.RecheckId, default);
        Check(probe.Creates == creates && probe.Sends == sends && (await dispatch.EntryAsync(freshBeforeModel.Job.RecheckId)).AnswerText is null, "Corrupt prepared job reached external model.");
    }
}
