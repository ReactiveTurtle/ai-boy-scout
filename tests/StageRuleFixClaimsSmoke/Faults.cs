using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

static class Faults
{
    public static async Task RunAsync(Claims claims)
    {
        var flow = claims.Flow; var item = await claims.NewAsync(); var request = Claims.Request(item, 0);
        foreach (var trigger in new[] {
            "CREATE TRIGGER fixture_claim_failure BEFORE INSERT ON stage_rule_fix_claims BEGIN SELECT RAISE(ABORT, 'fixture claim failure'); END;",
            "CREATE TRIGGER fixture_claim_failure AFTER INSERT ON stage_rule_fix_claims BEGIN DELETE FROM stage_rule_fix_claims WHERE Id = NEW.Id; END;",
            "CREATE TRIGGER fixture_claim_failure AFTER INSERT ON stage_rule_fix_claims BEGIN UPDATE stage_rule_fix_claim_heads SET LastClaimSha256 = 'corrupt' WHERE SourceAttemptId = NEW.SourceAttemptId AND FindingId = NEW.FindingId; END;" })
        {
            await flow.SqlAsync(trigger);
            try { await StatusAsync(await claims.PostAsync(item, request), HttpStatusCode.Conflict); await claims.EmptyAsync(item); }
            finally { await flow.SqlAsync("DROP TRIGGER fixture_claim_failure;"); }
        }
        var first = await BodyAsync(await claims.PostAsync(item, request));
        await flow.SqlAsync("CREATE TRIGGER fixture_claim_failure BEFORE UPDATE ON stage_rule_fix_claim_heads BEGIN SELECT RAISE(IGNORE); END;");
        try
        {
            await StatusAsync(await claims.PostAsync(item, Claims.Request(item, 1)), HttpStatusCode.Conflict);
            Check((await claims.ReadAsync(item)).Revision == 1, "Ignored head update did not roll back claim.");
        }
        finally { await flow.SqlAsync("DROP TRIGGER fixture_claim_failure;"); }

        var file = Path.Combine(flow.DirectoryPath, "claim-fix.txt"); await File.WriteAllTextAsync(file, "Pinned исправление 😀");
        var withFile = await claims.NewAsync(new StageRuleSelectedFile("claim-fix.txt", RuleReviewInputs.Hash("Pinned исправление 😀")));
        var fileRequest = Claims.Request(withFile, 0) with { Evidence = [new("files/claim-fix.txt", 0, "Pinned исправление 😀".Length)] };
        var fileFirst = await BodyAsync(await claims.PostAsync(withFile, fileRequest));
        var hold = flow.Fixture.Gate.ArmFixClaims(); var racing = claims.PostAsync(withFile, Claims.Request(withFile, 1));
        try { await hold.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); File.Delete(file); }
        finally { hold.Release.TrySetResult(); }
        await StatusAsync(await racing, HttpStatusCode.Conflict);
        Check((await claims.ReadAsync(withFile)).Revision == 1 && await BodyAsync(await claims.PostAsync(withFile, fileRequest)) == fileFirst, "File race committed claim or replay read live file.");
        await StatusAsync(await claims.PostAsync(withFile, Claims.Request(withFile, 1)), HttpStatusCode.Conflict);

        // An old source file can disappear: only the target's live editions matter for a new claim.
        await File.WriteAllTextAsync(file, "Source edition");
        var source = await claims.Reports.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false, new StageRuleSelectedFile("claim-fix.txt", RuleReviewInputs.Hash("Source edition")));
        var finding = source.Receipt.Report!.Findings[0].Id;
        await BodyAsync(await claims.Reports.PostAsync(source, Context.Request(source, 0, finding, "NeedsFix"))); File.Delete(file);
        var historical = new ClaimCase(source, await claims.TargetAsync(source.Target), finding);
        await BodyAsync(await claims.PostAsync(historical, Claims.Request(historical, 0)));

        var pending = await claims.NewAsync();
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.TaskSupplements.Add(new() { ProjectId = flow.ProjectId, TaskId = pending.Source.Target.TaskId,
                RunId = pending.Source.Target.Run.Id, RequestId = Guid.NewGuid(), TurnId = Guid.NewGuid(), Text = "Unprocessed input", CreatedAt = DateTimeOffset.UtcNow, BlocksExecution = true }); await db.SaveChangesAsync();
        }
        await StatusAsync(await claims.PostAsync(pending, Claims.Request(pending, 0)), HttpStatusCode.Conflict); await claims.EmptyAsync(pending);
        Check(await BodyAsync(await claims.PostAsync(item, request)) == first, "Other failures disturbed persisted request.");
    }
}
