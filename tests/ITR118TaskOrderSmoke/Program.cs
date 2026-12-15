using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

var root = Directory.CreateDirectory(Path.Combine(args[0], "task-order-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "order.db"));
    builder.Services.AddSignalR(); builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>(); builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>(); builder.Services.AddScoped<ProcessRunStopper>();
    using var openCodeHttp = new HttpClient(new ReadOnlyTransport());
    builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions())));
    await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles();
    app.MapProcessEndpoints(); app.MapProjectEndpoints(); app.MapProcessRunEndpoints(); app.MapInboxEndpoints(); app.MapFallbackToFile("index.html");
    var definition = TodoGraph.Domain.Processes.Process.Create("Ordering fixture", "Wait for explicit work");
    definition.SetOpenCodeProfile("test/model", "No actual model calls", null);
    var project = Project.Create("Ordering smoke", root);
    var legacy = project.CreateTask("Legacy published result", []); legacy.StartProcess(definition);
    legacy.CompleteCurrentProcessStage(new(null, null, "Review legacy", "Existing evidence", null) { Artifacts = [new("Legacy.md", "# Legacy evidence")] });
    var unknown = project.CreateTask("Legacy without a known activity time", []);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(legacy.Id, legacy.CurrentProcessRun!, CancellationToken.None);
        var migrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var index = Array.FindIndex(migrations, item => item.EndsWith("AddTaskLastUpdatedAt"));
        await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]); db.ChangeTracker.Clear(); await db.Database.MigrateAsync();
    }
    app.MapPost("/smoke/update-older", async (ProcessRunHandler handler) => {
        await handler.SubmitUserResponseAsync(project.Id, legacy.Id, "Concrete new review input", CancellationToken.None); return new { ok = true };
    });
    await app.StartAsync(); using var caller = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var tasksRoute = $"/api/projects/{project.Id}/tasks";
    var migrated = await List();
    Check(migrated.Single(item => item.Id == legacy.Id).UpdatedAt == legacy.CurrentProcessRun!.Artifacts.Single().CreatedAt &&
        migrated.Single(item => item.Id == unknown.Id).UpdatedAt is null, "Migration did not preserve actual/unknown historical timestamps.");
    var a = await Create("Task A: older"); var b = await Create("Task B: newer");
    Check((await List())[0].Id == b.Id, "A newly created task is not first.");
    (await caller.PutAsJsonAsync(tasksRoute + $"/{a.Id}", new { description = "Task A: edited" })).EnsureSuccessStatusCode();
    Check((await List())[0].Id == a.Id, "Editing an older task did not move it first.");
    var startedResponse = await caller.PostAsJsonAsync(tasksRoute + $"/{a.Id}/process-run", new { processId = definition.Id }); startedResponse.EnsureSuccessStatusCode();
    var started = (await startedResponse.Content.ReadFromJsonAsync<ProcessRunDto>())!;
    var c = await Create("Task C: newest draft");
    await InScope(async runs => await runs.StartStageProcessingAsync(a.Id, started.CurrentStageExecutionId!.Value, CancellationToken.None));
    Check((await List())[0].Id == a.Id, "Actual Stage start did not update activity.");
    var d = await Create("Task D: latest draft");
    var beforeTimingPoll = (await List()).Single(item => item.Id == a.Id).UpdatedAt;
    await InScope(async runs => await runs.StartStageProcessingAsync(a.Id, started.CurrentStageExecutionId!.Value, CancellationToken.None));
    Check((await List())[0].Id == d.Id && (await List()).Single(item => item.Id == a.Id).UpdatedAt == beforeTimingPoll,
        "Read/timing-only activity changed the ordering timestamp.");
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(project.Id, a.Id,
            new(null, null, "Review actual result", "A new actual report", null) { Artifacts = [new("Result.md", "# Actual result")] }, CancellationToken.None);
    Check((await List())[0].Id == a.Id, "New Stage result did not move the task first.");
    var e = await Create("Task E: newest draft");
    var result = (await caller.GetFromJsonAsync<ProcessRunDto>(tasksRoute + $"/{a.Id}/process-run"))!;
    var comment = await caller.PostAsJsonAsync(tasksRoute + $"/{a.Id}/process-runs/{result.Id}/artifacts/{result.Artifacts.Single().Id}/comments", new { text = "New saved review remark", anchor = new { startLine = 1, endLine = 1, quotedText = "# Actual result" } });
    comment.EnsureSuccessStatusCode(); Check((await List())[0].Id == a.Id, "Saved remark did not update task ordering.");
    var browserStart = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var arg in new[] { "tests/ITR118TaskOrderSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), a.Id.ToString(), legacy.Id.ToString() }) browserStart.ArgumentList.Add(arg);
    using var browser = System.Diagnostics.Process.Start(browserStart)!; await browser.WaitForExitAsync(); Check(browser.ExitCode == 0, "Ordering browser scenario failed.");
    (await caller.PostAsync(tasksRoute + $"/{a.Id}/archive", null)).EnsureSuccessStatusCode();
    (await caller.PostAsync(tasksRoute + $"/{b.Id}/archive", null)).EnsureSuccessStatusCode();
    Check((await caller.GetFromJsonAsync<ProjectTaskDto[]>(tasksRoute + "/archived"))![0].Id == b.Id, "Archived tasks are not latest-first.");
    (await caller.PostAsync(tasksRoute + $"/{a.Id}/restore", null)).EnsureSuccessStatusCode();
    Check((await List())[0].Id == a.Id, "Restored task did not move first.");
    Console.WriteLine("PASS: populated migration preserves known/unknown activity, real HTTP creation/edit/start/result/comment/archive ordering, timing/read stability and browser reload/navigation.");
    await app.StopAsync();

    async Task<ProjectTaskDto[]> List() => (await caller.GetFromJsonAsync<ProjectTaskDto[]>(tasksRoute))!;
    async Task<ProjectTaskDto> Create(string description) {
        using var body = new MultipartFormDataContent(); body.Add(new StringContent(description), "description");
        var response = await caller.PostAsync(tasksRoute, body); response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<ProjectTaskDto>())!;
    }
    async Task InScope(Func<IProcessRunRepository, Task> action) { await using var scope = app.Services.CreateAsyncScope(); await action(scope.ServiceProvider.GetRequiredService<IProcessRunRepository>()); }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
sealed class ReadOnlyTransport : HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/status") ? "{}" : "[]", System.Text.Encoding.UTF8, "application/json") });
}
