using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class DomainChecks
{
    public static void Run()
    {
        var process = Definition.Create("Start checks", "First instructions");
        process.SetOpenCodeProfile("fixture/model", "Common instructions", null);
        var first = process.Blocks[0].Stages[0];
        var second = process.Blocks[0].AddStage("Review", "Review instructions");
        var third = process.Blocks[0].AddStage("Finish", "Finish instructions");
        var other = process.AddBlock("Other block instructions");
        var legacy = process.CaptureSnapshot();
        Check(legacy.StartStageId == first.Id, "Missing start must retain first stage");
        var before = ProcessDefinition.From(process);
        Check(!ProcessTextCodec.Write(before).Contains("startStageId"), "Legacy text changed");
        var binding = RuleReviewProcessBoundary.Bind(legacy, second.Id);
        process.ApplyDefinition(before with { StartStageId = other.Stages[0].Id });
        var snapshot = process.CaptureSnapshot();
        Check(snapshot.StartStageId == other.Stages[0].Id && !snapshot.HasSameDefinition(legacy), "Start missing from snapshot/equality");
        Check(!RuleReviewProcessBoundary.Matches(binding, snapshot), "Review binding silently ignores changed entry point");
        var text = ProcessTextCodec.Write(process);
        Check(ProcessTextCodec.Read(text).StartStageId == other.Stages[0].Id, "Canonical text lost start");
        Check(ProcessTextCodec.Write(before) == ProcessTextCodec.Write(ProcessDefinition.From(process) with { StartStageId = null }), "Choosing start changed order/links/content");
        var project = Project.Create("start", Path.GetFullPath("artifacts"));
        var task = project.CreateTask("Cross-block start", []); task.StartProcess(process);
        Check(task.CurrentProcessRun!.CurrentStageId == other.Stages[0].Id && task.CurrentProcessRun.CurrentBlockId == other.Id, "New run ignored cross-block start");
        var invalid = ProcessDefinition.From(process) with { StartStageId = Guid.NewGuid() };
        try { process.ApplyDefinition(invalid); throw new Exception("Invalid start accepted"); } catch (ArgumentException) { }
        Check(ProcessTextCodec.Write(process) == text, "Invalid start partially changed definition");
        try { process.RemoveBlock(other.Id); throw new Exception("Start block removed"); } catch (InvalidOperationException) { }
        var restored = ProcessSnapshot.Rehydrate(snapshot.ProcessId, snapshot.Name, snapshot.Blocks, snapshot.StageSnapshots, snapshot.DefinitionRevision, snapshot.StartStageId);
        Check(snapshot.HasSameDefinition(restored), "Snapshot roundtrip lost start");
        Check(legacy.StartStageId == first.Id, "Old snapshot changed");
        Console.WriteLine("PASS: legacy default, explicit cross-block start, immutable snapshots/equality, source roundtrip, invalid ID/block deletion and review binding.");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
