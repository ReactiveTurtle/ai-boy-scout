using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

static class ObservationWorkerChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, string root, Guid processId, ObservationTestAgent agent, CancellationToken token)
    {
        var taskIds = new List<Guid>(); Guid projectId;
        await using (var scope = services.CreateAsyncScope())
        {
            var project = Project.Create("Observer fairness fixture", Path.Combine(root, "observer-worker")); projectId = project.Id;
            var process = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processId, token))!;
            for (var i = 0; i < 25; i++)
            {
                var task = project.CreateTask("Событие worker #" + i, []); taskIds.Add(task.Id); task.StartProcess(process);
                task.CompleteCurrentProcessStage(new(null, null, "Настоящий ожидающий вопрос #" + i, "Подготовленная работа #" + i, null));
            }
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
            foreach (var task in project.Tasks) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
        }
        async Task<int> Published()
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskObservations.CountAsync(item => item.ProjectId == projectId && item.Status == "Published", token);
        }
        async Task<int> Finished()
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskObservations.CountAsync(item => item.ProjectId == projectId && (item.Status == "Published" || item.Status == "Failed"), token);
        }
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrent = 0; var max = 0;
        agent.Handler = async (context, ct) =>
        {
            var current = Interlocked.Increment(ref concurrent);
            int previous;
            do { previous = max; } while (current > previous && Interlocked.CompareExchange(ref max, current, previous) != previous);
            if (current == 4) full.TrySetResult();
            try
            {
                await release.Task.WaitAsync(ct);
                using var data = JsonDocument.Parse(context);
                if (data.RootElement.GetProperty("task").GetProperty("id").GetGuid() == taskIds[0]) throw new HttpRequestException("Controlled worker model outage");
                return ObservationTestAgent.Answer;
            }
            finally { Interlocked.Decrement(ref concurrent); }
        };
        using (var worker = ActivatorUtilities.CreateInstance<TaskObservationWorker>(services))
        {
            await worker.StartAsync(token);
            try
            {
                await full.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
                Check(concurrent == 4 && max == 4, "Worker limits simultaneous model turns to four");
                release.TrySetResult();
                var deadline = DateTime.UtcNow.AddSeconds(80);
                while (await Finished() != 25)
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("Worker did not reach all 25 tasks");
                    await Task.Delay(150, token);
                }
                Check(max <= 4, "Worker never exceeds four turns while draining the full task sweep");
            }
            finally { release.TrySetResult(); await worker.StopAsync(token); agent.Handler = null; }
        }
        var prefix = $"/api/projects/{projectId}/tasks/{taskIds[0]}";
        var failed = (await http.GetFromJsonAsync<TaskObservationPage>(prefix + "/observations", token))!.Items.Single();
        Check(failed.Status == "Failed" && failed.CanRetry && failed.Reply is null && await Published() == 24, "Worker model failure stays visible and exposes an explicit retry, not an automatic second turn");
        using var retry = await http.PostAsJsonAsync(prefix + $"/observations/{failed.Id}/retry", new { }, token);
        Check(retry.StatusCode == HttpStatusCode.Accepted, "Actual HTTP retry persists a pending observation");
        using (var restarted = ActivatorUtilities.CreateInstance<TaskObservationWorker>(services))
        {
            await restarted.StartAsync(token);
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(40);
                while (await Published() != 25) { if (DateTime.UtcNow > deadline) throw new TimeoutException("Retry did not survive worker reconstruction"); await Task.Delay(150, token); }
            }
            finally { await restarted.StopAsync(token); }
        }
        var page = (await http.GetFromJsonAsync<TaskObservationPage>(prefix + "/observations", token))!;
        Check(page.Items.Count == 1 && page.Items[0].Reply == ObservationTestAgent.Reply && !page.Items[0].CanRetry, "Real GET exposes worker-generated advisory reply without a task supplement");
        var wrongProject = await http.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskIds[0]}/observations", token);
        Check(wrongProject.StatusCode == HttpStatusCode.NotFound, "History HTTP endpoint enforces project scope");
        using var publishedRetry = await http.PostAsJsonAsync(prefix + $"/observations/{page.Items[0].Id}/retry", new { }, token);
        Check(publishedRetry.StatusCode == HttpStatusCode.Conflict, "Published observation cannot be accidentally re-dispatched through HTTP retry");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(!await db.TaskSupplements.AnyAsync(item => item.ProjectId == projectId, token), "Automatic worker never fabricates human or agent task input");
            var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskIds[0], token))!;
            Check(run.CurrentUserPrompt == "Настоящий ожидающий вопрос #0" && run.Status == TodoGraph.Domain.Processes.ProcessRunStatus.WaitingForUser,
                "Worker does not answer the real pending question or mutate task state");
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!;
            foreach (var task in project.Tasks) task.Archive();
            await projects.SaveChangesAsync(token);
        }
        var archived = (await http.GetFromJsonAsync<TaskObservationPage>(prefix + "/observations", token))!;
        Check(archived.Items.Count == 1 && !archived.Items[0].CanRetry, "Archived observations remain HTTP-readable without actionable retry controls");
        using var archivedRetry = await http.PostAsJsonAsync(prefix + $"/observations/{page.Items[0].Id}/retry", new { }, token);
        Check(archivedRetry.StatusCode == HttpStatusCode.NotFound, "Archive read access never enables HTTP retry");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await File.WriteAllTextAsync(Path.Combine(root, "observer-worker-result.json"), JsonSerializer.Serialize(new { passed = true, tasks = 25,
                maxConcurrency = max, archived = true, observations = await db.TaskObservations.CountAsync(item => item.ProjectId == projectId, token) }), token);
        }
        Console.WriteLine("PASS observation worker/HTTP: four concurrent turns, all 25 tasks beyond an early-page limit, no fake input or question response, scoped history/retry and archived read-only.");
    }
    private static void Check(bool condition, string text) { if (!condition) throw new Exception(text); }
}
