using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine(args[0], $"agent-activity-{Guid.NewGuid():N}")).FullName;
try
{
    var workingDirectory = Directory.CreateDirectory(Path.Combine(root, "stage-directory")).FullName;
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new ActivityTransport(workingDirectory);
    using var http = new HttpClient(transport);
    builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions())));
    await using var app = builder.Build();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapProcessRunEndpoints();
    app.MapProcessEndpoints();
    app.MapGet("/api/inbox", () => Array.Empty<object>());
    app.MapFallbackToFile("index.html");

    var definition = Definition.Create("Activity fixture", "Preparation");
    definition.SetOpenCodeProfile("test/model", "Fixture prompt", null);
    definition.Blocks[0].AddStage("Observe agent", "Work in the selected directory");
    var project = Project.Create("Activity smoke", root);
    var task = project.CreateTask("Requirements must never appear as agent output", []);
    task.StartProcess(definition);
    var run = task.CurrentProcessRun!;
    task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "Directory selected", null) { WorkingDirectory = workingDirectory });
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_activity", "http://localhost:4096/session/ses_activity");
    var noChat = project.CreateTask("No chat yet", []);
    noChat.StartProcess(definition);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        // This fixture exercises telemetry, not migrations. Current migration drift is tracked as BSR-000233.
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.EnsureCreatedAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, run, default);
        await runs.SaveAsync(noChat.Id, noChat.CurrentProcessRun!, default);
    }
    var taskDto = new { task.Id, task.Title, task.Description, isArchived = false, images = Array.Empty<object>(), gitLabMergeRequestUrl = (string?)null };
    app.MapGet("/api/projects", () => new[] { new { project.Id, project.Name } });
    app.MapGet($"/api/projects/{project.Id}/tasks/{task.Id}", () => taskDto);
    app.MapPost("/smoke/mode/{mode}", (string mode) => { transport.Mode = mode; return new { mode }; });
    app.MapPost("/smoke/retry", async (IProcessRunRepository runs) =>
    {
        var current = (await runs.GetForProjectTaskAsync(task.Id, default))!;
        current.BlockCurrentStage("Controlled retry");
        current.RetryBlockedStage();
        current.SetOpenCodeChat(current.CurrentStageExecutionId!.Value, "ses_activity_next", "http://localhost:4096/session/ses_activity_next");
        await runs.SaveAsync(task.Id, current, default);
        return new { current.CurrentStageExecutionId };
    });
    app.MapPost("/smoke/complete", (ProcessRunHandler handler) =>
        handler.SubmitStageResultAsync(project.Id, task.Id, new ProcessStageResult(null, null, null, "Finished", null), default));
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run/agent-activity";
    var activity = (await caller.GetFromJsonAsync<ProcessRunAgentActivity>(endpoint))!;
    Check(activity.RunId == run.Id && activity.StageExecutionId == run.CurrentStageExecutionId, "Activity identity is wrong.");
    Check(activity.Activity?.Reasoning?.Text == "Inspecting current requirements" && activity.Activity.Output?.Text == "Reading source files", "Latest assistant parts missing.");
    Check(activity.Activity?.Tool?.Output?.Text == "2 files found" && activity.Activity.Tool.Name == "bash", "Tool output missing.");
    Check(activity.Activity!.Recent.Select(item => item.Text).SequenceEqual(new[] { "Inspecting current requirements", "Reading source files", "2 files found" }), "The last three parts were not returned in order.");
    transport.Mode = "updated";
    Check((await Read()).Activity!.Recent.Select(item => item.Text).SequenceEqual(new[] { "Reading source files", "2 files found", "Tests are now running" }), "A fourth part did not evict the oldest activity.");
    transport.Mode = "reasoning";
    Check((await Read()).Activity!.Recent[^1].Text == "Checking the final result", "Later reasoning was not the newest activity.");
    transport.Mode = "pending";
    Check((await Read()).Activity!.Recent[^1].Text == "Run checks", "A tool without output did not show its title.");
    foreach (var count in new[] { 1, 2 })
    {
        transport.Mode = $"count-{count}";
        Check((await Read()).Activity!.Recent.Select(item => item.Text).SequenceEqual(Enumerable.Range(1, count).Select(index => $"Activity {index}")), "A partial activity list was padded or retained old events.");
    }
    transport.Mode = "empty";
    Check((await Read()).Activity is { Reasoning: null, Output: null, Tool: null, Recent.Count: 0 }, "A new user turn retained old agent output.");
    transport.Mode = "context";
    Check((await Read()).Activity is { Reasoning: null, Output: null, Tool: null, Recent.Count: 0 }, "User context was treated as agent output.");
    transport.Mode = "long";
    Check((await Read()).Activity?.Output is { IsTruncated: true, Text.Length: 8000 } preview && preview.Text.EndsWith("TAIL"), "Long output was not bounded at its tail.");
    Check((await Read()).Activity!.Recent[^1] is { IsTruncated: true, Text.Length: 8000 }, "Recent output lost its truncation marker.");
    transport.Mode = "error";
    Check((await Read()).Activity?.Tool is { Status: "error", Output.Text: "Command failed" }, "Tool error was lost.");
    Check((await Read()).Activity!.Recent[^1].Text == "Command failed", "The final tool error was not selected.");
    foreach (var mode in new[] { "offline", "invalid" })
    {
        transport.Mode = mode;
        Check((await caller.GetAsync(endpoint)).StatusCode == HttpStatusCode.ServiceUnavailable, "Telemetry failure was not isolated.");
        Check((await caller.GetAsync(endpoint.Replace("/agent-activity", ""))).IsSuccessStatusCode, "Status failed with telemetry.");
    }
    Check((await caller.GetAsync(endpoint.Replace(project.Id.ToString(), Guid.NewGuid().ToString()))).StatusCode == HttpStatusCode.NotFound, "Wrong project accepted.");
    Check((await caller.GetAsync(endpoint.Replace(task.Id.ToString(), Guid.NewGuid().ToString()))).StatusCode == HttpStatusCode.NotFound, "Missing task accepted.");
    Check((await caller.GetFromJsonAsync<ProcessRunAgentActivity>(endpoint.Replace(task.Id.ToString(), noChat.Id.ToString())))?.Activity is null, "Chatless run was not empty.");
    transport.Mode = "initial";
    if (args.Length > 1)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ITR097AgentActivitySmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), task.Id.ToString() }) start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!;
        await browser.WaitForExitAsync();
        Check(browser.ExitCode == 0, "Activity browser smoke failed.");
    }
    else await caller.PostAsync("/smoke/complete", null);
    var completedActivity = await Read();
    Check(completedActivity.StageExecutionId.HasValue && completedActivity.Activity?.Output is not null,
        "Completing the run lost its last activity.");
    await app.StopAsync();
    Console.WriteLine("PASS: task-scoped HTTP activity, correct Stage directory/session, latest turn, empty context/chat, bounded output, tool errors, missing task/project and isolated OpenCode failures.");
    async Task<ProcessRunAgentActivity> Read() => (await caller.GetFromJsonAsync<ProcessRunAgentActivity>(endpoint))!;
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class ActivityTransport(string expectedDirectory) : HttpMessageHandler
{
    public string Mode { get; set; } = "initial";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || !request.RequestUri!.AbsolutePath.StartsWith("/session/ses_activity") ||
            !request.RequestUri.AbsolutePath.EndsWith("/message") ||
            !request.RequestUri.Query.Contains(Uri.EscapeDataString(expectedDirectory)) || !request.RequestUri.Query.Contains("limit=30"))
            throw new InvalidOperationException($"Wrong activity request: {request.RequestUri}");
        if (Mode == "offline") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        if (Mode == "invalid") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { invalid = true }) });
        object User(string id) => new { info = new { id, role = "user" }, parts = new[] { new { type = "text", text = "Private context and requirements" } } };
        object Assistant(params object[] parts) => new { info = new { role = "assistant" }, parts };
        var messages = new List<object> { User("old"), Assistant(new { type = "text", text = "Stale prior answer" }), User("current") };
        if (Mode != "context")
        {
            messages.Add(Assistant(new { type = "reasoning", text = "Inspecting current requirements" },
                new { type = "text", text = "Reading source files" },
                new { type = "text", text = "Synthetic context must stay hidden", synthetic = true },
                 new { type = "tool", tool = "bash", state = new { status = Mode == "error" ? "error" : "completed", title = "Inspect files", output = "2 files found", error = "Command failed" } }));
            if (Mode is "updated" or "long") messages.Add(Assistant(new { type = "text", text = Mode == "long" ? new string('x', 9000) + "TAIL" : "Tests are now running" }));
            if (Mode == "reasoning") messages.Add(Assistant(new { type = "reasoning", text = "Checking the final result" }));
            if (Mode == "pending") messages.Add(Assistant(new { type = "tool", tool = "bash", state = new { status = "pending", title = "Run checks" } }));
        }
        if (Mode == "empty") messages.Add(User("resumed"));
        if (Mode.StartsWith("count-"))
        {
            messages.Add(User("resumed"));
            for (var index = 1; index <= int.Parse(Mode[6..]); index++)
                messages.Add(Assistant(new { type = "text", text = $"Activity {index}" }));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(messages) });
    }
}
