using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

sealed class Context(Flow flow, Probe probe)
{
    public Flow Flow => flow;
    public Probe Probe => probe;
    public static string Url(Target target) => target.Route + "/assessment";
    public async Task<Target> AttachAsync(Guid taskId, ProcessRunDto run)
    {
        var route = $"/api/projects/{flow.ProjectId}/tasks/{taskId}/process-runs/{run.Id}/stage-executions/{run.CurrentStageExecutionId}/rule-checks";
        var plan = await flow.Fixture.Http.GetFromJsonAsync<JsonElement>(route.Replace("/rule-checks", "/rule-plan", StringComparison.Ordinal));
        return new(taskId, run, route, plan.GetProperty("hash").GetString()!);
    }
    public async Task<Target> StartWithoutChecksAsync(Guid processId)
    {
        Guid taskId; await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(flow.ProjectId, default))!;
            taskId = project.CreateTask("Unenrolled assessment fixture " + Guid.NewGuid().ToString("N"), []).Id; await projects.SaveChangesAsync(default);
        }
        using var response = await flow.Fixture.Http.PostAsJsonAsync(flow.RunUrl(taskId), new StartProcessRunRequest(processId), Json); response.EnsureSuccessStatusCode();
        return await AttachAsync(taskId, (await response.Content.ReadFromJsonAsync<ProcessRunDto>(Json))!);
    }
    public async Task<StageRuleAssessmentView> ReadAsync(Target target)
    {
        var text = await BodyAsync(await flow.Fixture.Http.GetAsync(Url(target)));
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var view = await scope.ServiceProvider.GetRequiredService<StageRuleAssessmentService>()
            .ReadAsync(flow.ProjectId, target.TaskId, target.Run.Id, target.Run.CurrentStageExecutionId!.Value, default);
        Check(view is not null && JsonNode.DeepEquals(JsonNode.Parse(text), JsonNode.Parse(RuleReviewJson.Write(view))), "HTTP assessment differs from production read projection.");
        using var json = JsonDocument.Parse(text);
        foreach (var forbidden in new[] { "allowed", "ready", "passed", "verified", "gatePassed" }) Check(!json.RootElement.TryGetProperty(forbidden, out _), "Assessment implied a transition permission.");
        Check(view!.Limitations.Contains("NotATransitionGate") && view.Checks.Select(item => item.RequirementKey).SequenceEqual(view.Plan.Requirements.Select(item => item.Key)), "Assessment omitted/reordered expected requirements.");
        return view;
    }
    public async Task EnsureChecksAsync(Target target) => await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(target.Route, new CreateStageRuleChecksRequest(target.Hash), Json));
    public async Task<StageRuleAttemptRoundView> PrepareAsync(Target target, params StageRuleSelectedFile[] files)
    {
        var body = await flow.CreateAsync(target, await flow.RequestAsync(target, files)); await using var scope = flow.Fixture.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>().ReadAsync(flow.ProjectId, target.TaskId, target.Run.Id,
            target.Run.CurrentStageExecutionId!.Value, Id(body), default))!;
    }
    public async Task QueueAsync(Target target, StageRuleAttemptRoundView round) => await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(target.Route + "/attempts/" + round.Id + "/dispatch", new DispatchStageRules(round.InputsSha256), Json));
    public async Task<StageRuleReportValidationView?> AnswerAsync(Target target, StageRuleAttemptRoundView round, string key, RuleCheckOutcome outcome, bool validate)
    {
        var id = round.Attempts.Single(item => item.RequirementKey == key).AttemptId;
        probe.AnswerOverride = assignment => RuleReviewJson.Write(new StageRuleReport(assignment.AttemptId, assignment.CheckId, assignment.RequirementKey, assignment.InputsSha256,
            outcome, "Assessment fixture opinion", outcome == RuleCheckOutcome.Blocked ? [] : [new("materials/task-stage.json", 0, 1)],
            outcome == RuleCheckOutcome.Violation ? [new(Guid.NewGuid(), "First finding", new("materials/task-stage.json", 0, 1)), new(Guid.NewGuid(), "Second finding", new("materials/task-stage.json", 1, 1))] : []));
        try { await flow.Fixture.Services.GetRequiredService<StageRuleCheckerRunner>().ProcessAsync(id, default); }
        finally { probe.AnswerOverride = null; }
        if (!validate) return null;
        return await ValidateAsync(target, round, id);
    }
    public async Task<StageRuleReportValidationView> ValidateAsync(Target target, StageRuleAttemptRoundView round, Guid id)
    {
        var url = target.Route + "/attempts/" + round.Id + "/dispatch/" + id + "/validation";
        return RuleReviewJson.Read<StageRuleReportValidationView>(await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(url, new ValidateStageRuleReport(RuleReviewInputs.Hash(probe.Saved[id])), Json)));
    }
    public async Task DecideAsync(Target target, StageRuleAttemptRoundView round, StageRuleReportValidationView report, Guid? finding, string kind)
    {
        var url = target.Route + "/attempts/" + round.Id + "/dispatch/" + report.AttemptId + "/decisions";
        var view = RuleReviewJson.Read<StageRuleDecisionsView>(await BodyAsync(await flow.Fixture.Http.GetAsync(url)));
        await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(url, new DecideStageRuleReport(Guid.NewGuid(), view.Revision, report.AnswerSha256, finding, kind, "Explicit assessment fixture decision"), Json));
    }
    public async Task PublishAsync(Guid processId, bool empty)
    {
        const string text = "Сохранять атомарность и проверять фактическое поведение."; await File.WriteAllTextAsync(Path.Combine(flow.DirectoryPath, "AGENTS.md"), text);
        var definition = (await flow.Fixture.Http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", Json))!; var stageId = definition.Blocks[0].Stages[0].Id;
        var prefix = $"/api/projects/{flow.ProjectId}/rule-collections";
        using var requested = await flow.Fixture.Http.PostAsJsonAsync(prefix, new RequestRuleCollection(Guid.NewGuid(), processId, definition.DefinitionRevision,
            [new("AGENTS.md", RuleReviewInputs.Hash(text))], "fixture/collector", null), Json); requested.EnsureSuccessStatusCode();
        var collection = (await requested.Content.ReadFromJsonAsync<RuleCollectionSummary>(Json))!;
        var rules = new[] { new CollectedProjectRule("A", "Project A execution", RuleVerificationKind.Execution, ".", [new("AGENTS.md", 0, text.Length, text)], [new(stageId, "Fixture stage")], null),
            new CollectedProjectRule("C", "Project C behavior", RuleVerificationKind.Behavior, ".", [new("AGENTS.md", 0, text.Length, text)], [new(stageId, "Fixture stage")], null) };
        await using (var scope = flow.Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var draft = new RuleCollectionDraft(collection.Id, rules, [new("AGENTS.md", "RulesExtracted", "Controlled fixture")], []);
            await db.ProjectRuleCollections.Where(row => row.Id == collection.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Draft")
                .SetProperty(row => row.Revision, 3).SetProperty(row => row.DraftJson, RuleReviewJson.Write(draft)));
        }
        var binding = (await flow.Fixture.Http.GetFromJsonAsync<ProjectStageRuleBindingView>(prefix + $"/bindings/{processId}", Json))!;
        using var approved = await flow.Fixture.Http.PostAsJsonAsync(prefix + $"/{collection.Id}/approve", new RuleCollectionApproval(Guid.NewGuid(), 3, binding.Revision,
            rules.Select(rule => new CollectedRuleDecision(rule.Id, !empty, "Operator fixture", empty ? [] : rule.Stages)).ToArray(), [], empty), Json);
        Check(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync());
    }
    public async Task<string> DataAsync()
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        return RuleReviewInputs.Hash(RuleReviewJson.Write(new
        {
            tasks = await db.Projects.SelectMany(project => project.Tasks).OrderBy(task => task.Id).Select(task => new { task.Id, task.Description, task.Title, task.IsArchived, task.UpdatedAt }).ToArrayAsync(),
            runs = await db.ProcessRuns.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(), logs = await db.ProcessRunLogEntries.AsNoTracking().OrderBy(row => row.ProcessRunId).ThenBy(row => row.Sequence).ToArrayAsync(),
            batches = await db.StageRuleCheckBatches.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(), jobs = await db.StageRuleCheckJobs.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
            rounds = await db.StageRuleAttemptRounds.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(), attempts = await db.StageRuleCheckAttempts.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
            dispatch = await db.StageRuleDispatchRounds.AsNoTracking().OrderBy(row => row.RoundId).ToArrayAsync(), work = await db.StageRuleAttemptDispatches.AsNoTracking().OrderBy(row => row.AttemptId).ToArrayAsync(),
            receipts = await db.StageRuleReportValidations.AsNoTracking().OrderBy(row => row.AttemptId).ToArrayAsync(), heads = await db.StageRuleDecisionHeads.AsNoTracking().OrderBy(row => row.AttemptId).ToArrayAsync(),
            events = await db.StageRuleDecisionEvents.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
        }));
    }
}
