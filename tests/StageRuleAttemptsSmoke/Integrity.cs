using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using static Flow;

static class Integrity
{
    public static async Task RunAsync(Flow flow, Target target, Guid roundId, string saved, CreateStageRuleAttempts request)
    {
        StageRuleAttemptRoundRecord round; StageRuleCheckAttemptRecord[] attempts;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); round = await db.StageRuleAttemptRounds.AsNoTracking().SingleAsync(row => row.Id == roundId);
            attempts = await db.StageRuleCheckAttempts.AsNoTracking().Where(row => row.RoundId == roundId).ToArrayAsync();
        }
        async Task CorruptRead()
        {
            await StatusAsync(await flow.Fixture.Http.GetAsync(target.Route + "/attempts/" + roundId), HttpStatusCode.Conflict);
            await StatusAsync(await flow.PostAsync(target, request), HttpStatusCode.Conflict);
            await using var scope = flow.Fixture.Services.CreateAsyncScope();
            Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptRounds.AnyAsync(row => row.Id == roundId && row.RequestId == request.RequestId), "Replay replaced corrupted identity.");
        }
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckAttempts.Where(row => row.Id == attempts[0].Id).ExecuteDeleteAsync();
        try
        {
            await CorruptRead(); await using var scope = flow.Fixture.Services.CreateAsyncScope();
            Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckAttempts.CountAsync(row => row.RoundId == roundId) == attempts.Length - 1, "Missing attempt was regenerated.");
        }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            db.StageRuleCheckAttempts.Add(new() { Id = attempts[0].Id, RoundId = roundId, CheckId = attempts[0].CheckId }); await db.SaveChangesAsync();
        }
        var replaced = Guid.NewGuid();
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckAttempts.Where(row => row.Id == attempts[0].Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, replaced));
        try { await CorruptRead(); }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckAttempts.Where(row => row.Id == replaced).ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, attempts[0].Id));
        }
        foreach (var part in new[] { "inputs", "input-hash", "request", "checksum", "time" })
        {
            await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var rows = db.StageRuleAttemptRounds.Where(row => row.Id == roundId);
                switch (part)
                {
                    case "inputs": await rows.ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsJson, "{}")); break;
                    case "input-hash": await rows.ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsSha256, new string('0', 64))); break;
                    case "request": await rows.ExecuteUpdateAsync(update => update.SetProperty(row => row.RequestJson, "{}")); break;
                    case "checksum": await rows.ExecuteUpdateAsync(update => update.SetProperty(row => row.RoundSha256, new string('0', 64))); break;
                    case "time": await rows.ExecuteUpdateAsync(update => update.SetProperty(row => row.CreatedAt, round.CreatedAt + 1)); break;
                }
            }
            try { await CorruptRead(); }
            finally
            {
                await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                await db.StageRuleAttemptRounds.Where(row => row.Id == roundId).ExecuteUpdateAsync(update => update.SetProperty(row => row.InputsJson, round.InputsJson)
                    .SetProperty(row => row.InputsSha256, round.InputsSha256).SetProperty(row => row.RequestJson, round.RequestJson)
                    .SetProperty(row => row.RoundSha256, round.RoundSha256).SetProperty(row => row.CreatedAt, round.CreatedAt));
            }
        }
        var foreign = await flow.NewAsync(); Guid foreignCheck;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var foreignBatch = await db.StageRuleCheckBatches.SingleAsync(row => row.ExecutionId == foreign.Run.CurrentStageExecutionId);
            foreignCheck = (await db.StageRuleCheckJobs.FirstAsync(row => row.BatchId == foreignBatch.Id)).Id;
        }
        foreach (var extra in new[] { true, false })
        {
            var extraId = Guid.NewGuid();
            await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                if (extra) { db.StageRuleCheckAttempts.Add(new() { Id = extraId, RoundId = roundId, CheckId = foreignCheck }); await db.SaveChangesAsync(); }
                else await db.StageRuleCheckAttempts.Where(row => row.Id == attempts[0].Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.CheckId, foreignCheck));
            }
            try { await CorruptRead(); }
            finally
            {
                await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                if (extra) await db.StageRuleCheckAttempts.Where(row => row.Id == extraId).ExecuteDeleteAsync();
                else await db.StageRuleCheckAttempts.Where(row => row.Id == attempts[0].Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.CheckId, attempts[0].CheckId));
            }
        }
        await StatusAsync(await flow.Fixture.Http.GetAsync(foreign.Route + "/attempts/" + roundId), HttpStatusCode.NotFound);
        await StatusAsync(await flow.PostAsync(foreign, (await flow.RequestAsync(foreign)) with { RequestId = request.RequestId }), HttpStatusCode.Conflict);
        foreach (var wrong in new[] { target.Route.Replace(flow.ProjectId.ToString(), Guid.NewGuid().ToString()), target.Route.Replace(target.TaskId.ToString(), Guid.NewGuid().ToString()),
            target.Route.Replace(target.Run.Id.ToString(), Guid.NewGuid().ToString()), target.Route.Replace(target.Run.CurrentStageExecutionId!.Value.ToString(), Guid.NewGuid().ToString()) })
        {
            await StatusAsync(await flow.Fixture.Http.GetAsync(wrong + "/input-state"), HttpStatusCode.NotFound);
            await StatusAsync(await flow.Fixture.Http.GetAsync(wrong + "/attempts/" + roundId), HttpStatusCode.NotFound);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(wrong + "/attempts", request, Json), HttpStatusCode.NotFound);
        }
        // Verify DB constraints separately from the service exact-coverage guard.
        foreach (var mode in new[] { "duplicate-pair", "foreign-key", "duplicate-request" })
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            if (mode == "duplicate-request") db.StageRuleAttemptRounds.Add(new() { Id = Guid.NewGuid(), BatchId = round.BatchId, RequestId = round.RequestId });
            else db.StageRuleCheckAttempts.Add(new() { Id = Guid.NewGuid(), RoundId = roundId, CheckId = mode == "foreign-key" ? Guid.NewGuid() : attempts[0].CheckId });
            var rejected = false;
            try { await db.SaveChangesAsync(); } catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 }) { rejected = true; }
            Check(rejected, "Missing DB constraint: " + mode);
        }
        Check(await BodyAsync(await flow.Fixture.Http.GetAsync(target.Route + "/attempts/" + roundId)) == saved, "Integrity fixture did not restore immutable bytes.");
    }
}
