using System.Text.Json;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Infrastructure.Persistence;

public static class ProcessTemplateLoader
{
    public static Process CreateDefault() => Create(true);
    public static Process CreateEditable() => Create(false);

    private static Process Create(bool isDefault)
    {
        var template = ReadTemplate();
        if (!template.StageProfiles.Keys.ToHashSet().SetEquals(template.Stages.Select(stage => stage.Key)))
            throw new InvalidOperationException("Every standard Stage must have exactly one model/reasoning profile.");
        var process = Process.Create(template.Name, template.Stages[0].Instructions);
        if (isDefault) process.MarkAsDefault();
        process.SetInitialPrompt(template.Prompt + "\n\n" + template.DocumentInstructions + "\n\n" + template.ReviewInstructions);
        var block = process.Blocks[0];
        block.UpdateStageTitle(block.Stages[0].Id, template.Stages[0].Title);
        foreach (var stage in template.Stages.Skip(1)) block.AddStage(stage.Title, stage.Instructions);
        var ids = template.Stages.Select((stage, index) => (stage.Key, Id: block.Stages[index].Id)).ToDictionary(item => item.Key, item => item.Id);
        foreach (var stage in template.Stages)
        {
            if (stage.OpenSpecInstructions is { } instructions)
                block.UpdateStageInstructions(ids[stage.Key], stage.Instructions + "\n\n" + template.OpenSpecInstructions + "\n\n" + instructions);
            var profile = template.StageProfiles[stage.Key];
            block.SetStageOpenCodeProfileOverride(ids[stage.Key], profile.Model, profile.Variant);
            if (stage.BackwardTarget is not null) block.SetBackwardLink(ids[stage.Key], ids[stage.BackwardTarget], stage.MaxRepeats);
            var workflow = stage.Workflow;
            block.ConfigureStageBehavior(ids[stage.Key], stage.CompletionCriteria, workflow is null ? null : new ProcessStageWorkflow(
                workflow.Transitions.Select(route => new StageTransition(route.Id, route.Label,
                    route.Target is null ? null : ids[route.Target], route.RequiresCompletion)).ToArray(),
                workflow.Fields, workflow.Actions, workflow.RequiresApproval));
        }
        return process;
    }

    internal static (string Title, string Instructions) StageText(string key)
    {
        var template = ReadTemplate();
        var stage = template.Stages.Single(item => item.Key == key);
        return (stage.Title, stage.Instructions + (stage.OpenSpecInstructions is { } instructions
            ? "\n\n" + template.OpenSpecInstructions + "\n\n" + instructions : ""));
    }

    private static Template ReadTemplate()
    {
        using var stream = typeof(ProcessTemplateLoader).Assembly.GetManifestResourceStream(
            "TodoGraph.Infrastructure.Persistence.Templates.default-development.json")
            ?? throw new InvalidOperationException("The default process template is missing.");
        return JsonSerializer.Deserialize<Template>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("The default process template is invalid.");
    }

    private sealed record Template(string Name, string Prompt, string DocumentInstructions, string ReviewInstructions, string OpenSpecInstructions, Stage[] Stages,
        IReadOnlyDictionary<string, StageProfile> StageProfiles);
    private sealed record StageProfile(string Model, string Variant);
    private sealed record Stage(string Key, string Title, string Instructions, string? BackwardTarget, int MaxRepeats,
        string? CompletionCriteria, TemplateWorkflow? Workflow, string? OpenSpecInstructions);
    private sealed record TemplateWorkflow(IReadOnlyList<TemplateTransition> Transitions, IReadOnlyList<StageInputField> Fields,
        IReadOnlyList<StageUserAction> Actions, bool RequiresApproval);
    private sealed record TemplateTransition(string Id, string Label, string? Target, bool RequiresCompletion);
}
