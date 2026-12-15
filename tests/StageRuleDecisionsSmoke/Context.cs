using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

sealed record ReportSource(Target Target, StageRuleAttemptRoundView Round, StageRuleReportValidationView Receipt, string ValidationBody, string Raw)
{
    public string Url => Target.Route + "/attempts/" + Round.Id + "/dispatch/" + Receipt.AttemptId + "/decisions";
}
sealed class Context(Flow flow, Probe probe)
{
    public Flow Flow => flow;
    public Probe Probe => probe;
    public async Task<ReportSource> SourceAsync(Target target, RuleCheckOutcome outcome, bool invalid, params StageRuleSelectedFile[] files)
    {
        var body = await flow.CreateAsync(target, await flow.RequestAsync(target, files)); StageRuleAttemptRoundView round;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) round = (await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>().ReadAsync(flow.ProjectId,
            target.TaskId, target.Run.Id, target.Run.CurrentStageExecutionId!.Value, Id(body), default))!;
        var prefix = target.Route + "/attempts/" + round.Id + "/dispatch";
        await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(prefix, new DispatchStageRules(round.InputsSha256), Json)); var id = round.Attempts[0].AttemptId;
        probe.AnswerOverride = assignment => RuleReviewJson.Write(new StageRuleReport(assignment.AttemptId, assignment.CheckId, assignment.RequirementKey, assignment.InputsSha256,
            outcome, "Fixture opinion, not permission", outcome == RuleCheckOutcome.Blocked ? [] : [new("materials/task-stage.json", 0, invalid ? int.MaxValue : 1)],
            outcome == RuleCheckOutcome.Violation ? [new(Guid.NewGuid(), "First finding", new("materials/task-stage.json", 0, 1)), new(Guid.NewGuid(), "Second finding", new("materials/task-stage.json", 1, 1))] : []));
        try { await flow.Fixture.Services.GetRequiredService<StageRuleCheckerRunner>().ProcessAsync(id, default); }
        finally { probe.AnswerOverride = null; }
        var queued = RuleReviewJson.Read<StageRuleDispatchView>(await BodyAsync(await flow.Fixture.Http.GetAsync(prefix))); var raw = queued.Attempts.Single(item => item.AttemptId == id).AnswerText!;
        var validationBody = await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(prefix + "/" + id + "/validation", new ValidateStageRuleReport(RuleReviewInputs.Hash(raw)), Json));
        return new(target, round, RuleReviewJson.Read<StageRuleReportValidationView>(validationBody), validationBody, raw);
    }
    public static DecideStageRuleReport Request(ReportSource source, int revision, Guid? finding, string kind) =>
        new(Guid.NewGuid(), revision, source.Receipt.AnswerSha256, finding, kind, "Explicit operator rationale");
    public Task<HttpResponseMessage> PostAsync(ReportSource source, DecideStageRuleReport request) => flow.Fixture.Http.PostAsJsonAsync(source.Url, request, Json);
    public async Task<StageRuleDecisionsView> ReadAsync(ReportSource source) => RuleReviewJson.Read<StageRuleDecisionsView>(await BodyAsync(await flow.Fixture.Http.GetAsync(source.Url)));
    public async Task EmptyAsync(ReportSource source)
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!await db.StageRuleDecisionHeads.AnyAsync(row => row.AttemptId == source.Receipt.AttemptId) && !await db.StageRuleDecisionEvents.AnyAsync(row => row.AttemptId == source.Receipt.AttemptId), "Failed/read operation left decision state.");
    }
}
