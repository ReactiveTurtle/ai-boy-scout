using System.Text.Json;
using TodoGraph.Domain.Processes;

internal sealed class CatalogUpdate(string repository)
{
    public const string EarlyTitle = "Подготовка worktree для планирования";
    public const string ReadyTitle = "Готовность worktree к реализации";
    public const string OldReadyTitle = "Создание worktree после согласования";
    private readonly JsonDocument template = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository,
        "src/TodoGraph.Infrastructure/Persistence/Templates/default-development.json")));

    public ProcessDefinition Correct(ProcessDefinition before)
    {
        var common = template.RootElement.GetProperty("openSpecInstructions").GetString()!;
        var sources = template.RootElement.GetProperty("stages").EnumerateArray().ToDictionary(stage => stage.GetProperty("key").GetString()!);
        var block = before.Blocks.Single();
        if (block.Stages.Any(stage => stage.Title == EarlyTitle && stage.Instructions.Contains(common, StringComparison.Ordinal)))
        {
            Check(block.Stages.Count(stage => stage.Title == EarlyTitle) == 1 && block.Stages.Count(stage => stage.Title == ReadyTitle) == 1,
                "Partly applied OpenSpec policy; reconcile instead of repeating.");
            return before;
        }
        Check(block.Stages.All(stage => !stage.Instructions.Contains("Hybrid OpenSpec:", StringComparison.Ordinal) && stage.Title != EarlyTitle),
            "Different/partial OpenSpec integration; reconcile first.");
        var ready = block.Stages.Single(stage => stage.Title == OldReadyTitle);
        const string timing = "Only here, after entering this stage and verifying recorded approve of the current plan/related versions, create/diagnose worktree or carry settings. Otherwise wait: passed:false, transitionId:null. Do not reapprove an unchanged approved plan.";
        Check(ready.Instructions.StartsWith(timing, StringComparison.Ordinal) && ready.Instructions.Contains("never create earlier.", StringComparison.Ordinal),
            "The reviewed worktree policy changed; inspect rather than overwriting it.");
        // Move the complete reviewed carry/privacy/failure policy to early preparation, changing only its timing.
        var earlyCarry = ready.Instructions.Replace(timing,
            "Only in this early preparation stage, after verifying the confirmed task/immediate-base SHA in Baseline.md, create/diagnose the task worktree or carry settings. No implementation before recorded plan approval.", StringComparison.Ordinal)
            .Replace("never create earlier.", "create before planning, but edit only OpenSpec planning files until plan approval.", StringComparison.Ordinal);
        var earlySource = sources["planning-worktree"];
        var early = new ProcessStageDefinition(Guid.NewGuid(), EarlyTitle,
            earlyCarry + "\n\n" + earlySource.GetProperty("instructions").GetString() + "\n\n" + common
                + "\n\n" + earlySource.GetProperty("openSpecInstructions").GetString(),
            earlySource.GetProperty("completionCriteria").GetString(), ready.Model, ready.Variant,
            ProcessStageRole.Standard, null, null);
        var byTitle = sources.Values.Where(source => source.GetProperty("key").GetString() != "planning-worktree")
            .ToDictionary(source => source.GetProperty("title").GetString()!);
        var stages = new List<ProcessStageDefinition>();
        foreach (var old in block.Stages)
        {
            if (old.Id == ready.Id)
            {
                var source = sources["worktree"];
                stages.Add(old with { Title = ReadyTitle, Instructions = source.GetProperty("instructions").GetString()!
                    + "\n\n" + common + "\n\n" + source.GetProperty("openSpecInstructions").GetString() });
                continue;
            }
            Check(byTitle.TryGetValue(old.Title, out var target), "Unrecognized stage: " + old.Title);
            var instructions = old.Instructions;
            if (old.Title == "Обсуждение требований и решения на базовой ветке")
                instructions = ReplaceRequired(instructions, "из Baseline.md до создания нового worktree.",
                    "из Baseline.md в уже подготовленном worktree, без изменений кода.");
            if (old.Title == "План изменений по слоям")
                instructions = ReplaceRequired(instructions, "на подтверждённом SHA до нового worktree:",
                    "на подтверждённом SHA в существующем worktree:");
            if (target.TryGetProperty("openSpecInstructions", out var addition)) instructions += "\n\n" + common + "\n\n" + addition.GetString();
            stages.Add(old with { Instructions = instructions });
            if (old.Title == "Задача, базовая ветка и цепочка MR") stages.Add(early);
        }
        Check(stages.Count == block.Stages.Count + 1 && stages[1].Id == early.Id, "Early preparation must follow the baseline stage.");
        var result = before with { Blocks = [block with { Stages = stages }] };
        foreach (var stage in stages.Where(stage => ProcessDefinition.InstructionBytes(result.Prompt, stage) > ProcessDefinition.InstructionBudgetBytes))
            Console.WriteLine($"Instruction budget: {stage.Title}: {ProcessDefinition.InstructionBytes(result.Prompt, stage)} / {ProcessDefinition.InstructionBudgetBytes} bytes.");
        result.ValidateBudget();
        foreach (var old in block.Stages)
        {
            var current = result.Blocks.Single().Stages.Single(stage => stage.Id == old.Id);
            Check(JsonSerializer.Serialize(old with { Title = current.Title, Instructions = current.Instructions }) == JsonSerializer.Serialize(current),
                "Existing profile/workflow/criterion/identity changed: " + old.Title);
            if (old.Id != ready.Id && byTitle[old.Title].TryGetProperty("openSpecInstructions", out var addition))
                Check(current.Instructions.EndsWith(addition.GetString()!, StringComparison.Ordinal), "Stage integration missing: " + old.Title);
        }
        Check(early.Instructions.Contains(ready.Instructions[(ready.Instructions.IndexOf("\n\n", StringComparison.Ordinal))..], StringComparison.Ordinal),
            "A reviewed carry/privacy rule was lost.");
        return result;
    }

    private static string ReplaceRequired(string value, string old, string replacement)
    {
        Check(value.Contains(old, StringComparison.Ordinal), "Expected timing phrase changed: " + old);
        return value.Replace(old, replacement, StringComparison.Ordinal);
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
