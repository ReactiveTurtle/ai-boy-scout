using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class CanvasEditingChecks
{
    public static async Task RunAsync(IServiceProvider services, string api, string output, string? ui)
    {
        Guid processId, projectId, oldTaskId, sourceId, nextId, reworkId;
        string oldSnapshot;
        await using (var scope = services.CreateAsyncScope())
        {
            var process = Definition.Create("Canvas conditional conversion", "Review the exact current result"); processId = process.Id;
            process.SetOpenCodeProfile("fixture/model", "Keep independent conditions", null);
            var block = process.Blocks[0]; sourceId = block.Stages[0].Id;
            block.UpdateStageTitle(sourceId, "Проверка результата");
            nextId = block.AddStage("Передача результата", "Proceed after its required approval").Id;
            reworkId = block.AddStage("Незавершённая работа", "Complete the remaining bounded work").Id;
            block.ConfigureStageBehavior(sourceId, "Прежний общий критерий — не копировать в условия", new([
                new("release", "Передать результат", nextId, true), new("rework", "Продолжить работу", reworkId, false),
                new("finish", "Завершить процесс", null, true)],
                [new("comment", "Замечание", StageInputKind.Multiline, false)],
                [new("old-approve", "Общее одобрение результата", true), new("clarify", "Уточнить требования", false)], true));
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
            var project = Project.Create("Canvas conditional fixture", output); projectId = project.Id;
            var task = project.CreateTask("Existing run before canvas conversion", []); oldTaskId = task.Id; task.StartProcess(process);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
            oldSnapshot = JsonSerializer.Serialize(task.CurrentProcessRun!.Snapshot);
            var repeat = Definition.Create("Bounded repeat is not converted implicitly", "Initial bounded work");
            repeat.SetOpenCodeProfile("fixture/model", "Keep repeat limits", null);
            var repeatSource = repeat.Blocks[0].AddStage("Ограниченный повтор", "Repeat only within its explicit limit");
            repeat.Blocks[0].ConnectBackward(repeatSource.Id, repeat.Blocks[0].Stages[0].Id, 2);
            var cross = Definition.Create("Cross-block next is not converted implicitly", "First block");
            cross.SetOpenCodeProfile("fixture/model", "Keep block boundaries", null); cross.AddBlock("Second block");
            var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
            await repository.AddAsync(repeat, default); await repository.AddAsync(cross, default);
            await File.WriteAllTextAsync(Path.Combine(output, "canvas-conversion-constraints.json"), JsonSerializer.Serialize(new[] {
                new { processId = repeat.Id, stageId = repeatSource.Id, reason = "Сначала явно удалите ограниченный повтор" },
                new { processId = cross.Id, stageId = cross.Blocks[0].Stages[0].Id, reason = "Этот последовательный выход ведёт в другой блок" } }));
        }
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var value in new[] { "tests/ProcessConditionalRoutesSmoke/editor-browser.cjs", api, processId.ToString(), sourceId.ToString(), nextId.ToString(), reworkId.ToString(), output }) start.ArgumentList.Add(value);
        if (ui is not null) start.ArgumentList.Add(ui);
        using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync();
        if (browser.ExitCode != 0) throw new Exception("Canvas conditional editor failed.");
        await using (var scope = services.CreateAsyncScope())
        {
            var process = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processId, default))!;
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(projectId, default))!;
            var old = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(oldTaskId, default))!;
            if (JsonSerializer.Serialize(old.Snapshot) != oldSnapshot || old.CurrentStageSnapshot!.Workflow!.Routing is not null) throw new Exception("Canvas save reinterpreted a legacy run.");
            var task = project.CreateTask("Actual execution after canvas conversion", []); await projects.SaveChangesAsync(default);
            var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
            await handler.StartAsync(projectId, task.Id, processId, default);
            await handler.SubmitStageResultAsync(projectId, task.Id, new(null, null, null, "The explicit rework condition applies", null)
                { Decision = new(null, "New canvas workflow, no global passed category", "rework") }, default);
            var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
            if (run.CurrentStageId != reworkId || run.Snapshot.DefinitionRevision != process.DefinitionRevision) throw new Exception("New execution did not use the canvas-saved independent route.");
        }
        Console.WriteLine("PASS: canvas conversion creates only a new definition; existing run hashes unchanged, actual subsequent execution uses the new independent route without passed.");
    }
}
