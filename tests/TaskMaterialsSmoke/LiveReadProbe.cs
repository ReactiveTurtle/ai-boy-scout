using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Materials;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Projects;
using System.Net.Http.Json;
using SessionManagement;

internal static class LiveReadProbe
{
    public static async Task RunAsync(string root)
    {
        var sourcePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db");
        var copy = Path.Combine(root, "live-copy.db");
        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly }.ToString()))
        using (var destination = new SqliteConnection("Data Source=" + copy))
        {
            await source.OpenAsync(); await destination.OpenAsync(); source.BackupDatabase(destination);
        }
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddTodoGraphInfrastructure(copy);
        builder.Services.AddSessionManagement(copy);
        builder.Services.AddScoped<TaskMaterialsReader>().AddScoped<TaskMaterialsService>();
        builder.Services.AddScoped<MaterialSnapshotCollector>();
        builder.Services.AddSingleton(new MaterialSnapshotStore(Path.Combine(root, "live-probe-snapshots")));
        builder.Services.AddTaskMaterialsOpenCode();
        await using var app = builder.Build();
        app.MapTaskMaterialsEndpoints();
        await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromMinutes(4) };
        const string path = "/api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/b10316b4-1c55-4b35-b726-ccfc10630d2f";
        var manifest = JsonNode.Parse(await http.GetStringAsync(path + "/materials"))!;
        var sessions = manifest["sessions"]!.AsArray();
        if (sessions.Count < 84) throw new InvalidOperationException("Real native inventory unexpectedly lost historical stage chats.");
        var messages = await http.GetStringAsync(path + "/materials/sessions/ses_e45bfa45fffemTtfvnjRqKhGnj/messages?pageSize=2");
        if (JsonNode.Parse(messages)!["data"]!.AsArray().Count != 2) throw new InvalidOperationException("Real native cursor page was not bounded.");
        Console.WriteLine("PASS LIVE READ-ONLY: original SQLite opened read-only and backed up; isolated HTTP endpoint against native authenticated OpenCode; " + manifest["counts"]!.ToJsonString());
        Console.WriteLine("Native collection gaps: " + manifest["gaps"]!.ToJsonString());
        // Capture one small, already-authorized historical chat into an isolated fixture task.
        // No LLM, deletion, prompts, writes to the original DB or mutations of the actual session.
        var fixtureProject = Project.Create("Read-only capture probe", root);
        var fixtureTask = fixtureProject.CreateTask("Native archive compatibility", []);
        var definition = TodoGraph.Domain.Processes.Process.Create("Probe", "Read-only evidence");
        definition.SetOpenCodeProfile("fixture/model", "No model invocation", null);
        fixtureTask.StartProcess(definition);
        fixtureTask.CurrentProcessRun!.SetOpenCodeChat(fixtureTask.CurrentProcessRun.CurrentStageExecutionId!.Value,
            "ses_e45bfa45fffemTtfvnjRqKhGnj", "http://unused/");
        fixtureTask.CompleteCurrentProcessStage(new(null, null, null, "Read-only probe", null));
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(fixtureProject, default);
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(fixtureTask.Id, fixtureTask.CurrentProcessRun, default);
        }
        var probePath = $"/api/projects/{fixtureProject.Id}/tasks/{fixtureTask.Id}";
        using var queued = await http.PostAsJsonAsync(probePath + "/material-snapshots", new MaterialSnapshotRequest("forensic"));
        queued.EnsureSuccessStatusCode();
        var job = (await queued.Content.ReadFromJsonAsync<MaterialSnapshot>())!;
        var store = app.Services.GetRequiredService<MaterialSnapshotStore>();
        using var worker = new MaterialSnapshotWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), store,
            app.Services.GetRequiredService<ILogger<MaterialSnapshotWorker>>());
        await worker.ProcessPendingAsync(default);
        var completed = (await store.GetAsync(fixtureProject.Id, fixtureTask.Id, job.Id, default))!;
        if (completed.Status != "complete" || !await store.VerifyAsync(completed, default))
            throw new InvalidOperationException("Native capture failed: " + System.Text.Json.JsonSerializer.Serialize(completed.Gaps));
        var download = await http.GetByteArrayAsync(probePath + $"/material-snapshots/{job.Id}/download");
        Console.WriteLine($"PASS LIVE CAPTURE: real native export/forms/permissions/inbox/finite log, isolated background job and verified ZIP ({download.Length} bytes); original session untouched. Gaps: " +
            System.Text.Json.JsonSerializer.Serialize(completed.Gaps));
        await app.StopAsync();
    }
}
