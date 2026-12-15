using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using static Flow;

static class Integrity
{
    public static async Task RunAsync(Claims claims, ClaimCase item)
    {
        var flow = claims.Flow; var expected = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url));
        StageRuleFixClaimRecord original; string targetJson; string sourceReport;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            original = await db.StageRuleFixClaims.AsNoTracking().SingleAsync(row => row.SourceAttemptId == item.Source.Receipt.AttemptId && row.Revision == 1);
            targetJson = (await db.StageRuleAttemptRounds.AsNoTracking().SingleAsync(row => row.Id == item.Target.Id)).InputsJson;
            sourceReport = (await db.StageRuleReportValidations.AsNoTracking().SingleAsync(row => row.AttemptId == item.Source.Receipt.AttemptId)).ReportJson!;
        }
        foreach (var part in new[] { "request", "hash", "decision-binding", "receipt-binding", "target", "head", "missing-tail", "source-receipt", "source-decision", "target-inputs" })
        {
            await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                switch (part)
                {
                    case "request": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, "corrupt")); break;
                    case "hash": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.PreviousClaimSha256, "corrupt")); break;
                    case "decision-binding": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.SourceDecisionEventSha256, "corrupt")); break;
                    case "receipt-binding": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.SourceValidationSha256, "corrupt")); break;
                    case "target": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.TargetRoundId, item.Source.Round.Id)); break;
                    case "head": await db.StageRuleFixClaimHeads.Where(row => row.SourceAttemptId == original.SourceAttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.Revision, 1)); break;
                    case "missing-tail": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteDeleteAsync(); break;
                    case "source-receipt": await db.StageRuleReportValidations.Where(row => row.AttemptId == original.SourceAttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, "corrupt")); break;
                    case "source-decision": await db.StageRuleDecisionEvents.Where(row => row.AttemptId == original.SourceAttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.Reason, "corrupt")); break;
                    case "target-inputs": await db.StageRuleAttemptRounds.Where(row => row.Id == item.Target.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsJson, "corrupt")); break;
                }
            }
            try
            {
                await StatusAsync(await flow.Fixture.Http.GetAsync(item.Url), HttpStatusCode.Conflict);
                await StatusAsync(await claims.PostAsync(item, Claims.Request(item, 2)), HttpStatusCode.Conflict);
            }
            finally
            {
                await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                switch (part)
                {
                    case "request": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, original.RequestJson)); break;
                    case "hash": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.PreviousClaimSha256, original.PreviousClaimSha256)); break;
                    case "decision-binding": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.SourceDecisionEventSha256, original.SourceDecisionEventSha256)); break;
                    case "receipt-binding": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.SourceValidationSha256, original.SourceValidationSha256)); break;
                    case "target": await db.StageRuleFixClaims.Where(row => row.Id == original.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.TargetRoundId, original.TargetRoundId)); break;
                    case "head": await db.StageRuleFixClaimHeads.Where(row => row.SourceAttemptId == original.SourceAttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.Revision, 2)); break;
                    case "missing-tail": db.StageRuleFixClaims.Add(original); await db.SaveChangesAsync(); break;
                    case "source-receipt": await db.StageRuleReportValidations.Where(row => row.AttemptId == original.SourceAttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, sourceReport)); break;
                    case "source-decision": await db.StageRuleDecisionEvents.Where(row => row.AttemptId == original.SourceAttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.Reason, "Explicit operator rationale")); break;
                    case "target-inputs": await db.StageRuleAttemptRounds.Where(row => row.Id == item.Target.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsJson, targetJson)); break;
                }
            }
        }
        Check(expected == await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)), "Integrity probes changed stable claim history.");
    }
}
