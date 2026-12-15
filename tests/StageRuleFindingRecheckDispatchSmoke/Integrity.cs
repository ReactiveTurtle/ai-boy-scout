using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Infrastructure.Persistence;
using static Flow;

static class Integrity
{
    public static async Task RunAsync(DispatchFlow dispatch, DispatchCase item)
    {
        var flow = dispatch.Flow; var original = await dispatch.EntryAsync(item.Job.RecheckId); var expected = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url));
        foreach (var part in new[] { "inputs", "contract", "checksum", "epoch", "phase", "answer", "chat" })
        {
            await dispatch.MutateAsync(item.Job.RecheckId, row =>
            {
                switch (part)
                {
                    case "inputs": row.InputsSha256 = "foreign"; break;
                    case "contract": row.ContractVersion = "foreign"; break;
                    case "checksum": row.DispatchSha256 = "foreign"; break;
                    case "epoch": row.Epoch = -1; break;
                    case "phase": row.Phase = "Ready"; break;
                    case "answer": row.AnswerText = "corrupt"; break;
                    case "chat": row.ChatId = Guid.NewGuid(); break;
                }
            });
            try
            {
                await StatusAsync(await flow.Fixture.Http.GetAsync(item.Url), HttpStatusCode.Conflict);
                await StatusAsync(await dispatch.QueueAsync(item), HttpStatusCode.Conflict);
            }
            finally
            {
                await dispatch.MutateAsync(item.Job.RecheckId, row =>
                {
                    row.InputsSha256 = original.InputsSha256; row.ContractVersion = original.ContractVersion; row.DispatchSha256 = original.DispatchSha256;
                    row.Epoch = original.Epoch; row.Phase = original.Phase; row.AnswerText = original.AnswerText; row.ChatId = original.ChatId;
                });
            }
        }
        string sourceJson;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) sourceJson = (await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFixClaims.AsNoTracking().SingleAsync(row => row.Id == item.Subject.Claim.Id)).RequestJson;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFixClaims.Where(row => row.Id == item.Subject.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, "corrupt"));
        try { await StatusAsync(await flow.Fixture.Http.GetAsync(item.Url), HttpStatusCode.Conflict); await StatusAsync(await dispatch.QueueAsync(item), HttpStatusCode.Conflict); }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFixClaims.Where(row => row.Id == item.Subject.Claim.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, sourceJson));
        }
        foreach (var id in new[] { flow.ProjectId, item.Subject.Case.Source.Target.TaskId, item.Subject.Case.Source.Target.Run.Id, item.Subject.Case.Source.Target.Run.CurrentStageExecutionId!.Value,
            item.Subject.Case.Source.Round.Id, item.Subject.Case.Source.Receipt.AttemptId, item.Subject.Claim.Id })
        {
            var route = item.Url.Replace(id.ToString(), Guid.NewGuid().ToString()); await StatusAsync(await flow.Fixture.Http.GetAsync(route), HttpStatusCode.NotFound);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(route, DispatchFlow.Request(item), Json), HttpStatusCode.NotFound);
        }
        Check(expected == await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)), "Integrity probes changed immutable raw opinion.");
    }
}
