using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Projects.Commands;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

internal static class ExplicitBoundaryChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, string directory, Checker agent)
    {
        var json = RuleReviewJson.Options;
        Guid projectId, processId, workId, entryId, releaseId;
        ProcessSnapshot legacySnapshot;
        await using (var scope = services.CreateAsyncScope())
        {
            var project = Project.Create("Явная граница независимо от типа связи", directory);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default); projectId = project.Id;
            var process = TodoGraph.Domain.Processes.Process.Create("Explicit boundary fixture", "Implementation work");
            process.SetOpenCodeProfile("fixture/checker", "Fixture rules", null); processId = process.Id;
            workId = process.Blocks[0].Stages[0].Id;
            entryId = process.Blocks[0].AddStage("Review entry", "Review current result").Id;
            releaseId = process.Blocks[0].AddStage("Protected release", "Must wait for checks").Id;
            process.Blocks[0].ConfigureStageBehavior(entryId, "Legacy assessment", new([
                new("accept", "Release", releaseId, true), new("fix", "Return to implementation", workId, false)], [], [], false));
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
            legacySnapshot = process.CaptureSnapshot();
        }
        var prefix = $"/api/projects/{projectId}/rule-review";
        var sources = (await (await http.PostAsJsonAsync(prefix + "/sources", new PreviewRuleSources(["AGENTS.md"], null), json)).Content.ReadFromJsonAsync<RuleSource[]>(json))!;
        using var approve = await http.PostAsJsonAsync(prefix + "/rule-sets", new ApproveProjectRules(0,
            [new("A", "Check current source", "AGENTS.md", "Rule A.", RuleVerificationKind.Source)],
            sources.Select(source => new ExpectedRuleSource(source.Path, source.Sha256)).ToArray(), false, null), json);
        approve.EnsureSuccessStatusCode(); var set = (await approve.Content.ReadFromJsonAsync<ProjectRuleSetView>(json))!;
        async Task<ProjectReviewPolicyView> Policy() => (await http.GetFromJsonAsync<ProjectRuleReviewView>(prefix, json))!.Policy!;
        SetProjectReviewPolicy Request(int revision) => new(revision, true, set.Id, processId, entryId, "fixture/checker", null, ["."]);
        (await http.PutAsJsonAsync(prefix + "/policy", Request(0), json)).EnsureSuccessStatusCode();
        Check(!(await Policy()).ExplicitBoundary, "Omitted IDs must preserve legacy creation semantics.");
        async Task<Guid> NewTask()
        {
            await using var scope = services.CreateAsyncScope();
            var task = (await scope.ServiceProvider.GetRequiredService<CreateProjectTaskCommandHandler>().Handle(new(projectId, "Explicit boundary task", []), default))!;
            var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
            await handler.StartAsync(projectId, task.Id, processId, default);
            await handler.SubmitStageResultAsync(projectId, task.Id, new(null, null, null, "Implementation complete", null, null, "main")
            { Artifacts = [new("Implementation.md", "# Actual fixture result") { DocumentType = ArtifactDocumentType.EngineeringDecisions }] }, default);
            return task.Id;
        }
        var oldTask = await NewTask();
        async Task<(string Binding, string Snapshot)> Frozen(Guid task)
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.TaskRuleReviews.AsNoTracking().SingleAsync(item => item.TaskId == task);
            var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task, default))!;
            return (row.BindingJson, RuleReviewJson.Write(run.Snapshot));
        }
        var oldFrozen = await Frozen(oldTask);
        Check(!oldFrozen.Binding.Contains("\"mode\"", StringComparison.Ordinal), "Legacy binding JSON acquired a new default field.");
        var legacy = RuleReviewProcessBoundary.Bind(legacySnapshot, entryId);
        Check(legacy.Mode is null && RuleReviewProcessBoundary.Matches(legacy, legacySnapshot), "Legacy binding/hash changed.");

        ProcessSnapshot snapshot;
        await using (var scope = services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>(); var process = (await repository.GetByIdAsync(processId, default))!;
            process.Blocks[0].ConfigureStageBehavior(entryId, "Legacy decision format retained", new([
                new("accept", "Release", releaseId, true), new("unchecked_release", "False flag to protected release", releaseId, false),
                new("unchecked_finish", "False flag to finish", null, false), new("return_true", "True flag back to work", workId, true),
                new("fix", "Return to work", workId, false)], [], [], false));
            await repository.SaveChangesAsync(default); snapshot = process.CaptureSnapshot();
        }
        var explicitBinding = RuleReviewProcessBoundary.BindExplicit(snapshot, entryId, [releaseId]);
        Check(RuleReviewProcessBoundary.Matches(explicitBinding, snapshot), "Explicit cyclic graph was rejected.");
        var denied = new RuleReviewGateResult([new("Pending", null, "Fixture pending checks")], false);
        RuleReviewProcessBoundary.Demand(explicitBinding, snapshot, denied, workId, true);
        Throws(() => RuleReviewProcessBoundary.Demand(explicitBinding, snapshot, denied, releaseId, false));
        Throws(() => RuleReviewProcessBoundary.Demand(explicitBinding, snapshot, denied, null, false));
        Check(!RuleReviewProcessBoundary.Matches(explicitBinding with { ProtectedStageIds = [] }, snapshot), "Changed explicit set retained fingerprint.");
        Check(!RuleReviewProcessBoundary.Matches(explicitBinding with { Mode = (RuleReviewBoundaryMode)99 }, snapshot), "Unknown mode accepted.");
        Throws(() => RuleReviewProcessBoundary.Demand(explicitBinding with { Mode = (RuleReviewBoundaryMode)99 }, snapshot, denied, workId, false));

        var policy = await Policy();
        (await http.PutAsJsonAsync(prefix + "/policy", Request(policy.Revision) with { ProtectedStageIds = [releaseId] }, json)).EnsureSuccessStatusCode();
        policy = await Policy(); Check(policy.ExplicitBoundary && policy.ProtectedStageIds.SequenceEqual([releaseId]), "Explicit policy was not persisted/read back.");
        Check(await Frozen(oldTask) == oldFrozen, "Policy update rewrote an existing task binding or snapshot/hash.");
        foreach (var ids in new[] { new[] { releaseId, releaseId }, new[] { Guid.NewGuid() } })
        {
            using var invalid = await http.PutAsJsonAsync(prefix + "/policy", Request(policy.Revision) with { ProtectedStageIds = ids }, json);
            Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid protected IDs accepted.");
            Check((await Policy()).Revision == policy.Revision, "Invalid policy mutated revision.");
        }
        using (var stale = await http.PutAsJsonAsync(prefix + "/policy", Request(policy.Revision - 1) with { ProtectedStageIds = [] }, json))
            Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale policy removed protection.");
        // A pre-feature client omits the field while editing another setting.
        (await http.PutAsJsonAsync(prefix + "/policy", Request(policy.Revision), json)).EnsureSuccessStatusCode();
        policy = await Policy(); Check(policy.ExplicitBoundary && policy.ProtectedStageIds.SequenceEqual([releaseId]), "Old client downgraded explicit policy.");

        var taskId = await NewTask();
        string TaskPath(Guid task) => $"/api/projects/{projectId}/tasks/{task}/rule-review";
        async Task<TaskRuleReviewView> View(Guid task) => (await http.GetFromJsonAsync<TaskRuleReviewView>(TaskPath(task), json))!;
        async Task Block(string route)
        {
            await using var scope = services.CreateAsyncScope();
            try
            {
                await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, taskId,
                    new(null, null, null, "Blocked route claim", null) { Decision = new(false, "A false flag is not a waiver", route) }, default);
                throw new Exception("Explicit target/finish gate bypassed.");
            }
            catch (RuleReviewPendingException) { }
            var current = await View(taskId); Check(current.StageExecutionId is not null && current.Gate?.Allowed == false, "Blocked attempt changed the task.");
            await using var verify = services.CreateAsyncScope();
            var persisted = (await verify.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
            Check(persisted.CurrentStageId == entryId && !await verify.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewGateReceipts.AnyAsync(item => item.TaskId == taskId), "Rejected route advanced or wrote a gate receipt.");
        }
        await Block("unchecked_release"); await Block("unchecked_finish");
        var taskView = await View(taskId);
        Check(taskView.ExplicitBoundary && taskView.ProtectedStageIds.SequenceEqual([releaseId]), "New task did not inherit explicit boundary.");
        Check(taskView.ReworkRoutes.Select(route => route.Id).Order().SequenceEqual(new[] { "fix", "return_true" }), "Rework routes still derive from the false flag or include protected targets.");
        (await http.PostAsync(TaskPath(taskId) + "/refresh", null)).EnsureSuccessStatusCode();
        taskView = await View(taskId); agent.Outcome = RuleCheckOutcome.Violation;
        foreach (var attempt in taskView.Generations.Single(generation => generation.Id == taskView.CurrentGenerationId).Attempts)
            await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(attempt.Id, default);
        taskView = await View(taskId); var generation = taskView.Generations.Single(item => item.Id == taskView.CurrentGenerationId);
        var finding = generation.Reports.Single().Findings.Single();
        RequestRuleFindingFix Fix(string route) => new(taskView.RunId!.Value, taskView.StageExecutionId!.Value, generation.Id, generation.Revision,
            "A", finding.Id, route, "Fixture human requests this exact repair, not release approval.");
        using (var forbidden = await http.PostAsJsonAsync(TaskPath(taskId) + "/request-fix", Fix("unchecked_release"), json))
            Check(forbidden.StatusCode == HttpStatusCode.BadRequest, "Protected target was offered as a repair.");
        (await http.PostAsJsonAsync(TaskPath(taskId) + "/request-fix", Fix("return_true"), json)).EnsureSuccessStatusCode();
        await using (var scope = services.CreateAsyncScope())
        {
            var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
            Check(run.CurrentStageId == workId, "True-flag return to unprotected work was blocked or misrouted.");
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(await db.ArtifactComments.CountAsync(item => item.ProcessRunId == run.Id) == 1, "Repair did not preserve an exact comment receipt.");
            await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, taskId, new(null, null, null, "Repair prepared", null), default);
        }
        taskView = await View(taskId); generation = taskView.Generations.Single(item => item.Id == taskView.CurrentGenerationId);
        (await http.PostAsJsonAsync(TaskPath(taskId) + $"/generations/{generation.Id}/decisions", new RuleReviewDecisionRequest(generation.Revision,
            new("A", finding.Id, RuleReviewDecisionKind.RiskAccepted, "Fixture human explicitly accepts the current pinned risk.")), json)).EnsureSuccessStatusCode();
        var file = Path.Combine(directory, "code.cs"); var unchangedCode = await File.ReadAllTextAsync(file);
        try
        {
            await File.AppendAllTextAsync(file, "\n// stale explicit-boundary input");
            await Block("unchecked_release"); // Structural coverage is allowed; the repository must recheck actual current inputs.
        }
        finally { await File.WriteAllTextAsync(file, unchangedCode); }
        await using (var scope = services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
            await handler.SubmitStageResultAsync(projectId, taskId, new(null, null, null, "Fresh review permits protected entry", null)
            { Decision = new(false, "Explicit boundary, not the false flag, grants this checked entry", "unchecked_release") }, default);
            await handler.SubmitStageResultAsync(projectId, taskId, new(null, null, null, "Checked completion", null), default);
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var receipts = await db.RuleReviewGateReceipts.Where(item => item.TaskId == taskId).ToArrayAsync();
            Check(receipts.Length == 2 && receipts.All(item => item.AllowedWithExceptions) && receipts.Any(item => item.TargetStageId == releaseId) && receipts.Any(item => item.TargetStageId is null), "Fresh protected/terminal receipts missing.");
        }

        policy = await Policy();
        (await http.PutAsJsonAsync(prefix + "/policy", Request(policy.Revision) with { ProtectedStageIds = [] }, json)).EnsureSuccessStatusCode();
        Check((await Policy()).ExplicitBoundary && !(await Policy()).ProtectedStageIds.Any(), "Explicit completion-only boundary was lost.");
        Check((await View(taskId)).ProtectedStageIds.SequenceEqual([releaseId]), "Future policy changed an enrolled task.");
        var completionOnly = await NewTask(); Check(!(await View(completionOnly)).ProtectedStageIds.Any(), "New task did not inherit explicit empty set.");
        await using (var scope = services.CreateAsyncScope())
        {
            try
            {
                await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, completionOnly,
                    new(null, null, null, "Try unchecked finish with empty protected set", null) { Decision = new(false, "Completion is always guarded", "unchecked_finish") }, default);
                throw new Exception("Completion-only boundary was bypassed.");
            }
            catch (RuleReviewPendingException) { }
        }
        var old = await View(oldTask);
        using (var invalid = await http.PostAsJsonAsync(TaskPath(oldTask) + "/adopt", new AdoptTaskRuleSetRequest(old.Revision, set.Id, entryId, ["."], "fixture/checker", null) { ProtectedStageIds = [Guid.NewGuid()] }, json))
            Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid adopted IDs accepted.");
        using (var stale = await http.PostAsJsonAsync(TaskPath(oldTask) + "/adopt", new AdoptTaskRuleSetRequest(old.Revision - 1, set.Id, entryId, ["."], "fixture/checker", null) { ProtectedStageIds = [] }, json))
            Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale task adoption removed protection.");
        Check(await Frozen(oldTask) == oldFrozen, "Rejected adoption rewrote legacy task/snapshots.");
        (await http.PostAsJsonAsync(TaskPath(oldTask) + "/adopt", new AdoptTaskRuleSetRequest(old.Revision, set.Id, entryId, ["."], "fixture/checker", null) { ProtectedStageIds = [releaseId] }, json)).EnsureSuccessStatusCode();
        old = await View(oldTask); Check(old.ExplicitBoundary && old.ProtectedStageIds.SequenceEqual([releaseId]), "Explicit task adoption failed.");
        var afterAdopt = await Frozen(oldTask); Check(afterAdopt.Snapshot == oldFrozen.Snapshot, "Adoption changed old stage snapshot hashes.");
        (await http.PostAsJsonAsync(TaskPath(oldTask) + "/adopt", new AdoptTaskRuleSetRequest(old.Revision, set.Id, entryId, ["."], "fixture/checker", null), json)).EnsureSuccessStatusCode();
        old = await View(oldTask); Check(old.ExplicitBoundary && old.ProtectedStageIds.SequenceEqual([releaseId]), "Old client downgraded explicit task binding.");
        agent.Outcome = RuleCheckOutcome.NoViolation;
        Console.WriteLine("PASS: explicit review boundaries independent of route polarity; cyclic graph, protected false route/finish blocked, unprotected true repair allowed; fresh receipts; invalid/stale/omitted-field fences; legacy JSON/snapshots unchanged; future-only policy and explicit task adoption.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Throws(Action action) { try { action(); } catch (RuleReviewPendingException) { return; } throw new Exception("Expected mandatory-review rejection."); }
}
