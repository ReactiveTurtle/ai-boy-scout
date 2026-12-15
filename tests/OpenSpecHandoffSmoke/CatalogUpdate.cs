using System.Text.Json;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

internal static class CatalogUpdate
{
    private const string Hybrid = "Hybrid OpenSpec:";
    private const string Unsupported = "Required Hybrid OpenSpec: before a modifying stage, pass verified mode/change/root/store through the actual supported execution-context contract; invent no fields/APIs/writes. Save the verified binding in OpenSpecContext.md (Supporting), using normal artifact versioning; a document alone proves no execution-context delivery. On receipt/resume verify delivery, availability, task ownership in that root/store and currency against OpenSpecContext.md and current snapshots before edits/apply. Ambiguous binding: specific userPrompt via general Inbox. Missing/unverifiable transfer contract: report the exact infrastructure blocker and checked access/contracts, not a request for the user to name an API; prose is no repair. Either blocker: passed:false, transitionId:null, no edits/apply. “Use change” without its ID is insufficient; changes:[]/root.source=nearest proves no absence in another store. No replacement change, nearest-store selection or automatic disable; preserve grants/approvals.";

    public static ProcessDefinition Correct(ProcessDefinition source)
    {
        var template = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
        var instructions = template.Blocks.SelectMany(block => block.Stages).First(stage => stage.Instructions.Contains(Hybrid)).Instructions;
        var start = instructions.IndexOf("Binding handoff", StringComparison.Ordinal);
        var policy = instructions[start..instructions.IndexOf("\n\n", start, StringComparison.Ordinal)];
        var result = source with { Blocks = source.Blocks.Select(block => block with
        {
            Stages = block.Stages.Select(stage => stage with { Instructions = ReplacePolicy(stage.Instructions, policy) }).ToArray(),
        }).ToArray() };
        result.ValidateBudget();
        return result;
    }

    private static string ReplacePolicy(string text, string policy)
    {
        if (!text.Contains("Required Hybrid OpenSpec:", StringComparison.Ordinal)) return text;
        var paragraphs = text.Split("\n\n", StringSplitOptions.None);
        if (paragraphs.Count(item => item.StartsWith("Required Hybrid OpenSpec:", StringComparison.Ordinal)) != 1 ||
            !paragraphs.Contains(Unsupported, StringComparer.Ordinal))
            throw new InvalidOperationException("The reviewed unsupported contract changed; inspect before a catalog write.");
        return string.Join("\n\n", paragraphs.Select(item => item == Unsupported ? policy : item));
    }

    public static void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
    {
        foreach (var block in before.Blocks)
        foreach (var stage in block.Stages)
        {
            var updated = after.Blocks.Single(item => item.Id == block.Id).Stages.Single(item => item.Id == stage.Id);
            if (JsonSerializer.Serialize(stage with { Instructions = updated.Instructions }) != JsonSerializer.Serialize(updated))
                throw new InvalidOperationException("Stage identity/profile/workflow changed.");
        }
        if (JsonSerializer.Serialize(before with { Blocks = after.Blocks }) != JsonSerializer.Serialize(after))
            throw new InvalidOperationException("Process metadata changed.");
    }
}
