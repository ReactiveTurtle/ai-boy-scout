using System.Text.Json;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

internal sealed class CatalogUpdate(ProcessDefinition reference, ProcessDefinition reviewed)
{
    private const string OldPlanTitle = "Артефакт изменений по слоям на базовой ветке";
    private const string PlanTitle = "План изменений по слоям";
    private static string MatchTitle(string title) => title == OldPlanTitle ? PlanTitle : title;
    private static Dictionary<string, ProcessStageDefinition> Stages(ProcessDefinition definition) =>
        definition.Blocks.Single().Stages.ToDictionary(stage => MatchTitle(stage.Title));

    public ProcessDefinition Correct(ProcessDefinition before)
    {
        var templates = Stages(reference);
        var old = Stages(before);
        var known = Stages(reviewed);
        Require(old.Keys.All(templates.ContainsKey), "Unrecognized stage: reconcile instead of overwriting.");
        Require(known.Keys.All(old.ContainsKey), "An existing stage is missing.");
        var ids = templates.Values.ToDictionary(stage => stage.Id, stage => old.GetValueOrDefault(stage.Title)?.Id ?? Guid.NewGuid());
        var stages = reference.Blocks.Single().Stages.Select(template =>
        {
            var previous = old.GetValueOrDefault(template.Title);
            var baseline = known.GetValueOrDefault(template.Title);
            var workflow = template.Workflow is not { } wf ? null : new ProcessStageWorkflow(wf.Transitions.Select(route => route with
                { TargetStageId = route.TargetStageId is { } target ? ids[target] : null }).ToArray(), wf.Fields, wf.Actions, wf.RequiresApproval);
            if (previous is null)
            {
                Require(baseline is null && template.Title.StartsWith("Согласование результата и следующего шага: ", StringComparison.Ordinal),
                    "Unexpected new stage: " + template.Title);
                var profile = old["Согласование изменений по слоям"];
                return template with { Id = ids[template.Id], Workflow = workflow, Model = profile.Model, Variant = profile.Variant };
            }
            var changed = template.Title.StartsWith("Согласование результата и следующего шага: ", StringComparison.Ordinal) ||
                template.Title.StartsWith("Локальный коммит после ", StringComparison.Ordinal);
            if (!changed) return previous; // Preserve unrelated/custom Git/GitLab instructions exactly.
            Require(previous.Instructions == baseline?.Instructions || previous.Instructions == template.Instructions,
                "Unreviewed instructions require reconciliation: " + previous.Title);
            Require(previous.CompletionCriteria == baseline?.CompletionCriteria || previous.CompletionCriteria == template.CompletionCriteria,
                "Unreviewed completion criterion: " + previous.Title);
            Require(previous.BackwardLink is null, "Custom backward link: " + previous.Title);
            Require(Json(previous.Workflow) == Json(baseline?.Workflow) || Json(previous.Workflow) == Json(workflow),
                "Unreviewed workflow requires reconciliation: " + previous.Title);
            return previous with { Title = template.Title, Instructions = template.Instructions, CompletionCriteria = template.CompletionCriteria, Workflow = workflow };
        }).ToArray();
        var previousPolicy = DocumentPolicy(before.Prompt!);
        var policy = DocumentPolicy(reference.Prompt!);
        Require(previousPolicy == DocumentPolicy(reviewed.Prompt!) || previousPolicy == policy, "Custom document policy requires reconciliation.");
        var prompt = before.Prompt!.Replace(previousPolicy, policy, StringComparison.Ordinal);
        var result = before with { Prompt = prompt, Blocks = [before.Blocks.Single() with { Stages = stages }] };
        result.ValidateBudget();
        VerifyPreserved(before, result);
        return result;
    }

    public static void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
    {
        Require(before with { Prompt = after.Prompt, Blocks = after.Blocks } == after, "Process settings changed.");
        Require(before.Blocks.Single().Id == after.Blocks.Single().Id, "Block ID changed.");
        Require(before.Blocks.Single().Stages.Count == after.Blocks.Single().Stages.Count, "Stage count changed.");
        Require(before.Blocks.Single().Stages.Select(stage => stage.Id).SequenceEqual(after.Blocks.Single().Stages.Select(stage => stage.Id)), "Stage order changed.");
        var current = after.Blocks.Single().Stages.ToDictionary(stage => stage.Id);
        foreach (var old in before.Blocks.Single().Stages)
        {
            var stage = current[old.Id];
            if (!old.Title.StartsWith("Согласование результата и следующего шага: ", StringComparison.Ordinal) &&
                !old.Title.StartsWith("Локальный коммит после ", StringComparison.Ordinal))
                Require(Json(stage) == Json(old), "Unrelated stage changed: " + old.Title);
            Require(stage.Model == old.Model && stage.Variant == old.Variant && stage.Role == old.Role && stage.BackwardLink == old.BackwardLink,
                "An existing profile/role/backward link changed: " + old.Title);
            Require(stage.Id == old.Id && stage.Title == old.Title, "Stage identity changed.");
            Require(Json(stage.Workflow?.Transitions.Select(route => route with { Label = "" })) ==
                Json(old.Workflow?.Transitions.Select(route => route with { Label = "" })), "Graph routes changed: " + old.Title);
        }
        Require(before.Prompt!.Replace(DocumentPolicy(before.Prompt), "<document-policy>", StringComparison.Ordinal) ==
            after.Prompt!.Replace(DocumentPolicy(after.Prompt), "<document-policy>", StringComparison.Ordinal), "Global custom instructions changed.");
    }

    private static string DocumentPolicy(string prompt)
    {
        var start = prompt.IndexOf("Локальный цикл каждого слоя:", StringComparison.Ordinal);
        var end = prompt.IndexOf("\n\nПереданные замечания", StringComparison.Ordinal);
        Require(start >= 0 && end > start, "Unknown policy boundaries.");
        return prompt[start..end];
    }
    private static string Json(object? value) => JsonSerializer.Serialize(value);
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
