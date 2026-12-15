using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

sealed record ClaimCase(ReportSource Source, StageRuleAttemptRoundView Target, Guid FindingId)
{
    public string Url => Source.Target.Route + "/attempts/" + Source.Round.Id + "/dispatch/" + Source.Receipt.AttemptId + "/findings/" + FindingId + "/fix-claims";
}
sealed class Claims(Flow flow, Probe probe)
{
    public Flow Flow => flow;
    public Probe Probe => probe;
    public Context Reports { get; } = new(flow, probe);
    public async Task<ClaimCase> NewAsync(params StageRuleSelectedFile[] targetFiles)
    {
        var source = await Reports.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false);
        var finding = source.Receipt.Report!.Findings[0].Id;
        await BodyAsync(await Reports.PostAsync(source, Context.Request(source, 0, finding, "NeedsFix")));
        await flow.SeedArtifactAsync(source.Target);
        return new(source, await TargetAsync(source.Target, targetFiles), finding);
    }
    public async Task<StageRuleAttemptRoundView> TargetAsync(Target target, params StageRuleSelectedFile[] files)
    {
        if (flow.IsWorkspace)
            foreach (var file in files)
            {
                var source = Path.Combine(flow.DirectoryPath, file.Path);
                var destination = Path.Combine(target.Run.WorkingDirectory!, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(source, destination, true);
            }
        var body = await flow.CreateAsync(target, await flow.RequestAsync(target, files)); StageRuleAttemptRoundView round;
        await using (var scope = flow.Fixture.Services.CreateAsyncScope()) round = (await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>()
            .ReadAsync(flow.ProjectId, target.TaskId, target.Run.Id, target.Run.CurrentStageExecutionId!.Value, Id(body), default))!;
        await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(target.Route + "/attempts/" + round.Id + "/dispatch", new DispatchStageRules(round.InputsSha256), Json));
        return round;
    }
    public static RecordStageRuleFixClaim Request(ClaimCase item, int revision) => new(Guid.NewGuid(), revision, 1, item.Source.Receipt.AnswerSha256,
        item.Target.Id, item.Target.InputsSha256, "Уточнён документ исправления; это заявление, не подтверждение результата.", [new("materials/task-stage.json", 0, 1)]);
    public Task<HttpResponseMessage> PostAsync(ClaimCase item, RecordStageRuleFixClaim request) => flow.Fixture.Http.PostAsJsonAsync(item.Url, request, Json);
    public async Task<StageRuleFixClaimsView> ReadAsync(ClaimCase item) => RuleReviewJson.Read<StageRuleFixClaimsView>(await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)));
    public async Task EmptyAsync(ClaimCase item)
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!await db.StageRuleFixClaimHeads.AnyAsync(row => row.SourceAttemptId == item.Source.Receipt.AttemptId && row.FindingId == item.FindingId) &&
            !await db.StageRuleFixClaims.AnyAsync(row => row.SourceAttemptId == item.Source.Receipt.AttemptId && row.FindingId == item.FindingId), "Failed/read claim operation wrote state.");
    }
    public async Task<string> OtherStateAsync()
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        return RuleReviewInputs.Hash(RuleReviewJson.Write(new
        {
            runs = await db.ProcessRuns.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
            tasks = await db.Projects.SelectMany(project => project.Tasks).OrderBy(task => task.Id).Select(task => new { task.Id, task.Title, task.Description, task.IsArchived, task.UpdatedAt }).ToArrayAsync(),
            workspaces = await db.RepositoryWorkspaces.AsNoTracking().OrderBy(workspace => workspace.Id).Select(workspace => new { workspace.Id, workspace.ProjectId, workspace.Description, workspace.RefinedDescription, workspace.IsArchived, workspace.Revision }).ToArrayAsync(),
            logs = await db.ProcessRunLogEntries.AsNoTracking().OrderBy(row => row.ProcessRunId).ThenBy(row => row.Sequence).ToArrayAsync(),
            batches = await db.StageRuleCheckBatches.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(), jobs = await db.StageRuleCheckJobs.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
            rounds = await db.StageRuleAttemptRounds.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(), attempts = await db.StageRuleCheckAttempts.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
            manifests = await db.StageRuleDispatchRounds.AsNoTracking().OrderBy(row => row.RoundId).ToArrayAsync(), dispatch = await db.StageRuleAttemptDispatches.AsNoTracking().OrderBy(row => row.AttemptId).ToArrayAsync(),
            receipts = await db.StageRuleReportValidations.AsNoTracking().OrderBy(row => row.AttemptId).ToArrayAsync(),
            heads = await db.StageRuleDecisionHeads.AsNoTracking().OrderBy(row => row.AttemptId).ToArrayAsync(), events = await db.StageRuleDecisionEvents.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
        }));
    }
}
