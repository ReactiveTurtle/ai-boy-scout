using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

static class Integrity
{
    public static async Task VerifyAsync(Flow flow, Target target, StageRuleAttemptRoundView round, Guid attemptId, string saved, ValidateStageRuleReport request)
    {
        var url = target.Route + "/attempts/" + round.Id + "/dispatch/" + attemptId + "/validation";
        StageRuleReportValidationRecord original;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) original = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleReportValidations.AsNoTracking().SingleAsync(row => row.AttemptId == attemptId);
        async Task Conflict()
        {
            await StatusAsync(await flow.Fixture.Http.GetAsync(url), HttpStatusCode.Conflict);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(url, request, Json), HttpStatusCode.Conflict);
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleReportValidations.CountAsync(row => row.AttemptId == attemptId) == 1, "Corrupt receipt replaced.");
        }
        foreach (var field in new[] { "status", "report", "error", "source", "answer", "time", "chat", "checksum" })
        {
            await using (var scope = flow.Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.StageRuleReportValidations.SingleAsync(row => row.AttemptId == attemptId);
                switch (field)
                {
                    case "status": row.StructuralStatus = "Approved"; break;
                    case "report": row.ReportJson = "tampered"; break;
                    case "error": row.ErrorCode = "foreign-error"; break;
                    case "source": row.SourceAnswerSha256 = new string('0', 64); break;
                    case "answer": row.AnswerSha256 = new string('0', 64); break;
                    case "time": row.CreatedAt++; break;
                    case "chat": row.ChatId = Guid.NewGuid(); break;
                    case "checksum": row.ReceiptSha256 = new string('0', 64); break;
                }
                await db.SaveChangesAsync();
            }
            try { await Conflict(); }
            finally
            {
                await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var row = await db.StageRuleReportValidations.SingleAsync(row => row.AttemptId == attemptId); db.Entry(row).CurrentValues.SetValues(original); await db.SaveChangesAsync();
            }
        }
        StageRuleAttemptDispatchRecord source;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) source = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.AsNoTracking().SingleAsync(row => row.AttemptId == attemptId);
        var changed = source.AnswerText!.Replace("UNVALIDATED fixture opinion", "Different saved opinion", StringComparison.Ordinal);
        var sourceHash = RuleReviewInputs.Hash(RuleReviewJson.Write(new { source.AttemptId, source.RoundId, source.ChatId, inputHash = round.InputsSha256, answer = changed }));
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.Where(row => row.AttemptId == attemptId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.AnswerText, changed).SetProperty(row => row.AnswerSha256, sourceHash));
        try { await Conflict(); }
        finally
        {
            await using var scope = flow.Fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.Where(row => row.AttemptId == attemptId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.AnswerText, source.AnswerText).SetProperty(row => row.AnswerSha256, source.AnswerSha256));
        }
        foreach (var foreign in new[] { url.Replace(flow.ProjectId.ToString(), Guid.NewGuid().ToString()), url.Replace(target.TaskId.ToString(), Guid.NewGuid().ToString()),
            url.Replace(target.Run.Id.ToString(), Guid.NewGuid().ToString()), url.Replace(target.Run.CurrentStageExecutionId!.Value.ToString(), Guid.NewGuid().ToString()),
            url.Replace(round.Id.ToString(), Guid.NewGuid().ToString()), url.Replace(attemptId.ToString(), round.Attempts[1].AttemptId.ToString()) })
        {
            // The sibling is a real attempt, but has no answer yet: 409, not another attempt's receipt.
            var expected = foreign.EndsWith(round.Attempts[1].AttemptId + "/validation", StringComparison.Ordinal) ? HttpStatusCode.Conflict : HttpStatusCode.NotFound;
            await StatusAsync(await flow.Fixture.Http.GetAsync(foreign), expected);
            await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(foreign, request, Json), expected);
        }
        Check(await BodyAsync(await flow.Fixture.Http.GetAsync(url)) == saved, "Integrity fixture changed immutable validation.");
    }
}
