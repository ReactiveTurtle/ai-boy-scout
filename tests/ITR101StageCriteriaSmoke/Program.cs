using System.Security.Cryptography;
using System.Text;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;

const string instructions = "Inspect the task";
const string model = "test/model";
const string prompt = "Base prompt";
const string title = "Discuss task";
const string criteria = "Пользователь подтвердил актуальный артефакт.\nНеизвестные термины объяснены.";

var process = Process.Create("Discussion", instructions);
process.SetOpenCodeProfile(model, prompt, null);
var block = process.Blocks.Single();
var stage = block.Stages.Single();
block.UpdateStageTitle(stage.Id, title);
var unconfigured = process.CaptureSnapshot();
Check(stage.CompletionCriteria is null && unconfigured.StageSnapshots.Single().CompletionCriteria is null,
    "An unconfigured Stage acquired an implicit completion rule.");
var historicalNamedHash = Hash("""{"model":"test/model","variant":null,"title":"Discuss task","basePrompt":"Base prompt","instructions":"Inspect the task","backwardLink":null}""");
Check(unconfigured.StageSnapshots.Single().Hash == historicalNamedHash, "An unconfigured Stage changed its pre-criteria hash.");

block.UpdateStageCompletionCriteria(stage.Id, "  " + criteria + "\n ");
Check(stage.CompletionCriteria == criteria && stage.Instructions == instructions, "Criteria were merged into instructions or incorrectly normalized.");
var withCriteria = process.CaptureSnapshot();
Check(!unconfigured.HasSameDefinition(withCriteria) && withCriteria.StageSnapshots.Single().CompletionCriteria == criteria,
    "Criteria did not participate in snapshot definition identity.");
Check(withCriteria.HasSameDefinition(process.CaptureSnapshot()), "Repeated capture changed an unchanged criterion's identity.");

var project = Project.Create("Domain fixture", Path.GetFullPath("."));
var task = project.CreateTask("Discuss before creating a worktree", []);
task.StartProcess(process);
var startedSnapshot = task.CurrentProcessRun!.Snapshot;
var startedStage = startedSnapshot.StageSnapshots.Single();
block.UpdateStageCompletionCriteria(stage.Id, "Another human-approved condition");
var nextTask = project.CreateTask("New discussion", []);
nextTask.StartProcess(process);
Check(startedStage.CompletionCriteria == criteria && !startedSnapshot.HasSameDefinition(nextTask.CurrentProcessRun!.Snapshot),
    "A catalog edit changed an existing execution's completion criterion or was ignored by a new execution.");

var restoredStage = Restore(startedStage, criteria);
var restoredProcess = ProcessSnapshot.Rehydrate(startedSnapshot.ProcessId, startedSnapshot.Name,
    startedSnapshot.Blocks, [restoredStage]);
Check(restoredStage.CompletionCriteria == criteria && restoredProcess.HasSameDefinition(startedSnapshot),
    "Reconstruction lost the criterion or changed snapshot identity.");
Reject(() => Restore(startedStage, "Tampered criterion"), "A modified criterion passed snapshot integrity validation.");
Reject(() => Restore(startedStage, null), "Removing a criterion passed snapshot integrity validation.");
Reject(() => Restore(unconfigured.StageSnapshots.Single(), criteria), "Adding a criterion retained an old content hash.");
Reject(() => Restore(startedStage, " \r\n "), "A whitespace-only reconstructed criterion was accepted.");
Reject(() => block.UpdateStageCompletionCriteria(stage.Id, " \r\n "), "A whitespace-only criterion was accepted.");
Reject(() => block.UpdateStageCompletionCriteria(stage.Id, ""), "An empty criterion was accepted.");
Check(stage.CompletionCriteria == "Another human-approved condition", "Rejected input changed Stage state.");
Reject(() => block.UpdateStageCompletionCriteria(Guid.NewGuid(), criteria), "An unknown Stage was updated.");

block.UpdateStageCompletionCriteria(stage.Id, null);
Check(stage.CompletionCriteria is null && process.CaptureSnapshot().HasSameDefinition(unconfigured),
    "Explicitly clearing the criterion did not restore the original behavior/hash.");
Check(startedStage.CompletionCriteria == criteria, "Clearing the catalog criterion changed an existing run snapshot.");

var second = block.AddStage(title, instructions);
block.UpdateStageCompletionCriteria(stage.Id, criteria);
block.UpdateStageCompletionCriteria(second.Id, criteria);
Check(process.CaptureSnapshot().StageSnapshots.Count == 1, "Identical Stage behavior was not deduplicated.");
block.UpdateStageCompletionCriteria(second.Id, "A different completion condition");
Check(process.CaptureSnapshot().StageSnapshots.Count == 2, "Different completion criteria shared one snapshot content record.");

// Pre-criteria wire-format fixtures: absence of a new field must preserve every historical hash shape.
var fixtures = new (string Content, string? Model, string? Prompt, string? Variant, string? Title, ProcessStageRole Role)[]
{
    ("""{"instructions":"Inspect the task","backwardLink":null}""", null, null, null, null, ProcessStageRole.Standard),
    ("""{"model":"test/model","basePrompt":"Base prompt","instructions":"Inspect the task","backwardLink":null}""", model, prompt, null, null, ProcessStageRole.Standard),
    ("""{"model":"test/model","basePrompt":"Base prompt","instructions":"Inspect the task","backwardLink":null,"role":"WorktreeSetup"}""", model, prompt, null, null, ProcessStageRole.WorktreeSetup),
    ("""{"model":"test/model","variant":"high","basePrompt":"Base prompt","instructions":"Inspect the task","backwardLink":null}""", model, prompt, "high", null, ProcessStageRole.Standard),
    ("""{"model":"test/model","variant":"high","basePrompt":"Base prompt","instructions":"Inspect the task","backwardLink":null,"role":"WorktreeSetup"}""", model, prompt, "high", null, ProcessStageRole.WorktreeSetup),
    ("""{"model":"test/model","variant":null,"title":"Discuss task","basePrompt":"Base prompt","instructions":"Inspect the task","backwardLink":null}""", model, prompt, null, title, ProcessStageRole.Standard),
    ("""{"model":"test/model","variant":"high","title":"Discuss task","basePrompt":"Base prompt","instructions":"Inspect the task","backwardLink":null,"role":"WorktreeSetup"}""", model, prompt, "high", title, ProcessStageRole.WorktreeSetup),
};
foreach (var fixture in fixtures)
{
    var hash = Hash(fixture.Content);
    var historical = ProcessStageSnapshot.Rehydrate(hash, fixture.Model, fixture.Prompt, instructions, null,
        fixture.Role, fixture.Variant, fixture.Title);
    Check(historical.Hash == hash && historical.CompletionCriteria is null, "A historical snapshot no longer rehydrates unchanged.");
}

var target = block.Stages[0];
block.SetBackwardLink(second.Id, target.Id, 3);
var linked = process.CaptureSnapshot().StageSnapshots.Single(item => item.BackwardLink is not null);
var restoredLinked = Restore(linked, linked.CompletionCriteria);
Check(restoredLinked.BackwardLink == linked.BackwardLink, "Criteria lost a configured repeat link.");
Reject(() => ProcessStageSnapshot.Rehydrate(linked.Hash, linked.Model, linked.BasePrompt, linked.Instructions,
    new ProcessStageBackwardLink(target.Id, 4), linked.Role, linked.Variant, linked.Title, linked.CompletionCriteria),
    "A modified repeat limit passed criterion-bearing snapshot integrity validation.");

Console.WriteLine("PASS: Domain operations validate/clear multiline completion criteria; real task starts capture immutable criteria, hash changes detect edits/tampering, deduplication distinguishes criteria, backward links survive, and all seven historical hash formats remain readable.");

static ProcessStageSnapshot Restore(ProcessStageSnapshot snapshot, string? criterion) =>
    ProcessStageSnapshot.Rehydrate(snapshot.Hash, snapshot.Model, snapshot.BasePrompt, snapshot.Instructions,
        snapshot.BackwardLink, snapshot.Role, snapshot.Variant, snapshot.Title, criterion);
static string Hash(string historicalContent) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(historicalContent))).ToLowerInvariant();
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static void Reject(Action action, string message)
{
    try { action(); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException(message);
}
