using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using Definition = TodoGraph.Domain.Processes.Process;

internal sealed class Scenario
{
    public static readonly string[] Layers = ["Domain", "Application", "Infrastructure", "API", "UI"];
    public const string Worktree = "Создание worktree после согласования";
    public static string LegacyTitle(string title) => title == "Готовность worktree к реализации" ? Worktree : title;
    public const string Sync = "Общая синхронизация базы после реализации";
    public const string Compatibility = "Совместимость реализации с обновлённой базой";
    public const string Verify = "Проверка результата по сценариям";
    public const string Review = "Внутреннее ревью результата";
    public const string UiTests = "Тестирование UI: Playwright-сценарии";
    public static string Implementation(string layer) => "Реализация: " + layer;
    public static string Approval(string layer) => "Согласование результата и следующего шага: " + layer;
    public static string Commit(string layer) => "Локальный коммит после " + layer;

    private readonly Project project;
    private readonly ProjectTask task;
    private readonly IServiceProvider? services;
    private readonly Dictionary<Guid, string> titles;
    private bool stored;
    public ProcessRun Run => task.CurrentProcessRun!;
    public ProcessStageSnapshot Current => Run.CurrentStageSnapshot!;
    public string[] History => Run.StageExecutions.Select(execution => titles[execution.StageId]).ToArray();
    public IReadOnlyList<Guid> Versions => Run.LatestMarkdownArtifactIds();
    public object UiPayload => new { Project = ProjectDto.From(project), Task = ProjectTaskDto.From(project.Id, task), Run = ProcessRunDto.From(task.Id, task, Run) };

    public Scenario(ProcessDefinition definition, string root, IServiceProvider? services)
    {
        var process = Definition.Create("Local cycle fixture", "Initial"); process.ApplyDefinition(definition);
        if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
        project = Project.Create("Local cycles", root); task = project.CreateTask("Route evidence", []); task.StartProcess(process);
        titles = definition.Blocks.SelectMany(block => block.Stages).ToDictionary(stage => stage.Id, stage => LegacyTitle(stage.Title));
        this.services = services;
    }

    public void Move(string? route, bool passed = true, string? question = null, IReadOnlyList<ProcessArtifactResult>? documents = null) =>
        task.CompleteCurrentProcessStage(new(null, null, question, "Scripted route/criterion evidence", null)
            { Decision = new(passed, "Scripted criterion evidence", route), Artifacts = documents ?? [] });

    public ProcessArtifactResult Evidence(string body)
    {
        var current = Run.Artifacts.SingleOrDefault(artifact => Versions.Contains(artifact.Id) && artifact.DocumentType == ArtifactDocumentType.EngineeringDecisions);
        return new("Implementation.md", body, current?.Id) { DocumentType = ArtifactDocumentType.EngineeringDecisions };
    }

    public void Wait(IReadOnlyList<ProcessArtifactResult>? documents = null) => Move(null, false, "Согласуете результат и описанные изменения решения? Дальнейшую работу определю по плану и зависимостям.", documents);
    public void Submit(string action, IReadOnlyList<Guid> versions) => Run.SubmitStageAction(Run.CurrentStageExecutionId!.Value,
        Run.PendingInteractionId!.Value, action, new Dictionary<string, string>(), versions);
    public void Approve(string action) { Wait(); Submit(action, Versions); }
    public void Comment(string text) => task.SubmitProcessUserResponse(text);

    public void ReachWorktree()
    {
        for (var step = 0; LegacyTitle(Current.Title!) != Worktree && step < 20; step++)
        {
            if (Current.Workflow?.RequiresApproval == true) Approve("approve");
            Move(Current.Workflow?.Transitions.First(route => route.RequiresCompletion == true).Id);
        }
        Expect(Worktree);
    }
    public void StartLayer(string layer) { ReachWorktree(); Move(layer.ToLowerInvariant()); Expect(Implementation(layer)); }
    public void Expect(string title) => Check(LegacyTitle(Current.Title!) == title, $"Expected {title}; current {Current.Title}");

    public void CompleteLayer(string layer, string next)
    {
        Expect(Implementation(layer));
        Move("review", documents: [Evidence($"# Facts\n{layer}: verified fixture result; next={next}")]);
        Expect(Approval(layer)); Reject(() => Move("commit"));
        Approve("approve"); Move("commit"); Expect(Commit(layer)); Move(next);
    }

    public async Task RoundTrip()
    {
        if (services is null) return;
        if (!stored)
        {
            await using var initial = services.CreateAsyncScope();
            await initial.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default); stored = true;
        }
        var expected = State();
        await using (var write = services.CreateAsyncScope())
            await write.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, Run, default);
        await using (var read = services.CreateAsyncScope())
            task.RestoreProcessRun((await read.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!);
        Check(expected == State(), "Persistence lost snapshot, approval, documents, pending interaction or history.");
    }

    public void Reject(Action action)
    {
        var state = State(); var rejected = false;
        try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { rejected = true; }
        Check(rejected && state == State(), "Invalid action accepted or rejection mutated state at " + Current.Title);
    }
    private string State() => JsonSerializer.Serialize(new { Run.Snapshot, Run.Status, Run.CurrentStageExecutionId, Run.PendingInteractionId,
        Run.CurrentUserPrompt, Run.PendingUserResponse, Run.LastUserAction, Run.TaskLog, Run.StageExecutions,
        Artifacts = Run.Artifacts.Select(item => new { item.Id, item.Name, item.Content, item.SourceArtifactId, item.DocumentType }) });
    public static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
