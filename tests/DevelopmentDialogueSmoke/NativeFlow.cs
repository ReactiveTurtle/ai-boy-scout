using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api;
using TodoGraph.Api.Development;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class NativeFlow
{
    public static async Task RunAsync(string[] args)
    {
        var installedIndex = Array.IndexOf(args, "--installed-api");
        if (installedIndex >= 0)
            foreach (var assembly in new[] { typeof(DevelopmentDialogCoordinator).Assembly, typeof(TodoGraphDbContext).Assembly, typeof(SessionManagementModule).Assembly, typeof(IExecutorChatSessions).Assembly })
            {
                var actual = SHA256.HashData(await File.ReadAllBytesAsync(assembly.Location));
                var installed = SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(args[installedIndex + 1], Path.GetFileName(assembly.Location))));
                Check(actual.SequenceEqual(installed), "Native flow uses installed " + assembly.GetName().Name);
            }
        var root = Path.GetFullPath(Path.Combine("artifacts", "development-dialogue", "native-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), """
            # Isolated development chat fixture
            Work only inside this directory. One authorized file mutation: create probe.txt containing the exact marker provided in the user's bounded assignment.
            Use file-edit and read tools only. No shell, Git changes, APIs, external files, subagents or publication.
            Return the actual executor result; approval and process completion are not requested.
            """);
        await Git(root, "init", "--initial-branch=main");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6)); var token = deadline.Token;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var database = Path.Combine(root, "test.db");
        builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
        builder.Services.RemoveAll<IHostedService>();
        // This fixture still uses the actual plugin gateway and production coordinator/assignment workers.
        builder.Services.AddSingleton<ModuleContracts.Plugins.IDevelopmentChatFeature, Feature>();
        builder.Services.AddSingleton<ModuleContracts.Plugins.IPluginProjectAvailability, FeatureAvailability>();
        await using var app = builder.Build();
        app.MapPost("/fixture/projects/{projectId:guid}/chat", async (Guid projectId, Microsoft.AspNetCore.Http.HttpRequest request, ModuleContracts.Plugins.IDevelopmentDialog chat, CancellationToken cancellation) => await chat.SendAsync(projectId, request, cancellation));
        app.MapGet("/fixture/projects/{projectId:guid}/chat", async (Guid projectId, string directory, ModuleContracts.Plugins.IDevelopmentDialog chat, CancellationToken cancellation) => await chat.ReadAsync(projectId, null, directory, null, null, cancellation));
        await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
        Guid projectId; string model;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync(token);
            using var installed = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var profiles = await installed.GetFromJsonAsync<JsonArray>("http://127.0.0.1:5207/api/processes", token);
            model = profiles!.Select(item => item!.AsObject()).Where(item => item["openCodeModel"] is not null)
                .OrderByDescending(item => item["isBuiltInDefault"]?.GetValue<bool>() == true).First()["openCodeModel"]!.GetValue<string>();
            Check((await scope.ServiceProvider.GetRequiredService<IOpenCodeSessionClient>().ListAvailableModelsAsync(token)).Any(item => item.Id == model), "Configured process model is available; no model guessing");
            var project = Project.Create("Isolated native chat flow", root); projectId = project.Id;
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        }
        await app.StartAsync(token);
        using var inputWorker = new TaskSupplementWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<TaskSupplementCoordinator>(), app.Services.GetRequiredService<ILogger<TaskSupplementWorker>>());
        using var executorWorker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<IOpenCodeSessionClient>(), app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        var marker = "native-chat-" + Guid.NewGuid().ToString("N");
        await inputWorker.StartAsync(token); await executorWorker.StartAsync(token);
        try
        {
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
            using var sent = await http.PostAsJsonAsync($"/fixture/projects/{projectId}/chat", new
            {
                requestId = Guid.NewGuid(), directory = root, expectedRunId = (Guid?)null, model,
                text = $"Поручи отдельному исполнителю конкретное задание: обычным инструментом редактирования создать только probe.txt в текущей папке с одной строкой {marker}; затем прочитать этот файл инструментом read и вернуть точное содержимое в отчёте. Перевод строки в конце допустим. Это явное поручение выполнить работу, не вопрос. Процесс запускать не нужно. Другие файлы, shell, Git, внешние каталоги, API, публикация и subagents не разрешены."
            }, token);
            sent.EnsureSuccessStatusCode();
            JsonObject view;
            while (true)
            {
                view = (await http.GetFromJsonAsync<JsonObject>($"/fixture/projects/{projectId}/chat?directory=" + Uri.EscapeDataString(root), token))!;
                if (view["messages"]![0]!["status"]!.GetValue<string>() == "Failed") throw new Exception(view.ToJsonString());
                var assignment = view["assignments"]!.AsArray().SingleOrDefault()?["assignment"];
                var state = assignment?["status"]?.GetValue<string>();
                if (state == "Completed") break;
                if (state is "Blocked" or "Uncertain" or "Cancelled" or "Interrupted") throw new Exception(view.ToJsonString());
                if (view["messages"]![0]!["status"]!.GetValue<string>() == "Recorded" && assignment is null) throw new Exception("Coordinator did not delegate the explicit bounded request: " + view.ToJsonString());
                await Task.Delay(500, token);
            }
            var contents = await File.ReadAllTextAsync(Path.Combine(root, "probe.txt"), token);
            Check(contents.TrimEnd('\r', '\n') == marker, "Actual product message -> real coordinator -> real executor created exact file marker");
            Check(view["assignments"]![0]!["assignment"]!["result"]!["evidence"]!.GetValue<string>().Contains(marker), "Executor read-back evidence reaches product chat HTTP result");
            Check(view["runId"] is null, "No process or Stage is fabricated for standalone chat work");
            await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(await db.Projects.SelectMany(item => item.Tasks).CountAsync(token) == 0 && await db.ProcessRuns.CountAsync(token) == 0, "Native chat creates neither task nor workflow mutation");
            var source = await db.TaskSupplements.AsNoTracking().SingleAsync(token); var row = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(token);
            var chats = app.Services.GetRequiredService<IChatSessions>();
            foreach (var id in new[] { source.ChatId!.Value, row.ExecutorChatId!.Value })
            {
                using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(id, token);
                var metadata = await connection.Client.GetFromJsonAsync<JsonObject>("api/session/" + connection.NativeSessionId, token);
                Check(metadata?["data"]?["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Native create has TodoGraph provenance before work");
                var messages = new JsonArray(); string? cursor = null;
                do { var page = (await chats.ReadMessagesAsync(id, 100, cursor, token))!; foreach (var item in page.Messages) messages.Add(item!.DeepClone()); cursor = page.NextCursor; } while (cursor is not null);
                var tools = messages.SelectMany(item => item?["content"] as JsonArray ?? []).Where(item => item?["type"]?.GetValue<string>() == "tool").ToArray();
                Check(id == source.ChatId ? tools.Length == 0 : tools.Length > 0, id == source.ChatId ? "Real coordinator uses no tools" : "Actual executor transcript contains tools");
                if (id == row.ExecutorChatId)
                {
                    Check(tools.Any(tool => tool?["name"]?.GetValue<string>() == "read" && tool["state"]?["status"]?.GetValue<string>() == "completed" &&
                        tool["state"]?["content"]?.ToJsonString().Contains(marker) == true), "Completed native read tool actually returned the file marker");
                    Check(messages.Count(item => item?["id"]?.GetValue<string>() == DevelopmentAssignmentDriver.MessageId(row.Id, row.DispatchRequestId!.Value)) == 1,
                        "Exactly one correlated executor input, no replay");
                }
                var instructions = await connection.Client.GetFromJsonAsync<JsonNode>("api/experimental/session/" + connection.NativeSessionId + "/instructions/entries", token);
                var instructionText = instructions!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                await File.WriteAllTextAsync(Path.Combine(root, id == source.ChatId ? "coordinator-instructions.json" : "executor-instructions.json"), instructionText, token);
                Check(instructionText.Contains(id == source.ChatId ? "USER'S PRODUCT DIALOGUE" : "independent TodoGraph DEVELOPMENT EXECUTOR"), "Actual native instruction entry contains the assigned role before use");
                await File.WriteAllTextAsync(Path.Combine(root, id == source.ChatId ? "coordinator-transcript.json" : "executor-transcript.json"), messages.ToJsonString(), token);
            }
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), view.ToJsonString(), token);
            Console.WriteLine("PASS full native chat flow (isolated DB/worktree; production gateway/coordinator/worker/executor; no ProcessRun). " + root);
        }
        finally
        {
            await inputWorker.StopAsync(CancellationToken.None); await executorWorker.StopAsync(CancellationToken.None);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var ids = (await db.TaskSupplements.Select(item => item.ChatId).ToArrayAsync(cleanup.Token)).Concat(await db.DevelopmentAssignments.Select(item => item.ExecutorChatId).ToArrayAsync(cleanup.Token)).OfType<Guid>();
            foreach (var id in ids)
            {
                using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(id, cleanup.Token);
                await app.Services.GetRequiredService<TodoGraph.Api.OpenCode.ITextAgentSessions>().InterruptAsync(connection.NativeSessionId, cleanup.Token);
                using var removed = await connection.Client.DeleteAsync("api/session/" + connection.NativeSessionId, cleanup.Token); removed.EnsureSuccessStatusCode();
            }
            await app.StopAsync(cleanup.Token);
        }
    }
    private sealed class Feature : ModuleContracts.Plugins.IDevelopmentChatFeature { }
    private sealed class FeatureAvailability : ModuleContracts.Plugins.IPluginProjectAvailability
    { public Task<bool> EnabledAsync(string pluginId, Guid projectId, CancellationToken token) => Task.FromResult(pluginId == "development-chat"); }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    private static async Task Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg); using var child = System.Diagnostics.Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync(); await child.WaitForExitAsync(); await output;
        if (child.ExitCode != 0) throw new Exception(await error);
    }
}
