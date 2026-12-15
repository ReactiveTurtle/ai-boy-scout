using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using static Flow;

static class Integrity
{
    public static async Task RunAsync(Jobs jobs, Subject item, PrepareStageRuleFindingRecheck request)
    {
        var flow = jobs.Flow; var expected = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)); StageRuleFindingRecheckJobRecord original;
        string claimRequest, targetJson, sourceReport;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); original = await db.StageRuleFindingRechecks.AsNoTracking().SingleAsync(row => row.ClaimId == item.Claim.Id);
            claimRequest = (await db.StageRuleFixClaims.AsNoTracking().SingleAsync(row => row.Id == item.Claim.Id)).RequestJson;
            targetJson = (await db.StageRuleAttemptRounds.AsNoTracking().SingleAsync(row => row.Id == item.Claim.TargetRoundId)).InputsJson;
            sourceReport = (await db.StageRuleReportValidations.AsNoTracking().SingleAsync(row => row.AttemptId == item.Case.Source.Receipt.AttemptId)).ReportJson!;
        }
        foreach (var part in new[] { "id", "inputs", "contract", "input-contract", "report-contract", "request", "checksum", "time", "claim", "target", "source" })
        {
            await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                switch (part)
                {
                    case "id": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, Guid.NewGuid())); break;
                    case "inputs": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsSha256, new string('0', 64))); break;
                    case "contract": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ContractVersion, "foreign")); break;
                    case "input-contract": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputContractVersion, "foreign")); break;
                    case "report-contract": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportContractVersion, "foreign")); break;
                    case "request": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, "corrupt")); break;
                    case "checksum": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.JobSha256, "corrupt")); break;
                    case "time": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.CreatedAt, 0)); break;
                    case "claim": await db.StageRuleFixClaims.Where(row => row.Id == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, "corrupt")); break;
                    case "target": await db.StageRuleAttemptRounds.Where(row => row.Id == item.Claim.TargetRoundId).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsJson, "corrupt")); break;
                    case "source": await db.StageRuleReportValidations.Where(row => row.AttemptId == item.Case.Source.Receipt.AttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, "corrupt")); break;
                }
            }
            try
            {
                await StatusAsync(await flow.Fixture.Http.GetAsync(item.Url), HttpStatusCode.Conflict);
                await StatusAsync(await flow.Fixture.Http.GetAsync(item.Url + "/input-state"), HttpStatusCode.Conflict);
                await StatusAsync(await jobs.PostAsync(item, request), HttpStatusCode.Conflict);
                await StatusAsync(await jobs.PostAsync(item, request with { RequestId = Guid.NewGuid() }), HttpStatusCode.Conflict);
            }
            finally
            {
                await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                switch (part)
                {
                    case "id": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, original.Id)); break;
                    case "inputs": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsSha256, original.InputsSha256)); break;
                    case "contract": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ContractVersion, original.ContractVersion)); break;
                    case "input-contract": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputContractVersion, original.InputContractVersion)); break;
                    case "report-contract": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportContractVersion, original.ReportContractVersion)); break;
                    case "request": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, original.RequestJson)); break;
                    case "checksum": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.JobSha256, original.JobSha256)); break;
                    case "time": await db.StageRuleFindingRechecks.Where(row => row.ClaimId == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.CreatedAt, original.CreatedAt)); break;
                    case "claim": await db.StageRuleFixClaims.Where(row => row.Id == item.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, claimRequest)); break;
                    case "target": await db.StageRuleAttemptRounds.Where(row => row.Id == item.Claim.TargetRoundId).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsJson, targetJson)); break;
                    case "source": await db.StageRuleReportValidations.Where(row => row.AttemptId == item.Case.Source.Receipt.AttemptId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ReportJson, sourceReport)); break;
                }
            }
        }
        Check(expected == await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)), "Integrity probes changed durable prepared identity.");
    }
}
