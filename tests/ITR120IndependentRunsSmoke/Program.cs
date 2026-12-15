using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

var root = Directory.CreateDirectory(Path.Combine(args[0], "independent-runs-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var transport = new ParallelTransport(root); using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 1 }));
    await using var services = new ServiceCollection().AddLogging(builder => builder.SetMinimumLevel(LogLevel.Error))
        .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "parallel.db"))
        .AddSingleton<ProcessRunCancellation>().BuildServiceProvider();
    var definition = TodoGraph.Domain.Processes.Process.Create("Independent tasks", "Perform the current task");
    definition.SetOpenCodeProfile("test/model", "Wait without starving another task", null);
    var project = Project.Create("Independent runs", root);
    var slow = project.CreateTask("First slow task", []); slow.StartProcess(definition);
    var ready = project.CreateTask("Second ready task", []); ready.StartProcess(definition);
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(slow.Id, slow.CurrentProcessRun!, CancellationToken.None);
        await runs.SaveAsync(ready.Id, ready.CurrentProcessRun!, CancellationToken.None);
    }
    using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
        services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(CancellationToken.None);
    try
    {
        var watch = Stopwatch.StartNew();
        while ((await Read(ready.Id)).Status != ProcessRunStatus.WaitingForUser)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("The first busy model turn starved the second task's chat.");
            await Task.Delay(50);
        }
        var first = await Read(slow.Id); var second = await Read(ready.Id);
        Check(first.Status == ProcessRunStatus.Running && first.CurrentStageExecution!.OpenCodeChat is not null &&
            second.CurrentStageExecution!.OpenCodeChat is not null && first.CurrentStageExecution.OpenCodeChat != second.CurrentStageExecution.OpenCodeChat,
            "Tasks did not create independent chats while the first remained busy.");
        await Task.Delay(1200); // Multiple scheduler scans must not resubmit either in-flight or already-waiting task.
        Check(transport.Prompts.Values.All(count => count == 1), "The scheduler posted a duplicate prompt.");
        transport.ReleaseSlow = true;
        watch.Restart();
        while ((await Read(slow.Id)).Status != ProcessRunStatus.WaitingForUser)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("The first task did not finish after release.");
            await Task.Delay(50);
        }
        Check(transport.Prompts.Count == 2 && transport.Prompts.Values.All(count => count == 1), "Prompt/execution ownership changed after release.");
        Console.WriteLine("PASS: a busy first model turn does not block a second task's distinct chat/human wait; scheduler polling creates one prompt per execution and the first finishes after release.");
    }
    finally { await worker.StopAsync(CancellationToken.None); }
    async Task<ProcessRun> Read(Guid id) { await using var scope = services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id, CancellationToken.None))!; }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

sealed class ParallelTransport(string root) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly ConcurrentDictionary<string, string> promptIds = new();
    private readonly ConcurrentDictionary<string, bool> slow = new();
    public ConcurrentDictionary<string, int> Prompts { get; } = new();
    public volatile bool ReleaseSlow;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/session/status") return Json(slow.Where(item => item.Value && !ReleaseSlow).ToDictionary(item => item.Key, _ => new { type = "busy" }));
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post) { var id = "ses_" + Guid.NewGuid().ToString("N"); messages[id] = []; return Json(new { id, directory = root }); }
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get)
        {
            lock (messages[session])
            {
                if (ReleaseSlow && slow.GetValueOrDefault(session) && promptIds.TryGetValue(session, out var parent))
                { AddAnswer(session, parent); slow[session] = false; }
                return Json(messages[session].ToArray());
            }
        }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)); var body = json.RootElement.Clone();
            var id = body.GetProperty("messageID").GetString()!; var text = body.GetProperty("parts")[0].GetProperty("text").GetString()!;
            lock (messages[session])
            {
                messages[session].Add(new { info = new { id, role = "user" }, parts = body.GetProperty("parts") });
                if (text.StartsWith("TodoGraph Stage execution context")) slow[session] = text.Contains("First slow task");
                if (path.EndsWith("/prompt_async"))
                {
                    Prompts.AddOrUpdate(session, 1, (_, count) => count + 1); promptIds[session] = id;
                    if (!slow.GetValueOrDefault(session)) AddAnswer(session, id);
                }
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected parallel fixture call: {request.Method} {path}");
    }
    private void AddAnswer(string session, string parent) => messages[session].Add(new { info = new { id = "answer_" + parent, role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } },
        parts = new[] { new { type = "text", text = JsonSerializer.Serialize(new ProcessStageResult(null, null, "Review the result", "Completed controlled work", null), new JsonSerializerOptions(JsonSerializerDefaults.Web)) } } });
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
