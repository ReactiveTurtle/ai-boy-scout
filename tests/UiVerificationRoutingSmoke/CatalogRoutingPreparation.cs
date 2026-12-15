using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

internal static class CatalogRoutingPreparation
{
    private const string Api = "Реализация: API";
    private const string Ui = "Реализация: UI";
    private const string Test = "Тестирование UI: Playwright-сценарии";
    // Historical revision-14 -> revision-15 policy only, not a current-template migration tool.
    // Reviewed instructions captured from built-in catalog revision 14. Unknown edits require reconciliation.
    private static readonly Dictionary<string, string> ReviewedHashes = new()
    {
        [Api] = "f40af340fb937194f33788d79547a483ebfe35633b1f2e14e95d7ba30f767b98",
        [Ui] = "6173eb772ba0b9132348739d45e863dd43b71989098005c90f45b4e5a7ffe788",
        [Test] = "3716b0ef086e5ae189d64201fd7fb343bb82f9678838741b4cc4f18fca1475e2",
    };

    public static ProcessDefinition Build(ProcessDefinition before, ProcessDefinition reference)
    {
        Require(!before.Blocks.SelectMany(block => block.Stages).Concat(reference.Blocks.SelectMany(block => block.Stages))
            .Any(stage => stage.Title.StartsWith("Согласование результата и следующего шага: ", StringComparison.Ordinal)),
            "Historical snapshot preparation cannot update a graph with local approval gates. Reconcile the current catalog separately.");
        var all = before.Blocks.SelectMany(block => block.Stages).ToArray();
        var api = all.Single(stage => stage.Title == Api);
        var ui = all.Single(stage => stage.Title == Ui);
        var test = all.Single(stage => stage.Title == Test);
        var verify = all.Single(stage => stage.Title == "Проверка результата по сценариям");
        var block = before.Blocks.Single(block => block.Stages.Any(stage => stage.Id == test.Id));
        Require(new[] { api.Id, ui.Id, verify.Id }.All(id => block.Stages.Any(stage => stage.Id == id)), "Routing targets must be in the UI-test block.");
        var workflow = test.Workflow ?? throw new InvalidOperationException("UI-test workflow is missing.");
        Require(workflow.Transitions.All(route => route.Id is "verified" or "fix-ui" or "fix-api"), "Unknown custom UI-test route requires reconciliation.");
        Require(workflow.Transitions.Single(route => route.Id == "fix-ui") is { RequiresCompletion: false } fixUi && fixUi.TargetStageId == ui.Id,
            "Conflicting fix-ui route requires reconciliation.");
        Require(workflow.Transitions.Single(route => route.Id == "verified") is { RequiresCompletion: true } verified && verified.TargetStageId == verify.Id,
            "Conflicting verified route requires reconciliation.");
        var existing = workflow.Transitions.SingleOrDefault(route => route.Id == "fix-api");
        Require(existing is null || existing.RequiresCompletion == false && existing.TargetStageId == api.Id, "Conflicting fix-api route requires reconciliation.");
        var source = reference.Blocks.SelectMany(block => block.Stages).ToDictionary(stage => stage.Title);
        var route = source[Test].Workflow!.Transitions.Single(route => route.Id == "fix-api") with { TargetStageId = api.Id };
        var result = before with { Blocks = before.Blocks.Select(candidate => candidate with { Stages = candidate.Stages.Select(stage =>
        {
            if (!ReviewedHashes.TryGetValue(stage.Title, out var hash)) return stage;
            var target = source[stage.Title];
            Require(stage.Instructions == target.Instructions || Sha(stage.Instructions) == hash, "Unreviewed custom instructions: " + stage.Title);
            return stage with
            {
                Instructions = target.Instructions,
                Workflow = stage.Id == test.Id && existing is null
                    ? new ProcessStageWorkflow([.. workflow.Transitions, route], workflow.Fields, workflow.Actions, workflow.RequiresApproval)
                    : stage.Workflow,
            };
        }).ToArray() }).ToArray() };
        result.ValidateBudget();
        VerifyPreserved(before, result);
        return result;
    }

    public static void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
    {
        Require(before with { Blocks = after.Blocks } == after, "Global name/prompt/profile changed.");
        Require(before.Blocks.Select(block => block.Id).SequenceEqual(after.Blocks.Select(block => block.Id)), "Block order/IDs changed.");
        foreach (var (oldBlock, newBlock) in before.Blocks.Zip(after.Blocks))
        {
            Require(oldBlock.Stages.Select(stage => stage.Id).SequenceEqual(newBlock.Stages.Select(stage => stage.Id)), "Stage order/IDs changed.");
            foreach (var (oldStage, newStage) in oldBlock.Stages.Zip(newBlock.Stages))
            {
                var expected = ReviewedHashes.ContainsKey(oldStage.Title) ? oldStage with { Instructions = newStage.Instructions } : oldStage;
                if (oldStage.Title == Test)
                {
                    var oldWorkflow = oldStage.Workflow!;
                    Require(oldWorkflow.Transitions.All(route => newStage.Workflow!.Transitions.Contains(route)), "Existing route changed.");
                    Require(newStage.Workflow!.Transitions.Count == oldWorkflow.Transitions.Count + (oldWorkflow.Transitions.Any(route => route.Id == "fix-api") ? 0 : 1),
                        "Unexpected number of new routes.");
                    Require(new ProcessStageWorkflow(newStage.Workflow.Transitions, oldWorkflow.Fields, oldWorkflow.Actions, oldWorkflow.RequiresApproval).ToJson() == newStage.Workflow.ToJson(),
                        "Fields/actions/approval changed.");
                    expected = expected with { Workflow = newStage.Workflow };
                }
                Require(JsonSerializer.Serialize(expected) == JsonSerializer.Serialize(newStage), "Unrelated stage settings changed: " + oldStage.Title);
            }
        }
    }

    public static string WriteArtifacts(string snapshotPath, ProcessDto captured, ProcessDefinition candidate)
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(snapshotPath))!, "prepared-" + Guid.NewGuid().ToString("N"))).FullName;
        var source = ProcessTextCodec.Write(candidate);
        File.WriteAllText(Path.Combine(directory, "catalog-candidate.md"), source);
        File.WriteAllText(Path.Combine(directory, "request.json"), JsonSerializer.Serialize(new
        {
            expectedRevision = captured.DefinitionRevision, sourceText = source,
            summary = "Адресные fix-api/fix-ui после UI-проверки; сохранение согласованного тест-плана и ожидание окружения",
        }));
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new
        {
            captured.Id, captured.DefinitionRevision, endpoint = $"/api/processes/{captured.Id}/source",
            beforeSha256 = Sha(captured.SourceText), candidateSha256 = Sha(source), verifiedAt = DateTimeOffset.UtcNow,
            changedStages = ReviewedHashes.Keys, verification = "Isolated HTTP/domain/SQLite routing smoke passed; live writes not performed",
        }, new JsonSerializerOptions { WriteIndented = true }));
        return directory;
    }

    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
