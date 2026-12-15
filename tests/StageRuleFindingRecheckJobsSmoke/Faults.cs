using System.Net;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

static class Faults
{
    public static async Task RunAsync(Jobs jobs)
    {
        var flow = jobs.Flow; var item = await jobs.NewAsync(); var request = Jobs.Request(item);
        foreach (var trigger in new[] {
            "CREATE TRIGGER fixture_recheck_failure BEFORE INSERT ON stage_rule_finding_rechecks BEGIN SELECT RAISE(ABORT, 'fixture prepared recheck failure'); END;",
            "CREATE TRIGGER fixture_recheck_failure AFTER INSERT ON stage_rule_finding_rechecks BEGIN DELETE FROM stage_rule_finding_rechecks WHERE Id = NEW.Id; END;",
            "CREATE TRIGGER fixture_recheck_failure AFTER INSERT ON stage_rule_finding_rechecks BEGIN UPDATE stage_rule_finding_rechecks SET JobSha256 = 'corrupt' WHERE Id = NEW.Id; END;" })
        {
            await flow.SqlAsync(trigger);
            try { await StatusAsync(await jobs.PostAsync(item, request), HttpStatusCode.Conflict); await jobs.AbsentAsync(item, request.RequestId); }
            finally { await flow.SqlAsync("DROP TRIGGER fixture_recheck_failure;"); }
        }
        await BodyAsync(await jobs.PostAsync(item, request));
        var file = Path.Combine(flow.DirectoryPath, "prepared-fix.txt"); const string text = "Свежие исправления 😀"; await File.WriteAllTextAsync(file, text);
        var selected = new StageRuleSelectedFile("prepared-fix.txt", RuleReviewInputs.Hash(text)); var racingItem = await jobs.NewAsync(selected); var racingRequest = Jobs.Request(racingItem);
        var hold = flow.Fixture.Gate.ArmFindingRechecks(); var racing = jobs.PostAsync(racingItem, racingRequest);
        try { await hold.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); File.Delete(file); } finally { hold.Release.TrySetResult(); }
        await StatusAsync(await racing, HttpStatusCode.Conflict); await jobs.AbsentAsync(racingItem, racingRequest.RequestId);
        await File.WriteAllTextAsync(file, text); var first = await BodyAsync(await jobs.PostAsync(racingItem, racingRequest)); File.Delete(file);
        Check(first == await BodyAsync(await jobs.PostAsync(racingItem, racingRequest)) && (await jobs.ReadAsync(racingItem)).RequestId == racingRequest.RequestId &&
            (await jobs.AssignmentAsync(racingItem))!.Inputs.TargetInputs.Files.Single().Content == text, "Historical prepared read/replay required live target file.");
        Check((await jobs.AttachAsync(racingItem.Case, racingItem.Claim)).InputsSha256 == racingItem.InputsSha256, "Historical HTTP selection required deleted live target file.");
        // The historical source's own selected file may be removed before preparation of a fresh target.
        await File.WriteAllTextAsync(file, "Original source");
        var source = await jobs.Claims.Reports.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false, new StageRuleSelectedFile("prepared-fix.txt", RuleReviewInputs.Hash("Original source")));
        var finding = source.Receipt.Report!.Findings[0].Id;
        await BodyAsync(await jobs.Claims.Reports.PostAsync(source, Context.Request(source, 0, finding, "NeedsFix"))); File.Delete(file);
        var historical = new ClaimCase(source, await jobs.Claims.TargetAsync(source.Target), finding);
        var claim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await jobs.Claims.PostAsync(historical, Claims.Request(historical, 0))));
        var historicalItem = await jobs.AttachAsync(historical, claim); await BodyAsync(await jobs.PostAsync(historicalItem, Jobs.Request(historicalItem)));
    }
}
