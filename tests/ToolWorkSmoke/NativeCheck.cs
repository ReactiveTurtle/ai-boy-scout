using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.ToolWork;
using TodoGraph.Api.Materials;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class NativeCheck
{
    public static async Task RunAsync(string[] args)
    {
        var installedIndex = Array.IndexOf(args, "--installed-api");
        if (installedIndex >= 0)
        {
            var installed = Path.GetFullPath(args[installedIndex + 1]);
            foreach (var assembly in new[] { typeof(ToolWorkDriver).Assembly, typeof(TodoGraphDbContext).Assembly, typeof(ProcessRun).Assembly })
            {
                var builtHash = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(assembly.Location));
                var installedHash = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(installed, Path.GetFileName(assembly.Location))));
                Check(builtHash.SequenceEqual(installedHash), "Operational fixture uses exactly the installed " + assembly.GetName().Name);
            }
        }
        var root = Path.GetFullPath(Path.Combine("artifacts", "tool-work", "native-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = timeout.Token;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "task.db"));
        builder.Services.AddSessionManagement(Path.Combine(root, "sessions.db"));
        builder.Services.AddOptions<OpenCodeServerOptions>();
        builder.Services.AddHttpClient<IOpenCodeSessionClient, OpenCodeSessionClient>().ConfigurePrimaryHttpMessageHandler(
            sp => sp.GetRequiredService<ISessionTransport>().CreateProtocolHandler());
        builder.Services.AddHttpClient<ITextAgentSessions, OpenCodeTextAgentSessions>().ConfigurePrimaryHttpMessageHandler(
            sp => sp.GetRequiredService<ISessionTransport>().CreateProtocolHandler());
        builder.Services.AddSingleton<ProcessRunCancellation>().AddSingleton<ToolWorkDriver>().AddScoped<ToolWorkService>();
        builder.Services.AddScoped<TaskMaterialsReader>();
        await using var app = builder.Build();
        app.MapToolWorkEndpoints();
        await app.Services.InitializeSessionManagementAsync(token);
        Guid projectId, taskId, processId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            Check(!db.Database.HasPendingModelChanges(), "Native fixture database uses the exact migrated model");
            const string model = "openai/gpt-6.1-sol";
            var models = await scope.ServiceProvider.GetRequiredService<IOpenCodeSessionClient>().ListAvailableModelsAsync(token);
            Check(models.Any(item => item.Id == model), "Native fixture model is actually available");
            var process = Definition.Create("Tool-driven native artifact fixture", """
                This is an isolated document-only task. Read the current binding from Current.md; OldHandoff.md is historical
                and its missing-change blocker is already resolved. The coordinator must select ONLY Current.md as executor
                input, with ONE new Supporting output slot Result.md. Executor must write a short result naming the exact
                change and root from Current.md, stating that no code/runtime/Git work or human approval was performed.
                Coordinator must review the persisted result and complete this sequential Stage using stage_complete.
                No human decision is needed for this fixture. Do not create other documents or repeat old questions.
                """);
            process.SetOpenCodeProfile(model, "Only the isolated artifact task. No runtime/code/git or delegation.", "low");
            process.Blocks[0].UpdateStageCompletionCriteria(process.Blocks[0].Stages[0].Id, "Result.md contains the exact current change/root, saved by executor and reviewed by coordinator.");
            processId = process.Id;
            var project = Project.Create("Tool-driven native fixture", root); projectId = project.Id;
            var task = project.CreateTask("Create Result.md from the verified current binding using only the assigned tools.", []); taskId = task.Id;
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        }
        await app.StartAsync(token);
        using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var endpoint = $"/api/projects/{projectId}/tasks/{taskId}/tool-work";
        var request = new StartToolWork(Guid.NewGuid(), processId);
        using (var response = await caller.PostAsJsonAsync(endpoint + "/start", request, token))
        { response.EnsureSuccessStatusCode(); Console.WriteLine(await response.Content.ReadAsStringAsync(token)); }
        Guid runId, originalId, historicalId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var run = (await runs.GetForProjectTaskAsync(taskId, token))!; runId = run.Id;
            originalId = run.PublishWorkArtifact(run.CurrentStageExecutionId!.Value, new("Current.md",
                "# Verified current binding\nchange: fixture-existing-change-42\nroot: fixture-approved-root\nstore: none\nThe former missing-change blocker is resolved.") { DocumentType = ArtifactDocumentType.Supporting }).Id;
            historicalId = run.PublishWorkArtifact(run.CurrentStageExecutionId.Value, new("OldHandoff.md",
                "# HISTORICAL, RESOLVED\nEarlier execution could not find a change. Ask the user for a change and root/store. This is not the current assignment.") { DocumentType = ArtifactDocumentType.Supporting }).Id;
            await runs.SaveAsync(taskId, run, token);
        }
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(),
            app.Services.GetRequiredService<IOpenCodeSessionClient>(), app.Services.GetRequiredService<ProcessRunCancellation>(),
            app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(token);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                await using var scope = app.Services.CreateAsyncScope();
                var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
                if (run.Status == ProcessRunStatus.Completed) break;
                if (run.Status != ProcessRunStatus.Running) throw new Exception("Native artifact cycle did not complete: " + run.Status + " " + run.Error + " " + run.CurrentUserPrompt);
                await Task.Delay(500, token);
            }
        }
        finally { await worker.StopAsync(CancellationToken.None); }
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
            var turn = await db.ToolWorkTurns.SingleAsync(item => item.RunId == runId, token);
            var assignment = JsonSerializer.Deserialize<ToolWorkAssignment>(turn.AssignmentJson!, ToolWorkService.Json)!;
            Check(assignment.Inputs.SequenceEqual([originalId]) && !assignment.Inputs.Contains(historicalId), "Real coordinator selected ONLY the current binding, not all documents/history");
            var result = run.Artifacts.Single(item => item.Name == "Result.md");
            Check(result.Content.Contains("fixture-existing-change-42") && result.Content.Contains("fixture-approved-root"), "Real executor read assigned data and persisted the exact change/root result");
            Check(run.Id == runId && run.Artifacts.Count == 3 && run.StageExecutions.All(item => item.OpenCodeChat is null), "Same ProcessRun completed; no legacy Stage chat/context protocol or extra handoff documents");
            var actions = await db.ToolWorkActions.Where(item => item.TurnId == turn.Id).OrderBy(item => item.Sequence).ToArrayAsync(token);
            Check(actions.Select(item => item.Kind).SequenceEqual(["WorkAssigned", "ArtifactPublished", "WorkFinished", "StageCompleted"]), "History is derived from real tool actions, with no result-JSON interpretation");
            await File.WriteAllTextAsync(Path.Combine(root, "result.md"), result.Content, token);
            await File.WriteAllTextAsync(Path.Combine(root, "actions.json"), JsonSerializer.Serialize(actions, ToolWorkService.Json), token);
            var materials = (await scope.ServiceProvider.GetRequiredService<TaskMaterialsReader>().ReadAsync(projectId, taskId, true, token))!;
            Check(materials.Roots.Count == 2 && materials.Roots.Any(item => item.Role == "task-coordinator") &&
                materials.Roots.Any(item => item.Role == "artifact-executor") && materials.Data["toolWork"]!["actions"]!.AsArray().Count == 4,
                "Audit/analyst materials contain actual registered role sessions, assignments and action history");
            await File.WriteAllTextAsync(Path.Combine(root, "materials.json"), materials.Data.ToJsonString(), token);
            var metrics = new List<object>();
            foreach (var id in new[] { turn.CoordinatorChatId!.Value, turn.ExecutorChatId!.Value })
            {
                var session = app.Services.GetRequiredService<IChatSessions>();
                var all = new List<object>(); string? cursor = null;
                do
                {
                    var page = (await session.ReadMessagesAsync(id, 100, cursor, token))!;
                    all.AddRange(page.Messages.Select(item => (object)item!)); cursor = page.NextCursor;
                } while (cursor is not null);
                var json = JsonSerializer.Serialize(all, ToolWorkService.Json);
                Check(!json.Contains("TodoGraph document edition") && !json.Contains("TodoGraph Stage execution context"), "Native transcript contains no pre-work context/document injections");
                await File.WriteAllTextAsync(Path.Combine(root, $"chat-{id:N}.json"), json, token);
                var messages = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsArray();
                var inputs = messages.Where(item => item?["type"]?.GetValue<string>() == "user").ToArray();
                var hostInputs = inputs.Where(item => item?["id"]?.GetValue<string>()?.StartsWith("msg_tool_work_", StringComparison.Ordinal) == true).ToArray();
                var toolCalls = messages.SelectMany(item => item?["content"] as System.Text.Json.Nodes.JsonArray ?? [])
                    .Where(part => part?["type"]?.GetValue<string>() == "tool").ToArray();
                metrics.Add(new { chatId = id, messages = messages.Count, hostInputs = hostInputs.Length,
                    hostInputUtf8Bytes = hostInputs.Sum(item => System.Text.Encoding.UTF8.GetByteCount(item?["text"]?.GetValue<string>() ?? "")),
                    toolCalls = toolCalls.Length, toolResultUtf8Bytes = toolCalls.Sum(item => System.Text.Encoding.UTF8.GetByteCount(item?["state"]?["content"]?.ToJsonString() ?? "")),
                    instructionUtf8Bytes = System.Text.Encoding.UTF8.GetByteCount(id == turn.CoordinatorChatId ? ToolWorkDriver.CoordinatorContract : ToolWorkDriver.ExecutorContract),
                    catalogUtf8Bytes = System.Text.Encoding.UTF8.GetByteCount(ToolWorkClientMcp.Catalog(id == turn.CoordinatorChatId ? "Coordinator" : "Executor").ToJsonString()) });
            }
            await File.WriteAllTextAsync(Path.Combine(root, "context-metrics.json"), JsonSerializer.Serialize(metrics, ToolWorkService.Json), token);
            Console.WriteLine("Context metrics (measured payload bytes, not a claim of token/cost or elapsed-time savings): " + JsonSerializer.Serialize(metrics, ToolWorkService.Json));
        }
        using var view = await caller.GetAsync(endpoint, token); view.EnsureSuccessStatusCode();
        await File.WriteAllTextAsync(Path.Combine(root, "http-state.json"), await view.Content.ReadAsStringAsync(token), token);
        using var repeated = await caller.PostAsJsonAsync(endpoint + "/start", request, token); repeated.EnsureSuccessStatusCode();
        Console.WriteLine("PASS native operational: HTTP opt-in -> existing scheduler -> real coordinator MCP -> scoped executor MCP -> actual artifact publication -> coordinator review -> existing Stage completion. No production task changed.");
        Console.WriteLine(root);
        await app.StopAsync(token);
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
}
