using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api.Development;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

internal static class NativeCheck
{
    public static async Task RunAsync(string[] args)
    {
        var installedIndex = Array.IndexOf(args, "--installed-api");
        if (installedIndex >= 0)
        {
            var installedPath = Path.GetFullPath(args[installedIndex + 1]);
            foreach (var assembly in new[] { typeof(DevelopmentAssignmentDriver).Assembly, typeof(TodoGraphDbContext).Assembly,
                typeof(SessionManagementModule).Assembly, typeof(IExecutorChatSessions).Assembly })
            {
                var built = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(assembly.Location));
                var published = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(installedPath, Path.GetFileName(assembly.Location))));
                Program.Check(built.SequenceEqual(published), "Native fixture uses exactly the installed " + assembly.GetName().Name);
            }
        }
        var root = Path.GetFullPath(Path.Combine("artifacts", "development-execution", "native-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), """
            # Isolated TodoGraph executor fixture
            Work only in this directory. The one authorized file mutation is creating probe.txt with the supplied marker.
            Use a normal file-edit tool, no shell/runtime, Git operations, subagents, external files or real task data.
            Return the bounded assignment result. No human approval or process completion is being requested.
            """);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = deadline.Token;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
        builder.Services.AddSessionManagement(Path.Combine(root, "fixture.db"));
        builder.Services.AddOptions<OpenCodeServerOptions>();
        builder.Services.AddHttpClient<IOpenCodeSessionClient, OpenCodeSessionClient>().ConfigurePrimaryHttpMessageHandler(
            provider => provider.GetRequiredService<ISessionTransport>().CreateProtocolHandler());
        builder.Services.AddHttpClient<ITextAgentSessions, OpenCodeTextAgentSessions>().ConfigurePrimaryHttpMessageHandler(
            provider => provider.GetRequiredService<ISessionTransport>().CreateProtocolHandler());
        builder.Services.AddSingleton<ProcessRunCancellation>().AddSingleton<TaskSupplementGate>();
        builder.Services.AddScoped<DevelopmentAssignmentStore>().AddScoped<TaskSupplementService>();
        builder.Services.AddSingleton<DevelopmentWorktreeGate>().AddSingleton<DevelopmentExecutionAccess>();
        builder.Services.AddSingleton<IDevelopmentExecutorAgent, DevelopmentExecutorAgent>().AddSingleton<DevelopmentAssignmentDriver>();
        await using var app = builder.Build(); app.MapTaskSupplementEndpoints();
        await app.Services.InitializeSessionManagementAsync(token);
        var marker = "TODograph-native-assignment-" + Guid.NewGuid().ToString("N");
        Guid projectId, taskId; long assignmentId; string originalRevision;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            var native = services.GetRequiredService<IOpenCodeSessionClient>();
            var models = await native.ListAvailableModelsAsync(token);
            using var installed = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var profiles = JsonDocument.Parse(await installed.GetStringAsync("http://127.0.0.1:5207/api/processes", token));
            var configured = profiles.RootElement.EnumerateArray()
                .Where(item => item.TryGetProperty("openCodeModel", out var model) && model.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(model.GetString()))
                .OrderByDescending(item => item.GetProperty("isBuiltInDefault").GetBoolean()).FirstOrDefault();
            var modelId = configured.ValueKind == JsonValueKind.Undefined ? null : configured.GetProperty("openCodeModel").GetString();
            var selected = models.SingleOrDefault(item => item.Id == modelId) ?? throw new Exception("The configured TodoGraph process model is missing from the native catalog; no automatic model substitution.");
            Console.WriteLine("Native fixture uses the configured TodoGraph process model: " + selected.Id);
            var process = TodoGraph.Domain.Processes.Process.Create("Native assignment fixture", "Preserve the task's workflow; report the assigned file check only.");
            process.SetOpenCodeProfile(selected.Id, "Only the isolated marker file is authorized. Do not use shell, Git, APIs, subagents or external files.",
                selected.Variants.Contains("low") ? "low" : null);
            await services.GetRequiredService<IProcessRepository>().AddAsync(process, token);
            var project = Project.Create("Native development executor fixture", root); projectId = project.Id;
            var task = project.CreateTask("Write only the fixture marker, not an application change.", []); taskId = task.Id;
            task.StartProcess(process);
            await services.GetRequiredService<IProjectRepository>().AddAsync(project, token);
            await services.GetRequiredService<IProcessRunRepository>().SaveAsync(taskId, task.CurrentProcessRun!, token);
            originalRevision = task.CurrentProcessRun!.RecoveryStateRevision();
            var source = new TaskSupplementRecord { ProjectId = projectId, TaskId = taskId, RunId = task.CurrentProcessRun.Id,
                RequestId = Guid.NewGuid(), Text = "Fixture user instruction: create the isolated probe file and report the result.",
                Source = "TaskChat", Status = "Recorded", CreatedAt = DateTimeOffset.UtcNow };
            db.TaskSupplements.Add(source); await db.SaveChangesAsync(token);
            var saved = await services.GetRequiredService<DevelopmentAssignmentStore>().RecordAsync(projectId, taskId,
                new(Guid.NewGuid(), source.Id, "Stage", $"Use a normal file-edit tool to create probe.txt in the current directory containing this single line: {marker}. A customary final line ending is optional. Then read probe.txt with the read tool and report the exact marker in evidence. Do not change any other file or perform any Stage transition.",
                    task.CurrentProcessRun.Id, task.CurrentProcessRun.CurrentStageExecutionId), token);
            assignmentId = saved.Id;
        }
        await app.Services.GetRequiredService<DevelopmentAssignmentDriver>().QueueAsync(projectId, taskId, assignmentId, Guid.NewGuid(), token);
        await app.StartAsync(token);
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(),
            app.Services.GetRequiredService<IOpenCodeSessionClient>(), app.Services.GetRequiredService<ProcessRunCancellation>(),
            app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(token);
        try
        {
            DevelopmentAssignmentRecord row;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                await using var scope = app.Services.CreateAsyncScope();
                row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().SingleAsync(item => item.Id == assignmentId, token);
                if (row.State == "Completed") break;
                if (row.State is "Blocked" or "Uncertain" or "Cancelled" or "Interrupted") throw new Exception("Native assignment stopped: " + row.State + " " + row.Error + " " + row.ResultJson);
                await Task.Delay(500, token);
            }
            var contents = File.Exists(Path.Combine(root, "probe.txt")) ? await File.ReadAllTextAsync(Path.Combine(root, "probe.txt"), token) : null;
            Program.Check(contents == marker || contents == marker + "\n" || contents == marker + "\r\n",
                "Real native executor wrote the exact isolated marker using inherited project permissions");
            var result = JsonSerializer.Deserialize<DevelopmentExecutorResult>(row.ResultJson!, DevelopmentAssignmentDriver.Json)!;
            Program.Check(result.Evidence.Contains(marker), "Real executor read back and reported the marker, not an invented file result");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
                Program.Check(run.RecoveryStateRevision() == originalRevision, "Native execution left the actual ProcessRun and approvals unchanged");
            }
            var transport = app.Services.GetRequiredService<ISessionTransport>();
            using var connection = await transport.ConnectChatAsync(row.ExecutorChatId!.Value, token);
            var info = await connection.Client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(connection.NativeSessionId), token);
            Program.Check(info?["data"]?["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Actual native session has initial TodoGraph provenance");
            var instructions = await connection.Client.GetFromJsonAsync<JsonNode>("api/experimental/session/" + Uri.EscapeDataString(connection.NativeSessionId) + "/instructions/entries", token);
            Program.Check(instructions!.ToJsonString().Contains("independent TodoGraph DEVELOPMENT EXECUTOR") &&
                instructions.ToJsonString().Contains("not a runtime grant"), "Actual native instruction entry contains the pinned executor role and approval boundary");
            var all = new JsonArray(); string? cursor = null;
            do
            {
                var page = (await app.Services.GetRequiredService<IChatSessions>().ReadMessagesAsync(row.ExecutorChatId.Value, 100, cursor, token))!;
                foreach (var message in page.Messages) all.Add(message!.DeepClone()); cursor = page.NextCursor;
            } while (cursor is not null);
            Program.Check(all.Count(item => item?["id"]?.GetValue<string>() == DevelopmentAssignmentDriver.MessageId(assignmentId, row.DispatchRequestId!.Value)) == 1 &&
                all.SelectMany(item => item?["content"] as JsonArray ?? []).Any(part => part?["type"]?.GetValue<string>() == "tool"),
                "Native transcript contains one correlated work input and actual tool activity");
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var dialogue = (await http.GetFromJsonAsync<TaskSupplementPage>($"/api/projects/{projectId}/tasks/{taskId}/supplements", token))!;
            Program.Check(dialogue.Items.Single().Assignments.Single().Result?.Evidence.Contains(marker) == true,
                "User-dialogue HTTP API returns the saved native result linked to the original message");
            await File.WriteAllTextAsync(Path.Combine(root, "assignment.json"), JsonSerializer.Serialize(row, DevelopmentAssignmentDriver.Json), token);
            await File.WriteAllTextAsync(Path.Combine(root, "transcript.json"), all.ToJsonString(), token);
            await File.WriteAllTextAsync(Path.Combine(root, "instructions.json"), instructions.ToJsonString(), token);
            Console.WriteLine("PASS native: existing worker -> registered project-policy executor -> real file edit/read -> linked dialogue result; no Stage transition or production task writes.");
            Console.WriteLine(root);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var scope = app.Services.CreateAsyncScope();
            var row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().SingleAsync(item => item.Id == assignmentId, cleanup.Token);
            if (row.ExecutorChatId is { } owned)
            {
                await app.Services.GetRequiredService<IDevelopmentExecutorAgent>().InterruptAsync(owned, cleanup.Token);
                using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(owned, cleanup.Token);
                using var removed = await connection.Client.DeleteAsync("api/session/" + Uri.EscapeDataString(connection.NativeSessionId), cleanup.Token);
                removed.EnsureSuccessStatusCode();
            }
            await app.StopAsync(cleanup.Token);
        }
    }
}
