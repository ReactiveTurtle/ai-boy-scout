using System.Net.Http.Json;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;

// Replay historical isolated scripts only. New authoring goes through ProjectApplicationHandlesSmoke.
internal static class LiveDialogue
{
    public static async Task ReplayLockAsync(string root)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
            throw new InvalidOperationException("Run through scripts/invoke-verify.ps1.");
        root = Path.GetFullPath(root);
        if (!Path.GetFileName(root).StartsWith("launch-dialogue-", StringComparison.Ordinal))
            throw new ArgumentException("Use a saved LiveDialogue fixture, never a business project.");
        var project = Project.Create("Generated script replay fixture", root);
        var store = new ApplicationProfileStore(Path.Combine(root, "legacy"));
        using var runtime = new TaskApplicationRuntime(store);
        var ui = runtime.GetProfile(project).Services.Single(service => service.Name.Contains("ExtranetWeb", StringComparison.OrdinalIgnoreCase));
        await ExerciseLockAsync(runtime, project, root, ui.Ports.Single());
        Console.WriteLine("Replay evidence: " + root + "; same generated .ps1 files, no additional model calls.");
    }

    private static async Task ExerciseLockAsync(TaskApplicationRuntime runtime, Project project, string root, int uiPort)
    {
        if (!runtime.GetProfile(project).UsesProjectLaunchLock) throw new Exception("Generated profile did not declare script-owned locking.");
        var tasks = Enumerable.Range(1, 3).Select(index =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "worktree-" + index)).FullName;
            Directory.CreateDirectory(Path.Combine(folder, "scripts"));
            File.Copy(Path.Combine(root, "server.mjs"), Path.Combine(folder, "server.mjs"), overwrite: true);
            foreach (var script in Directory.GetFiles(Path.Combine(root, "scripts"), "*.ps1"))
                File.Copy(script, Path.Combine(folder, "scripts", Path.GetFileName(script)), overwrite: true);
            var task = project.CreateTask("Script lock fixture " + index, []);
            task.SetWorktree(folder, "fixture/" + index);
            return task;
        }).ToArray();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        using var http = new HttpClient();
        TaskApplicationStatus Status(ProjectTask task) => runtime.Get(project, task, task.WorktreePath);
        async Task Wait(ProjectTask task, Func<TaskApplicationStatus, bool> ready, string step)
        {
            while (true)
            {
                var status = Status(task);
                if (status.Services.Any(service => service.State is "Failed" or "Exited"))
                    throw new Exception(step + ": generated script failed: " + string.Join("\n", status.Services.SelectMany(service => service.Output)));
                if (ready(status)) return;
                await Task.Delay(150, deadline.Token);
            }
        }
        bool Running(TaskApplicationStatus status) => status.Services.All(service => service.State == "Running");
        bool Waiting(TaskApplicationStatus status) => status.Services.All(service => service.State == "WaitingForLaunch" &&
            service.Output.Any(line => line.Contains("TODOGRAPH_LOCK_WAIT", StringComparison.Ordinal)));
        async Task Identity(ProjectTask task)
        {
            var result = await http.GetFromJsonAsync<System.Text.Json.JsonElement>($"http://127.0.0.1:{uiPort}", deadline.Token);
            if (result.GetProperty("worktree").GetString() != task.WorktreePath || result.GetProperty("taskId").GetString() != task.Id.ToString())
                throw new Exception("Generated script launched another task/worktree.");
        }
        try
        {
            runtime.Start(project, tasks[0], tasks[0].WorktreePath);
            await Wait(tasks[0], Running, "first owner"); await Identity(tasks[0]);
            runtime.Start(project, tasks[1], tasks[1].WorktreePath); await Wait(tasks[1], Waiting, "second task waits");
            runtime.Start(project, tasks[2], tasks[2].WorktreePath); await Wait(tasks[2], Waiting, "third task waits"); await Identity(tasks[0]);
            runtime.Stop(project, tasks[2], tasks[2].WorktreePath); await Wait(tasks[2], status => !status.CanStop, "cancel queued task");
            runtime.Start(project, tasks[2], tasks[2].WorktreePath); await Wait(tasks[2], Waiting, "cancelled task requeues behind task two");
            runtime.Stop(project, tasks[0], tasks[0].WorktreePath); await Wait(tasks[1], Running, "FIFO second owner");
            if (!Waiting(Status(tasks[2]))) throw new Exception("Third task overtook the second task or bypassed its project lock.");
            await Identity(tasks[1]);
            runtime.Stop(project, tasks[1], tasks[1].WorktreePath); await Wait(tasks[2], Running, "FIFO third owner"); await Identity(tasks[2]);
            runtime.Stop(project, tasks[2], tasks[2].WorktreePath); await Wait(tasks[2], status => !status.CanStop, "last owner stopped");
            await Wait(tasks[0], status => status.CanStart, "OS released the previous owner's TCP listeners");
            runtime.Start(project, tasks[0], tasks[0].WorktreePath); await Wait(tasks[0], Running, "stale ticket/owner cleanup"); await Identity(tasks[0]);
            Console.WriteLine("PASS generated scripts: four services join one task lock; two other tasks wait; queued cancellation, FIFO handoff, forced-stop handle release and stale-ticket cleanup work; HTTP proves each owning worktree. TodoGraph has no lock queue.");
        }
        finally
        {
            foreach (var task in tasks) runtime.Stop(project, task, task.WorktreePath);
            await File.WriteAllTextAsync(Path.Combine(root, "script-lock-status.json"), System.Text.Json.JsonSerializer.Serialize(
                tasks.Select(Status), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }));
        }
    }
}
