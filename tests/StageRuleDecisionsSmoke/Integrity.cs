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
    public static async Task RunAsync(Context context, ReportSource source, DecideStageRuleReport originalRequest)
    {
        var flow = context.Flow; var id = source.Receipt.AttemptId; var expected = await BodyAsync(await flow.Fixture.Http.GetAsync(source.Url));
        StageRuleDecisionHeadRecord head; StageRuleDecisionEventRecord[] rows;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); head = await db.StageRuleDecisionHeads.AsNoTracking().SingleAsync(row => row.AttemptId == id);
            rows = await db.StageRuleDecisionEvents.AsNoTracking().Where(row => row.AttemptId == id).OrderBy(row => row.Revision).ToArrayAsync();
        }
        async Task Conflict()
        {
            await StatusAsync(await flow.Fixture.Http.GetAsync(source.Url), HttpStatusCode.Conflict);
            await StatusAsync(await context.PostAsync(source, originalRequest), HttpStatusCode.Conflict);
            await StatusAsync(await context.PostAsync(source, Context.Request(source, head.Revision, source.Receipt.Report!.Findings[0].Id, "RiskAccepted")), HttpStatusCode.Conflict);
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleDecisionEvents.CountAsync(row => row.AttemptId == id) <= rows.Length, "Corruption was repaired by new events.");
        }
        var missing = rows[1];
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleDecisionEvents.Where(row => row.Id == missing.Id).ExecuteDeleteAsync();
        try { await Conflict(); }
        finally { await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.StageRuleDecisionEvents.Add(missing); await db.SaveChangesAsync(); }
        foreach (var part in new[] { "head-revision", "head-hash", "reason", "kind", "source", "chain", "event-hash", "request", "revision" })
        {
            await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var currentHead = await db.StageRuleDecisionHeads.SingleAsync(row => row.AttemptId == id);
                var currentEvent = await db.StageRuleDecisionEvents.SingleAsync(row => row.Id == rows[0].Id);
                switch (part)
                {
                    case "head-revision": currentHead.Revision++; break;
                    case "head-hash": currentHead.LastEventSha256 = "corrupt"; break;
                    case "reason": currentEvent.Reason = "tampered reason"; break;
                    case "kind": currentEvent.Kind = "NeedsFix"; break;
                    case "source": currentEvent.ValidationSha256 = "foreign-receipt"; break;
                    case "chain": currentEvent.PreviousEventSha256 = "foreign-event"; break;
                    case "event-hash": currentEvent.EventSha256 = "corrupt"; break;
                    case "request": currentEvent.RequestJson = "corrupt-request"; break;
                    case "revision": currentEvent.Revision = 99; break;
                }
                await db.SaveChangesAsync();
            }
            try { await Conflict(); }
            finally
            {
                await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var currentHead = await db.StageRuleDecisionHeads.SingleAsync(row => row.AttemptId == id); db.Entry(currentHead).CurrentValues.SetValues(head);
                var currentEvent = await db.StageRuleDecisionEvents.SingleAsync(row => row.Id == rows[0].Id); db.Entry(currentEvent).CurrentValues.SetValues(rows[0]); await db.SaveChangesAsync();
            }
        }
        foreach (var foreign in new[] { source.Url.Replace(flow.ProjectId.ToString(), Guid.NewGuid().ToString()), source.Url.Replace(source.Target.TaskId.ToString(), Guid.NewGuid().ToString()),
            source.Url.Replace(source.Target.Run.Id.ToString(), Guid.NewGuid().ToString()), source.Url.Replace(source.Target.Run.CurrentStageExecutionId!.Value.ToString(), Guid.NewGuid().ToString()),
            source.Url.Replace(source.Round.Id.ToString(), Guid.NewGuid().ToString()), source.Url.Replace(id.ToString(), Guid.NewGuid().ToString()) })
        {
            await StatusAsync(await flow.Fixture.Http.GetAsync(foreign), HttpStatusCode.NotFound);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(foreign, originalRequest, Json), HttpStatusCode.NotFound);
        }
        Check(await BodyAsync(await flow.Fixture.Http.GetAsync(source.Url)) == expected, "Integrity fixture did not restore exact decision history.");
    }
}
