using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class Integrity
{
    public static async Task VerifyAsync(IServiceProvider services, HttpClient http, string route, string hash, string expected)
    {
        StageRuleCheckBatchRecord batch; StageRuleCheckJobRecord[] jobs;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); batch = await db.StageRuleCheckBatches.AsNoTracking().SingleAsync();
            jobs = await db.StageRuleCheckJobs.AsNoTracking().Where(job => job.BatchId == batch.Id).ToArrayAsync();
        }
        async Task CorruptRead()
        {
            using var get = await http.GetAsync(route); using var replay = await http.PostAsJsonAsync(route, new CreateStageRuleChecksRequest(hash));
            if (get.StatusCode != HttpStatusCode.Conflict || replay.StatusCode != HttpStatusCode.Conflict) throw new Exception("Corrupt assignments were returned/repaired silently.");
            await using var scope = services.CreateAsyncScope();
            if ((await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckBatches.AsNoTracking().SingleAsync()).Id != batch.Id)
                throw new Exception("Read/replay replaced corrupted batch identity.");
        }
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == jobs[0].Id).ExecuteDeleteAsync();
        try
        {
            await CorruptRead();
            await using var scope = services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.CountAsync() != jobs.Length - 1) throw new Exception("Missing assignment was regenerated.");
        }
        finally
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            db.StageRuleCheckJobs.Add(new() { Id = jobs[0].Id, BatchId = batch.Id, RequirementKey = jobs[0].RequirementKey }); await db.SaveChangesAsync();
        }
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == jobs[0].Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.RequirementKey, "foreign:A"));
        try { await CorruptRead(); }
        finally
        {
            await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == jobs[0].Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.RequirementKey, jobs[0].RequirementKey));
        }
        var extraId = Guid.NewGuid();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.StageRuleCheckJobs.Add(new() { Id = extraId, BatchId = batch.Id, RequirementKey = "extra:A" }); await db.SaveChangesAsync();
        }
        try { await CorruptRead(); }
        finally { await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == extraId).ExecuteDeleteAsync(); }
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == jobs[0].Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, Guid.Empty));
        try { await CorruptRead(); }
        finally
        {
            await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == Guid.Empty)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, jobs[0].Id));
        }
        foreach (var changeContract in new[] { false, true })
        {
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                if (changeContract) await db.StageRuleCheckBatches.Where(row => row.Id == batch.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ContractVersion, "foreign-contract"));
                else await db.StageRuleCheckBatches.Where(row => row.Id == batch.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.PlanHash, "foreign-plan"));
            }
            try { await CorruptRead(); }
            finally
            {
                await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                await db.StageRuleCheckBatches.Where(row => row.Id == batch.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.PlanHash, batch.PlanHash).SetProperty(row => row.ContractVersion, batch.ContractVersion));
            }
        }
        var substituted = Guid.NewGuid();
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == jobs[0].Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, substituted));
        try { await CorruptRead(); }
        finally
        {
            await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckJobs.Where(row => row.Id == substituted)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, jobs[0].Id));
        }
        foreach (var duplicateId in new[] { false, true })
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            db.StageRuleCheckJobs.Add(new() { Id = duplicateId ? jobs[0].Id : Guid.NewGuid(), BatchId = batch.Id, RequirementKey = duplicateId ? "other-key" : jobs[0].RequirementKey });
            var rejected = false;
            try { await db.SaveChangesAsync(); } catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 }) { rejected = true; }
            if (!rejected) throw new Exception("Database accepted duplicate key/check identity.");
        }
        if (await http.GetStringAsync(route) != expected) throw new Exception("Integrity fixture did not restore the original immutable assignment IDs.");
    }
}
