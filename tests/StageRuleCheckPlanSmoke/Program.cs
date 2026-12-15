using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var process = TodoGraph.Domain.Processes.Process.Create("Exact plan", "Implement"); process.SetOpenCodeProfile("fixture/model", "Prompt", null);
var block = process.Blocks[0]; var firstStage = block.Stages[0].Id; var secondStage = block.AddStage("Verify", "Inspect").Id;
block.SetStageRules(firstStage, [new("A", "Identical obligation"), new("SAME-TEXT", "Identical obligation")]);
block.SetStageRules(secondStage, [new("B", "Second stage own obligation")]); block.SetBackwardLink(secondStage, firstStage, 2);
var project = Project.Create("Plan project", Path.GetFullPath(".")); var task = project.CreateTask("Plan fixtures", []); task.StartProcess(process); var run = task.CurrentProcessRun!;
var originalExecution = run.CurrentStageExecutionId!.Value;
var unknown = StageRuleCheckPlan.ForExecution(run, originalExecution);
Check(unknown.ProjectSelection == ProjectRuleSelection.LegacyUnknown && unknown.Requirements.Count == 2 && !unknown.ProjectSetExplicitlyEmpty, "Legacy state was confused with empty approval.");
var inferred = ProcessSnapshot.Rehydrate(run.Snapshot.ProcessId, run.Snapshot.Name, run.Snapshot.Blocks, run.Snapshot.StageSnapshots, 10);
var legacyLookup = ProcessRun.Rehydrate(run.Id, inferred, run.Status, run.CurrentBlockId, run.CurrentStageId, run.CurrentUserPrompt, run.PendingUserResponse,
    run.Error, run.BackwardLinkRepeatCounts, run.TaskLog, run.StageExecutions, run.CurrentStageExecutionId);
Check(StageRuleCheckPlan.ForExecution(legacyLookup, originalExecution).Hash == unknown.Hash, "Read-only inferred revision metadata changed a legacy requirements plan.");
var citation = new RuleCollectionCitation("AGENTS.md", 0, 1, "x");
var rules = new[] {
    new CollectedProjectRule("A", "Identical obligation", RuleVerificationKind.Execution, ".", [citation], [new(firstStage, "First stage")], null),
    new CollectedProjectRule("C", "Identical obligation", RuleVerificationKind.Behavior, ".", [citation], [new(firstStage, "First"), new(secondStage, "Second")], null),
    new CollectedProjectRule("B", "Second scoped obligation", RuleVerificationKind.Source, "src", [citation], [new(secondStage, "Only verification")], null) };
var version = new PublishedProjectStageRuleReference(Guid.NewGuid(), 1, Guid.NewGuid(), 3, 0, new string('a', 64));
run.PinProjectStageRules(new(run.Id, project.Id, process.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), version, [new("AGENTS.md", ".", new string('b', 64), 1)], rules));
var plan = StageRuleCheckPlan.ForExecution(run, originalExecution);
Check(plan.Requirements.Count == 4 && plan.Requirements.Select(item => item.Key).Distinct().Count() == 4, "Rules were deduplicated by ID/text.");
Check(plan.Requirements.Select(item => item.Key).SequenceEqual(["stage:A", "stage:SAME-TEXT", "project:A", "project:C"]), "Wrong exact plan.");
Check(plan.Requirements.Where(item => item.Origin == StageRuleOrigin.Stage).All(item => item.VerificationKind is null && item.ScopePath is null && item.Citations.Count == 0), "Own rules were silently classified as Source/project scope.");
Check(plan.Requirements.Single(item => item.Key == "project:A").VerificationKind == RuleVerificationKind.Execution && plan.Requirements.Single(item => item.Key == "project:C").VerificationKind == RuleVerificationKind.Behavior, "Project check kinds lost.");
Check(plan.ProjectVersion == version && plan.ProjectSelection == ProjectRuleSelection.Published && !plan.ProjectSetExplicitlyEmpty, "Version provenance lost.");
var checks = plan.Requirements.Select(item => new StageRuleCheckAssignment(item.Key, Guid.NewGuid())).ToArray();
plan.DemandExactAssignments(plan.Hash, checks.Reverse().ToArray());
void Reject(Action action)
{
    var rejected = false; try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { rejected = true; }
    Check(rejected, "Incomplete/foreign/duplicate assignment accepted.");
}
Reject(() => plan.DemandExactAssignments("foreign-plan", checks));
Reject(() => plan.DemandExactAssignments(plan.Hash, checks.Skip(1).ToArray()));
Reject(() => plan.DemandExactAssignments(plan.Hash, [.. checks, new("EXTRA", Guid.NewGuid())]));
Reject(() => plan.DemandExactAssignments(plan.Hash, checks.Select((item, index) => index == 0 ? item with { RequirementKey = "unknown:A" } : item).ToArray()));
Reject(() => plan.DemandExactAssignments(plan.Hash, checks.Select((item, index) => index == 0 ? item with { CheckId = Guid.Empty } : item).ToArray()));
Reject(() => plan.DemandExactAssignments(plan.Hash, checks.Select((item, index) => index == 0 ? item with { CheckId = checks[1].CheckId } : item).ToArray()));
Reject(() => plan.DemandExactAssignments(plan.Hash, [checks[0], checks[0], .. checks.Skip(2)]));
Reject(() => plan.DemandExactAssignments(plan.Hash, [null!, .. checks.Skip(1)]));
Reject(() => plan.DemandExactAssignments(plan.Hash, null!));
Reject(() => StageRuleCheckPlan.ForExecution(run, Guid.NewGuid()));
try { ((IList<StageRuleRequirement>)plan.Requirements)[0] = plan.Requirements[0] with { Instruction = "Overwritten" }; throw new Exception("Plan buffer was mutable."); } catch (NotSupportedException) { }
try { ((IList<RuleCollectionCitation>)plan.Requirements.Single(item => item.Key == "project:A").Citations)[0] = citation with { Quote = "y" }; throw new Exception("Plan citations were mutable."); } catch (NotSupportedException) { }
run.SetOpenCodeChat(originalExecution, "ses_plan", "http://fixture/chat"); run.BlockCurrentStage(ProcessRun.OpenCodeStageModelUnavailableError);
run.ChangeStageModel(originalExecution, run.CurrentStageResumeLogSequence, "fixture/other", "high");
Check(StageRuleCheckPlan.ForExecution(run, originalExecution).Hash == plan.Hash, "Model change changed the requirements plan.");
task.CompleteCurrentProcessStage(new(null, null, null, "Implemented", null));
var second = StageRuleCheckPlan.ForExecution(run, run.CurrentStageExecutionId!.Value);
Check(second.Requirements.Select(item => item.Key).SequenceEqual(["stage:B", "project:C", "project:B"]) && second.Requirements.Single(item => item.Key == "project:B").ScopePath == "src", "Wrong stage applicability/scope.");
task.CompleteCurrentProcessStage(new(null, null, null, "Needs another pass", "Repeat first stage"));
var repeated = StageRuleCheckPlan.ForExecution(run, run.CurrentStageExecutionId!.Value);
Check(repeated.StageId == firstStage && repeated.ExecutionNumber == 2 && repeated.Hash != plan.Hash && repeated.Requirements.Select(item => item.Key).SequenceEqual(plan.Requirements.Select(item => item.Key)), "Repeated execution did not get distinct plan identity.");
Check(StageRuleCheckPlan.ForExecution(run, originalExecution).Hash == plan.Hash, "Historical execution plan changed.");
var blank = TodoGraph.Domain.Processes.Process.Create("Empty rules", "Nothing declared"); blank.SetOpenCodeProfile("fixture/model", "Prompt", null);
ProcessRun BlankRun()
{
    var t = project.CreateTask("Empty plan fixture", []); t.StartProcess(blank); return t.CurrentProcessRun!;
}
var absent = BlankRun(); absent.PinProjectStageRules(new(absent.Id, project.Id, blank.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null, [], []));
var absentPlan = StageRuleCheckPlan.ForExecution(absent, absent.CurrentStageExecutionId!.Value); absentPlan.DemandExactAssignments(absentPlan.Hash, []);
Check(absentPlan.ProjectSelection == ProjectRuleSelection.NotPublished && absentPlan.Requirements.Count == 0 && !absentPlan.ProjectSetExplicitlyEmpty, "Absent publication treated as explicit empty approval.");
var empty = BlankRun(); empty.PinProjectStageRules(new(empty.Id, project.Id, blank.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), version, [new("AGENTS.md", ".", new string('b', 64), 1)], []));
var emptyPlan = StageRuleCheckPlan.ForExecution(empty, empty.CurrentStageExecutionId!.Value); emptyPlan.DemandExactAssignments(emptyPlan.Hash, []);
Check(emptyPlan.ProjectSelection == ProjectRuleSelection.Published && emptyPlan.ProjectSetExplicitlyEmpty && emptyPlan.Requirements.Count == 0, "Explicit empty selection lost.");
Console.WriteLine("PASS: exact stage/project union without ID/text dedup; stage applicability/provenance; unspecified own verification; immutable plan/citations; exact unique assignment coverage negatives; stable model/history hash; distinct repeat execution; legacy/absent/explicit empty.");
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
