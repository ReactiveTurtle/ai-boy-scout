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
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

static class MoreFlowChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Guid projectId, Guid processId, Guid entryId, Guid workId, Guid setId, string code, Checker agent, Chats chats)
    {
        var json = RuleReviewJson.Options; var prefix = $"/api/projects/{projectId}/rule-review";
        async Task Enable(Guid selectedSet)
        {
            var current = (await http.GetFromJsonAsync<ProjectRuleReviewView>(prefix, json))!;
            (await http.PutAsJsonAsync(prefix + "/policy", new SetProjectReviewPolicy(current.Policy!.Revision, true, selectedSet, processId, entryId, "fixture/checker", null, ["."]), json)).EnsureSuccessStatusCode();
        }
        async Task<Guid> NewTask()
        {
            await using var scope = services.CreateAsyncScope();
            var created = await scope.ServiceProvider.GetRequiredService<CreateProjectTaskCommandHandler>().Handle(new(projectId, "Additional rule invariant fixture", []), default);
            var task = created!.Id; var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
            await handler.StartAsync(projectId, task, processId, default);
            await handler.SubmitStageResultAsync(projectId, task, new(null, null, null, "Implementation", null, null, "main")
            { Artifacts = [new("Implementation.md", "# Fixture implementation\nActual pinned code and planned fix.") { DocumentType = ArtifactDocumentType.EngineeringDecisions }] }, default);
            return task;
        }
        string PathFor(Guid task) => $"/api/projects/{projectId}/tasks/{task}/rule-review";
        async Task<TaskRuleReviewView> View(Guid task) => (await http.GetFromJsonAsync<TaskRuleReviewView>(PathFor(task), json))!;
        async Task CheckAll(Guid task)
        {
            (await http.PostAsync(PathFor(task) + "/refresh", null)).EnsureSuccessStatusCode();
            var view = await View(task);
            foreach (var attempt in view.Generations.Single(g => g.Id == view.CurrentGenerationId).Attempts.Where(a => a.Phase == "Queued"))
                await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(attempt.Id, default);
        }
        async Task Decide(Guid task, ReviewGenerationView gen, RuleReviewDecision decision) =>
            (await http.PostAsJsonAsync(PathFor(task) + $"/generations/{gen.Id}/decisions", new RuleReviewDecisionRequest(gen.Revision, decision), json)).EnsureSuccessStatusCode();
        await Enable(setId); var task = await NewTask(); agent.Outcome = RuleCheckOutcome.Violation; await CheckAll(task);
        var view = await View(task); var old = view.Generations[0]; var report = old.Reports.Single(r => r.RuleId == "A"); var finding = report.Findings.Single();
        Check(!view.Gate!.Allowed && view.Gate.Blockers.Any(x => x.Code == "UnresolvedFinding"), "Violation opened gate.");
        using (var retry = await http.PostAsJsonAsync(PathFor(task) + $"/generations/{old.Id}/retry", new RetryRuleCheckRequest(old.Revision, "A"), json))
            Check(retry.StatusCode == HttpStatusCode.Conflict, "Retry erased a violation.");
        await Decide(task, old, new("A", finding.Id, RuleReviewDecisionKind.RiskAccepted, "Fixture human explicitly accepts this exact risk."));
        view = await View(task); Check(view.Gate!.AllowedWithExceptions, "Explicit risk was presented as clean review."); old = view.Generations[0];
        (await http.PostAsJsonAsync(PathFor(task) + "/request-fix", new RequestRuleFindingFix(view.RunId!.Value, view.StageExecutionId!.Value, old.Id, old.Revision,
            "A", finding.Id, "fix", "Human authorizes this exact repair through the existing implementation approval path."), json)).EnsureSuccessStatusCode();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task, default);
            Check(run!.CurrentStageId == workId && run.Artifacts.Any(a => a.DocumentType == ArtifactDocumentType.ReviewFeedback && a.ReviewDetails!.CommentIds.Count == 1), "Finding did not enter existing rework with real Comment ID.");
            Check(await db.ArtifactComments.CountAsync(x => x.ProcessRunId == run.Id) == 1, "No real user-requested comment was saved.");
        }
        await File.AppendAllTextAsync(System.IO.Path.Combine(code, "code.cs"), "\nfixed fixture"); agent.Outcome = RuleCheckOutcome.NoViolation;
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, task, new(null, null, null, "Exact fix complete", null), default);
        await CheckAll(task); view = await View(task);
        Check(!view.Gate!.Allowed && view.Gate.Blockers.Any(x => x.Code == "PriorFinding"), "New clean generation hid an old unresolved finding/risk.");
        old = view.Generations.Single(g => g.Id == old.Id);
        await Decide(task, old, new("A", finding.Id, RuleReviewDecisionKind.FixVerified, "Human confirms exact repair and fresh NoViolation recheck."));
        view = await View(task); Check(view.Gate!.Allowed && !view.Gate.AllowedWithExceptions, "Verified fix did not resolve prior finding.");
        Check(view.Generations.Single(g => g.Id == old.Id).DecisionHistory.Count == 2, "Risk/fix decision history was overwritten.");
        await using (var scope = services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
            await handler.SubmitStageResultAsync(projectId, task, new(null, null, null, "Accept", null) { Decision = new(true, "Checked result", "accept") }, default);
            await handler.SubmitStageResultAsync(projectId, task, new(null, null, null, "Complete", null), default);
            Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewGateReceipts.CountAsync(x => x.TaskId == task) == 2,
                "Protected entry/terminal did not atomically save exact gate receipts.");
        }

        // Unsupported operational proof cannot be manufactured by the model.
        var currentProject = (await http.GetFromJsonAsync<ProjectRuleReviewView>(prefix, json))!;
        var sources = await (await http.PostAsJsonAsync(prefix + "/sources", new PreviewRuleSources(["AGENTS.md"], null), json)).Content.ReadFromJsonAsync<RuleSource[]>(json);
        var rules = new[] { new ProjectReviewRule("A", "Read code", "AGENTS.md", "Rule A.", RuleVerificationKind.Source), new ProjectReviewRule("B", "Prove runtime behavior", "AGENTS.md", "Rule B.", RuleVerificationKind.Behavior) };
        var setResponse = await http.PostAsJsonAsync(prefix + "/rule-sets", new ApproveProjectRules(currentProject.RuleSet!.Version, rules,
            sources!.Select(s => new ExpectedRuleSource(s.Path, s.Sha256)).ToArray(), false, null), json); setResponse.EnsureSuccessStatusCode();
        var behaviorSet = (await setResponse.Content.ReadFromJsonAsync<ProjectRuleSetView>(json))!;
        await Enable(behaviorSet.Id); var blockedTask = await NewTask(); var calls = agent.Calls; await CheckAll(blockedTask);
        var blocked = await View(blockedTask);
        Check(agent.Calls == calls + 1 && blocked.Generations[0].Reports.Single(r => r.RuleId == "B").Outcome == RuleCheckOutcome.Blocked && !blocked.Gate!.Allowed,
            "Behavior rule was passed from a code-only model claim.");

        // Replacing the graph must preserve the obligation, while still allowing explicit human re-binding.
        Guid replacementId, replacementEntry;
        await using (var scope = services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
            await handler.RequestStopAsync(projectId, blockedTask, default); await handler.RecordStopResultAsync(projectId, blockedTask, null, default);
            var previous = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(blockedTask, default))!;
            var definition = TodoGraph.Domain.Processes.Process.Create("No review node fixture", "One stage cannot silently waive task review");
            definition.SetOpenCodeProfile("fixture/checker", "Fixture", null); replacementId = definition.Id; replacementEntry = definition.Blocks[0].Stages[0].Id;
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
            await handler.SwitchAsync(projectId, blockedTask, previous.Id, definition.CaptureSnapshot(), default);
        }
        blocked = await View(blockedTask);
        Check(blocked.Required && blocked.Gate!.Blockers.Any(b => b.Code == "BindingChanged"), "Switch removed review requirement.");
        (await http.PostAsJsonAsync(PathFor(blockedTask) + "/adopt", new AdoptTaskRuleSetRequest(blocked.Revision, behaviorSet.Id, replacementEntry, ["."], "fixture/checker", null), json)).EnsureSuccessStatusCode();
        await using (var scope = services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await repository.GetForProjectTaskAsync(blockedTask, default))!;
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_fixture_late", "http://fixture/chat"); run.BlockCurrentStage(ProcessRun.OpenCodeStageRequestTimedOutError);
            await repository.SaveAsync(blockedTask, run, default);
        }
        await using (var scope = services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await repository.GetForProjectTaskAsync(blockedTask, default))!;
            try
            {
                await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().ApplyAvailableStageResultAsync(projectId, blockedTask, run.Id,
                    run.CurrentStageExecutionId!.Value, run.CurrentStageResumeLogSequence, new(null, null, null, "Late model says complete", null), default);
                throw new Exception("Late result bypassed mandatory review.");
            }
            catch (RuleReviewPendingException) { }
        }
        await Enable(setId); var uncertainTask = await NewTask();
        (await http.PostAsync(PathFor(uncertainTask) + "/refresh", null)).EnsureSuccessStatusCode();
        var uncertain = await View(uncertainTask); var uncertainAttempt = uncertain.Generations[0].Attempts[0];
        chats.ThrowAfterCreate = true;
        await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(uncertainAttempt.Id, default); chats.ThrowAfterCreate = false;
        var creations = chats.Created;
        await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(uncertainAttempt.Id, default);
        uncertain = await View(uncertainTask);
        Check(chats.Created == creations && uncertain.Generations[0].Attempts.Single(a => a.Id == uncertainAttempt.Id).Phase == "NeedsReconciliation", "Unknown chat creation was replayed.");
        var registered = chats.Items.Values.Single(c => c.Title.EndsWith(uncertainAttempt.Id.ToString("N"), StringComparison.Ordinal));
        (await http.PostAsJsonAsync(PathFor(uncertainTask) + "/reconcile", new ReconcileRuleCheckRequest(uncertainAttempt.Id, registered.ChatId, uncertain.Generations[0].Revision), json)).EnsureSuccessStatusCode();
        await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(uncertainAttempt.Id, default);
        Check(chats.Created == creations && (await View(uncertainTask)).Generations[0].Reports.Any(r => r.AttemptId == uncertainAttempt.Id), "Explicit reconciliation did not reuse the registered chat.");

        var leaseTask = await NewTask(); (await http.PostAsync(PathFor(leaseTask) + "/refresh", null)).EnsureSuccessStatusCode();
        var lease = await View(leaseTask); var first = lease.Generations[0].Attempts[0]; var second = lease.Generations[0].Attempts[1];
        agent.Started = new(TaskCreationOptions.RunContinuationsAsynchronously); agent.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = services.GetRequiredService<RuleReviewRunner>().ProcessAsync(first.Id, default);
        await agent.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); var callsBeforeCompetition = agent.Calls;
        await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(first.Id, default);
        await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(second.Id, default);
        Check(agent.Calls == callsBeforeCompetition, "Competing host duplicated a rule or ran two rules of one task.");
        agent.Hold.TrySetResult(); await running; agent.Hold = null;
        await services.GetRequiredService<RuleReviewRunner>().ProcessAsync(second.Id, default);
        Check((await View(leaseTask)).Gate!.Allowed, "Completion after competing lease failed.");
        lease = await View(leaseTask); var previousGeneration = lease.CurrentGenerationId;
        (await http.PostAsJsonAsync(PathFor(leaseTask) + "/adopt", new AdoptTaskRuleSetRequest(lease.Revision, setId, entryId, ["code.cs"], "fixture/replacement-checker", "high"), json)).EnsureSuccessStatusCode();
        Check((await View(leaseTask)).CurrentGenerationId is null && !(await View(leaseTask)).Gate!.Allowed, "Changing approved input roots/model reused old permission.");
        await CheckAll(leaseTask); lease = await View(leaseTask);
        Check(lease.Gate!.Allowed && lease.CurrentGenerationId != previousGeneration && lease.InputPaths.SequenceEqual(["code.cs"]) && lease.Model == "fixture/replacement-checker", "Task-local model/input repair did not produce a fresh usable generation.");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var frozen = await db.RuleReviewGenerations.AsNoTracking().SingleAsync(g => g.Id == lease.CurrentGenerationId);
            var profile = RuleReviewJson.Read<ReviewInputSnapshot>(frozen.SnapshotJson);
            Check(profile.Model == "fixture/replacement-checker" && profile.Variant == "high", "Actual checker profile was not pinned with its generation.");
        }
        Console.WriteLine("PASS: violation/risk/fix lineage; genuine Comment ID/rework; fresh recheck and explicit fix acceptance; atomic gate receipts; Behavior fail-closed; switch without review node; late-result handler guard.");
        Console.WriteLine("PASS: unknown chat creation fail-closed; explicit registered-chat reconciliation; competing-host lease and one checker per task.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
