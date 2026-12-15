using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using static Flow;

static class Integrity
{
    public static async Task VerifyAsync(Flow flow, Target target, StageRuleAttemptRoundView round, Probe probe)
    {
        var url = target.Route + "/attempts/" + round.Id + "/dispatch";
        var expected = await BodyAsync(await flow.Fixture.Http.GetAsync(url));
        StageRuleAttemptDispatchRecord row;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>()
            .StageRuleAttemptDispatches.AsNoTracking().SingleAsync(item => item.AttemptId == round.Attempts[0].AttemptId);
        async Task Rejected()
        {
            await StatusAsync(await flow.Fixture.Http.GetAsync(url), HttpStatusCode.Conflict);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(url, new DispatchStageRules(round.InputsSha256), Json), HttpStatusCode.Conflict);
        }
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.Where(item => item.AttemptId == row.AttemptId).ExecuteDeleteAsync();
        try { await Rejected(); }
        finally { await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.StageRuleAttemptDispatches.Add(row); await db.SaveChangesAsync(); }
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.Where(item => item.AttemptId == row.AttemptId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.AnswerText, "tampered answer"));
        try { await Rejected(); }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.Where(item => item.AttemptId == row.AttemptId)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.AnswerText, row.AnswerText));
        }
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleDispatchRounds.Where(item => item.RoundId == round.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.InputsSha256, "foreign-input"));
        try { await Rejected(); }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleDispatchRounds.Where(item => item.RoundId == round.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.InputsSha256, round.InputsSha256));
        }
        foreach (var foreign in new[] { url.Replace(flow.ProjectId.ToString(), Guid.NewGuid().ToString()), url.Replace(target.TaskId.ToString(), Guid.NewGuid().ToString()),
            url.Replace(target.Run.Id.ToString(), Guid.NewGuid().ToString()), url.Replace(target.Run.CurrentStageExecutionId!.Value.ToString(), Guid.NewGuid().ToString()) })
        {
            await StatusAsync(await flow.Fixture.Http.GetAsync(foreign), HttpStatusCode.NotFound);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(foreign, new DispatchStageRules(round.InputsSha256), Json), HttpStatusCode.NotFound);
        }
        Check(expected == await BodyAsync(await flow.Fixture.Http.GetAsync(url)), "Integrity fixture changed saved dispatch.");
        var foreignTarget = await flow.NewAsync(); var foreignRound = await Probe.PrepareAsync(flow, foreignTarget);
        var foreignUrl = foreignTarget.Route + "/attempts/" + foreignRound.Id + "/dispatch";
        await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(foreignUrl, new DispatchStageRules(foreignRound.InputsSha256), Json));
        var foreignId = foreignRound.Attempts[0].AttemptId; probe.ForeignAnswer = foreignId;
        await flow.Fixture.Services.GetRequiredService<StageRuleCheckerRunner>().ProcessAsync(foreignId, default); probe.ForeignAnswer = null;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var foreignEntry = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.AsNoTracking().SingleAsync(item => item.AttemptId == foreignId);
            Check(foreignEntry.Phase != "AnswerSaved" && foreignEntry.AnswerText is null, "Foreign checker answer was saved.");
        }
    }
}
