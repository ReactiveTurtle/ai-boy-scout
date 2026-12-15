using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using static Flow;

static class Integrity
{
    public static async Task RunAsync(Context context, Target target, StageRuleAttemptRoundView round, StageRuleReportValidationView report)
    {
        var flow = context.Flow; var expected = await BodyAsync(await flow.Fixture.Http.GetAsync(Context.Url(target)));
        foreach (var part in new[] { "job-key", "current", "manifest", "receipt", "decision", "raw" })
        {
            await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                switch (part)
                {
                    case "job-key": await db.StageRuleCheckJobs.Where(row => row.Id == round.Attempts[0].CheckId).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequirementKey, "foreign:key")); break;
                    case "current": await db.StageRuleDispatchRounds.Where(row => row.RoundId == round.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsCurrent, false)); break;
                    case "manifest": await db.StageRuleDispatchRounds.Where(row => row.RoundId == round.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ContractVersion, "foreign-contract")); break;
                    case "receipt": await db.StageRuleReportValidations.Where(row => row.AttemptId == report.AttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, "corrupt-report")); break;
                    case "decision": await db.StageRuleDecisionEvents.Where(row => row.AttemptId == report.AttemptId && row.Revision == 1).ExecuteUpdateAsync(update => update.SetProperty(row => row.Reason, "corrupt-reason")); break;
                    case "raw": await db.StageRuleAttemptDispatches.Where(row => row.AttemptId == report.AttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.AnswerText, "corrupt-answer")); break;
                }
            }
            try { await StatusAsync(await flow.Fixture.Http.GetAsync(Context.Url(target)), HttpStatusCode.Conflict); }
            finally
            {
                // Restore only this known fixture value; no parent/child row deletion or identity recreation.
                await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                switch (part)
                {
                    case "job-key": await db.StageRuleCheckJobs.Where(row => row.Id == round.Attempts[0].CheckId).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequirementKey, round.Attempts[0].RequirementKey)); break;
                    case "current": await db.StageRuleDispatchRounds.Where(row => row.RoundId == round.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsCurrent, true)); break;
                    case "manifest": await db.StageRuleDispatchRounds.Where(row => row.RoundId == round.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ContractVersion, StageRuleDispatch.ContractVersion)); break;
                    case "receipt": await db.StageRuleReportValidations.Where(row => row.AttemptId == report.AttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, TodoGraph.Infrastructure.RuleReviews.RuleReviewJson.Write(report.Report))); break;
                    case "decision": await db.StageRuleDecisionEvents.Where(row => row.AttemptId == report.AttemptId && row.Revision == 1).ExecuteUpdateAsync(update => update.SetProperty(row => row.Reason, "Explicit assessment fixture decision")); break;
                    case "raw": await db.StageRuleAttemptDispatches.Where(row => row.AttemptId == report.AttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.AnswerText, context.Probe.Saved[report.AttemptId])); break;
                }
            }
        }
        Check(await BodyAsync(await flow.Fixture.Http.GetAsync(Context.Url(target))) == expected, "Integrity fixture did not preserve stable assessment.");
    }
    public static async Task HistoricalAsync(Context context, Target target, StageRuleReportValidationView oldReport)
    {
        var flow = context.Flow;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleReportValidations.Where(row => row.AttemptId == oldReport.AttemptId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, "corrupt-historical-report"));
        try { await StatusAsync(await flow.Fixture.Http.GetAsync(Context.Url(target)), HttpStatusCode.Conflict); }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleReportValidations.Where(row => row.AttemptId == oldReport.AttemptId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, TodoGraph.Infrastructure.RuleReviews.RuleReviewJson.Write(oldReport.Report)));
        }
    }
}
