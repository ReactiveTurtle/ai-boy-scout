using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

sealed record Subject(ClaimCase Case, StageRuleFixClaimView Claim, string InputsSha256)
{
    public string Url => Case.Url + "/" + Claim.Id + "/recheck";
}
sealed class Jobs(Flow flow, Probe probe)
{
    public Flow Flow => flow;
    public Probe Probe => probe;
    public Claims Claims { get; } = new(flow, probe);
    public async Task<Subject> NewAsync(params StageRuleSelectedFile[] files)
    {
        var item = await Claims.NewAsync(files); var claim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await Claims.PostAsync(item, global::Claims.Request(item, 0))));
        return await AttachAsync(item, claim);
    }
    public async Task<Subject> AttachAsync(ClaimCase item, StageRuleFixClaimView claim)
    {
        var input = RuleReviewJson.Read<StageRuleFindingRecheckInputState>(await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url + "/" + claim.Id + "/recheck/input-state")));
        Check(input.ClaimId == claim.Id && input.ClaimRevision == claim.Revision, "HTTP selection changed claim identity/revision.");
        return new(item, claim, input.InputsSha256);
    }
    public static PrepareStageRuleFindingRecheck Request(Subject item) => new(Guid.NewGuid(), item.Claim.Revision, item.InputsSha256);
    public Task<HttpResponseMessage> PostAsync(Subject item, PrepareStageRuleFindingRecheck request) => flow.Fixture.Http.PostAsJsonAsync(item.Url, request, Json);
    public async Task<StageRuleFindingRecheckJobView> ReadAsync(Subject item) => RuleReviewJson.Read<StageRuleFindingRecheckJobView>(await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)));
    public async Task<StageRuleFindingRecheckAssignment?> AssignmentAsync(Subject item)
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckJobs>()
            .ReadAssignmentAsync(flow.ProjectId, item.Case.Source.Target.TaskId, item.Case.Source.Target.Run.Id, item.Case.Source.Target.Run.CurrentStageExecutionId!.Value,
                item.Case.Source.Round.Id, item.Case.Source.Receipt.AttemptId, item.Case.FindingId, item.Claim.Id, default);
    }
    public async Task AbsentAsync(Subject item, Guid request)
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!await db.StageRuleFindingRechecks.AnyAsync(row => row.ClaimId == item.Claim.Id || row.RequestId == request), "Failed/read operation persisted prepared identity/request.");
    }
    public async Task<string> ClaimsStateAsync()
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        return RuleReviewInputs.Hash(RuleReviewJson.Write(new { heads = await db.StageRuleFixClaimHeads.AsNoTracking().OrderBy(row => row.SourceAttemptId).ThenBy(row => row.FindingId).ToArrayAsync(),
            claims = await db.StageRuleFixClaims.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync() }));
    }
}
