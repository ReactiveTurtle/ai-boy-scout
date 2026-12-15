using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

static class Approvals
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Guid projectId, Guid processId, Guid draftId, Guid partialId, Guid emptyId, string repo)
    {
        var json = RuleReviewJson.Options; var root = $"/api/projects/{projectId}/rule-collections";
        async Task<RuleCollectionView> View(Guid id) => (await http.GetFromJsonAsync<RuleCollectionView>($"{root}/{id}", json))!;
        async Task<ProjectStageRuleBindingView> Binding() => (await http.GetFromJsonAsync<ProjectStageRuleBindingView>($"{root}/bindings/{processId}", json))!;
        var draft = await View(draftId);
        RuleCollectionApproval Make(RuleCollectionView view, int revision) => new(Guid.NewGuid(), view.Collection.Revision, revision,
            view.Draft!.Rules.Select(rule => new CollectedRuleDecision(rule.Id, rule.Id != "UNASSIGNED", "Human: explicit applicability decision",
                rule.Id == "UNASSIGNED" ? [] : [new(view.Stages[^1].Id, "Human: use the verification stage instead of the proposed one")])).ToArray(),
            view.Draft.Issues.Select((_, index) => new CollectedIssueDecision(index, "ResolvedBySelection", "Human: rejected the overlapping candidate")).ToArray(), view.Draft.Rules.Count == 0);
        var valid = Make(draft, 0);
        async Task Reject(RuleCollectionApproval body, HttpStatusCode status, Guid? collection = null)
        {
            using var response = await http.PostAsJsonAsync($"{root}/{collection ?? draftId}/approve", body, json);
            Check(response.StatusCode == status, $"Expected {status}; got {response.StatusCode}: " + await response.Content.ReadAsStringAsync());
        }
        async Task<ProjectStageRuleVersionView> Publish(RuleCollectionApproval body, Guid? collection = null)
        {
            using var response = await http.PostAsJsonAsync($"{root}/{collection ?? draftId}/approve", body, json);
            Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<ProjectStageRuleVersionView>(json))!;
        }
        Guid projectB, taskId; string frozen;
        await using (var scope = services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var other = Project.Create("Other project using the SAME process", repo); projectB = other.Id; await projects.AddAsync(other, default);
            var project = (await projects.GetByIdAsync(projectId, default))!;
            taskId = project.CreateTask("Existing run must keep own snapshot", []).Id; await projects.SaveChangesAsync(default);
            await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().StartAsync(projectId, taskId, processId, default);
            var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
            frozen = RuleReviewJson.Write(run.CurrentStageSnapshot!);
        }
        var processBefore = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!.SourceText;
        Check((await Binding()).Revision == 0, "Fresh project unexpectedly has binding.");
        foreach (var property in new[] { "accepted", "expectedBindingRevision", "emptySetApproved" })
        {
            var malformed = System.Text.Json.Nodes.JsonNode.Parse(RuleReviewJson.Write(valid))!;
            if (property == "accepted") malformed["rules"]![0]!.AsObject().Remove(property); else malformed.AsObject().Remove(property);
            using var response = await http.PostAsJsonAsync($"{root}/{draftId}/approve", malformed, json);
            Check(response.StatusCode == HttpStatusCode.BadRequest, "Missing explicit decision/revision silently defaulted.");
        }
        await Reject(valid with { Rules = valid.Rules.Take(1).ToArray() }, HttpStatusCode.BadRequest);
        await Reject(valid with { Rules = [valid.Rules[0], valid.Rules[0], valid.Rules[2]] }, HttpStatusCode.BadRequest);
        await Reject(valid with { Rules = valid.Rules.Select((r, i) => i == 0 ? r with { RuleId = "FOREIGN" } : r).ToArray() }, HttpStatusCode.BadRequest);
        await Reject(valid with { Rules = valid.Rules.Select((r, i) => i == 0 ? r with { Stages = [] } : r).ToArray() }, HttpStatusCode.BadRequest);
        await Reject(valid with { Rules = valid.Rules.Select((r, i) => i == 0 ? r with { Stages = [new(Guid.NewGuid(), "Foreign stage")] } : r).ToArray() }, HttpStatusCode.BadRequest);
        await Reject(valid with { Rules = valid.Rules.Select((r, i) => i == 0 ? r with { Reason = " " } : r).ToArray() }, HttpStatusCode.BadRequest);
        await Reject(valid with { Issues = [] }, HttpStatusCode.BadRequest);
        await Reject(valid with { Issues = [new(20, "Dismissed", "Unknown issue")] }, HttpStatusCode.BadRequest);
        await Reject(valid with { Rules = valid.Rules.Select(r => r with { Accepted = true, Stages = [new(draft.Stages[0].Id, "Accepted")] }).ToArray() }, HttpStatusCode.BadRequest);
        await Reject(valid with { EmptySetApproved = true }, HttpStatusCode.BadRequest);
        await Reject(valid with { ExpectedCollectionRevision = valid.ExpectedCollectionRevision + 1 }, HttpStatusCode.Conflict);
        await Reject(valid with { ExpectedBindingRevision = 1 }, HttpStatusCode.Conflict);
        await Reject(Make(await View(partialId), 0), HttpStatusCode.Conflict, partialId);
        await Reject(Make(await View(emptyId), 0) with { EmptySetApproved = false }, HttpStatusCode.BadRequest, emptyId);
        using (var foreign = await http.PostAsJsonAsync($"/api/projects/{projectB}/rule-collections/{draftId}/approve", valid, json))
            Check(foreign.StatusCode == HttpStatusCode.BadRequest, "Foreign project approved another project's draft.");
        await File.AppendAllTextAsync(Path.Combine(repo, "AGENTS.md"), "\nchanged during human review");
        await Reject(valid, HttpStatusCode.Conflict);
        Check((await Binding()).Revision == 0, "Failed approval left a partial pointer.");
        var original = draft.Draft!.Rules.Single(r => r.Id == "ROOT").Citations.Single().Quote;
        await File.WriteAllTextAsync(Path.Combine(repo, "AGENTS.md"), original);

        var sameRequest = await Task.WhenAll(Publish(valid), Publish(valid));
        var first = sameRequest[0]; Check(sameRequest[1].Version.Id == first.Version.Id, "Concurrent retry duplicated immutable version.");
        Check(first.Rules.Count == 2 && first.Rules.All(r => r.Stages.Single().StageId == draft.Stages[^1].Id) && first.OwnStageRules.SelectMany(s => s.Rules).Single().Id == "OWN", "Approval mapping/own rules changed or merged incorrectly.");
        Check(first.Approval.Rules.Single(r => r.RuleId == "UNASSIGNED").Accepted == false, "Rejected candidate/reason was discarded.");
        File.Move(Path.Combine(repo, "AGENTS.md"), Path.Combine(repo, "AGENTS.fixture-unavailable"));
        try
        {
            await Reject(Make(draft, 1), HttpStatusCode.Conflict);
            Check((await Binding()).Current!.Freshness != "Current", "Unavailable source was presented as fresh.");
        }
        finally { File.Move(Path.Combine(repo, "AGENTS.fixture-unavailable"), Path.Combine(repo, "AGENTS.md")); }
        Check((await Publish(valid)).Version.Id == first.Version.Id && (await Binding()).History.Count == 1, "Idempotent approval created another version.");
        await Reject(valid with { EmptySetApproved = true }, HttpStatusCode.Conflict);
        await Reject(valid, HttpStatusCode.Conflict, emptyId);
        using (var foreignVersion = await http.GetAsync($"/api/projects/{projectB}/rule-collections/versions/{first.Version.Id}")) Check(foreignVersion.StatusCode == HttpStatusCode.NotFound, "Version leaked across project boundary.");
        var otherBinding = (await http.GetFromJsonAsync<ProjectStageRuleBindingView>($"/api/projects/{projectB}/rule-collections/bindings/{processId}", json))!;
        Check(otherBinding.Current is null && otherBinding.Revision == 0, "Project B inherited A's rules.");

        // Fault after immutable version insert but before the pointer update must roll back BOTH writes.
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fixture_approval_failure BEFORE UPDATE ON project_stage_rule_bindings BEGIN SELECT RAISE(ABORT, 'fixture rollback after version insert'); END;");
        }
        await Reject(Make(draft, 1), HttpStatusCode.Conflict);
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(await db.ProjectStageRuleVersions.CountAsync() == 1, "Pointer failure left an orphan version.");
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_approval_failure;");
        }

        var left = Make(draft, 1); var right = Make(draft, 1);
        var concurrent = await Task.WhenAll(http.PostAsJsonAsync($"{root}/{draftId}/approve", left, json), http.PostAsJsonAsync($"{root}/{draftId}/approve", right, json));
        Check(concurrent.Count(r => r.IsSuccessStatusCode) == 1 && concurrent.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1, "Competing approvals did not use CAS.");
        foreach (var response in concurrent) response.Dispose();
        var second = await Binding(); Check(second.Revision == 2 && second.History.Count == 2, "Concurrent publication left inconsistent history/pointer.");
        await Publish(valid); Check((await Binding()).Current!.Version.Id == second.Current!.Version.Id, "Old idempotent response switched pointer backwards.");

        var empty = Make(await View(emptyId), 2);
        var emptyVersion = await Publish(empty, emptyId);
        Check(emptyVersion.Rules.Count == 0 && emptyVersion.OwnStageRules.SelectMany(s => s.Rules).Single().Id == "OWN", "Empty project set removed own rules.");
        var acceptUnmapped = Make(draft, 3) with { Rules = valid.Rules.Select(r => r with { Accepted = true, Stages = [new(draft.Stages[0].Id, "Human resolved unmapped applicability")] }).ToArray(),
            Issues = [new(0, "Dismissed", "Human: the obligations are distinct, not duplicate")] };
        var allAccepted = await Publish(acceptUnmapped);
        Check(allAccepted.Rules.Single(r => r.Id == "UNASSIGNED").UnassignedReason is null && allAccepted.Rules.Count == 3, "Human stage assignment of unmapped candidate failed.");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(await db.ProjectStageRuleVersions.CountAsync() == 4 && (await db.ProjectStageRuleBindings.AsNoTracking().SingleAsync()).Revision == 4, "Fresh context lost version history/current pointer.");
            var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
            Check(RuleReviewJson.Write(run.CurrentStageSnapshot!) == frozen, "Approval rewrote an active run snapshot.");
            Check(await db.ProjectRuleSets.CountAsync() == 0 && await db.TaskRuleReviews.CountAsync() == 0, "Stage approval accidentally activated old project-wide review.");
        }
        Check((await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}", json))!.SourceText == processBefore, "Project approval modified shared Process.");
        Console.WriteLine("PASS approvals: exact candidate/issue coverage; human stage edits; PartialDraft/foreign/stale/empty rejection; A/B isolation; immutable decisions and own rules; CAS race; old idempotency never re-points; SQL failure rollback; fresh-context persistence; active snapshots unchanged.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
