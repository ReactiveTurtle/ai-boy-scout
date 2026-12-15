using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Inbox;
using SessionManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api;
using TodoGraph.Api.Development;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

internal static class WorkshopNative
{
    public static async Task RunAsync(bool readPermissions = false, bool continuous = false)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(continuous ? 12 : 8)); var token = budget.Token;
        var platform = Path.GetFullPath(".");
        var output = Path.GetFullPath(Path.Combine("artifacts", "plugin-workshop", "native-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
        var sdk = Path.Combine(output, "sdk-source"); Directory.CreateDirectory(sdk);
        foreach (var relative in new[] { "docs/todograph-plugins.md", "docs/plugin-development-and-self-improvement.md", "src/Modules/Contracts/Plugins/ITodoGraphPlugin.cs", "src/Plugins/UI/sdk.mjs", "src/TodoGraph.WebApp/src/app/tokens.scss", "src/ui/_typography.scss" })
        { var target = Path.Combine(sdk, relative); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(Path.GetFullPath(relative), target); }
        await GitAt(sdk, "init", "--initial-branch=main");
        await GitAt(sdk, "config", "user.name", "Workshop SDK fixture"); await GitAt(sdk, "config", "user.email", "fixture@example.invalid");
        await GitAt(sdk, "add", "."); await GitAt(sdk, "commit", "-m", "read-only SDK fixture");
        await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), """
            # Owned plugin workshop fixture
            This is the PRIMARY Git checkout of an isolated test repository.
            Authorized edits are README.md inside existing/new source plugins, and the new plugin.json scaffold created by the host's create_plugin tool.
            Inspect the existing plugins before choosing whether to modify one or create a new folder. Never change existing plugin IDs or manifests.
            Use file editing and read tools only. No shell, Git writes, APIs, installation, external files, subagents, permissions overrides or publication.
            Preserve user.txt and all other files. Read the produced README with the read tool and report the exact marker from it.
            """, token);
        if (continuous)
        {
            await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), """
                # Owned continuous workshop fixture
                This is the primary Git checkout of an isolated test project, not the user's production project.
                Implementation edits are authorized only inside plugins/continuity-probe. Inspect catalogue, owner_rules and package files first.
                Run only the host's plugin_verify for compilation and isolated backend HTTP checks. No native shell/build/test, Git writes,
                arbitrary file edits, external APIs/files, subagents, installation, activation or permission self-replies.
                Preserve user.txt, other plugins, plugin ID, manifest HTTP assertions and their expected content. Do not fake assertions for PASS.
                Continue implementation/corrections without asking the user to continue. Use Continue for a progress-only result.
                This is an HTTP-only plugin: no new UI, dependencies, database, session access or installation is needed.
                """, token);
            await WorkshopContinuousNative.SeedAsync(root, token);
        }
        var existing = Path.Combine(root, "plugins", "project-notes"); Directory.CreateDirectory(existing);
        await File.WriteAllTextAsync(Path.Combine(existing, "plugin.json"), """{"id":"project-notes","name":"Заметки проекта","version":"1.0.0","apiVersion":1,"contributions":[]}""", token);
        await File.WriteAllTextAsync(Path.Combine(existing, "README.md"), "# Заметки проекта\n\nПакет предназначен для заметок участников проекта. В этой fixture реализация хранения отсутствует; пакет не установлен.\n", token);
        await File.WriteAllTextAsync(Path.Combine(root, "user.txt"), "USER WORK MUST SURVIVE", token);
        await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Workshop native fixture"); await Git("config", "user.email", "fixture@example.invalid");
        await Git("add", "."); await Git("commit", "-m", "owned native baseline");
        var initialHead = await Git("rev-parse", "HEAD");
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Configuration["Workshop:TodoGraphDirectory"] = sdk;
        var dataDirectory = output;
        if (continuous)
        {
            var actual = Path.Combine(output, "actual-data"); Directory.CreateDirectory(actual);
            dataDirectory = Path.Combine(output, "configured-data"); await WorkshopJournalSmoke.Junction(dataDirectory, actual, token);
        }
        var database = Path.Combine(dataDirectory, "test.db");
        builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
        WorkshopDeploymentFixture.Configure(builder.Services, output);
        if (continuous)
            builder.Services.AddSingleton<TodoGraph.Api.Workshop.IWorkshopAuthoring>(services => new TodoGraph.Api.Workshop.WorkshopAuthoring(
                services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<ISessionTransport>(),
                (_, inbox, nativeId) => new TodoGraph.Api.Workshop.WorkshopVerification(platform, inbox, nativeId, withinVerificationFixture: true)));
        if (readPermissions)
        {
            var address = Environment.GetEnvironmentVariable("WORKSHOP_AINBOX_FIXTURE_URL") ?? throw new Exception("Run --read-native only through the isolated AInbox native-permission test.");
            var key = Environment.GetEnvironmentVariable("WORKSHOP_AINBOX_FIXTURE_KEY") ?? throw new Exception("Missing ephemeral fixture consumer key.");
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.IsLoopback) throw new Exception("Only an isolated loopback AInbox fixture is accepted.");
            builder.Services.AddSingleton<ModuleContracts.Inbox.IInboxNativePermissions>(new AInboxNativePermissions(() =>
            {
                var client = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(20) };
                client.DefaultRequestHeaders.Authorization = new("Bearer", key); return client;
            }));
        }
        using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var noPlugins = Path.Combine(output, "no-plugins"); Directory.CreateDirectory(noPlugins);
        var catalog = PluginCatalog.Discover(builder.Services, noPlugins, logger.CreateLogger("Plugins"));
        foreach (var hosted in builder.Services.Where(item => item.ServiceType == typeof(IHostedService) && item.ImplementationType?.Name != "IsolatedPluginLifetime").ToArray()) builder.Services.Remove(hosted);
        await using var app = builder.Build(); catalog.Map(app); app.MapWorkshopEndpoints();
        await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
        Guid projectId; string model; string? variant;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            using var installed = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var processes = await installed.GetFromJsonAsync<JsonArray>("http://127.0.0.1:5207/api/processes", token) ?? throw new Exception("No configured model profiles");
            var profile = processes.Select(node => node!.AsObject()).Where(node => node["openCodeModel"] is not null).OrderByDescending(node => node["isBuiltInDefault"]?.GetValue<bool>() == true).First();
            model = profile["openCodeModel"]!.GetValue<string>(); variant = profile["openCodeVariant"]?.GetValue<string>();
            var models = await scope.ServiceProvider.GetRequiredService<IOpenCodeSessionClient>().ListAvailableModelsAsync(token);
            Check(models.Any(item => item.Id == model && (string.IsNullOrEmpty(variant) || item.Variants.Contains(variant))), "Configured model/variant unavailable; no fallback model");
            var project = Project.Create("Owned native plugin workshop", root); projectId = project.Id;
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        }
        await app.StartAsync(token);
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<IOpenCodeSessionClient>(), app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(token);
        try
        {
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
            if (continuous) { await WorkshopContinuousNative.CheckAsync(app, http, output, root, initialHead, model, variant, token); return; }
            if (readPermissions) { await WorkshopReadNative.CheckAsync(app, http, output, model, variant, token); return; }
            var api = $"/api/workshop/projects/{projectId}/chats";
            var created = await Post("/api/workshop/chats", new { requestId = Guid.NewGuid() });
            var path = $"/api/workshop/projects/{created["projectId"]!.GetValue<Guid>()}/chats/{created["id"]!.GetValue<Guid>()}"; var marker = "workshop-native-" + Guid.NewGuid().ToString("N");
            await Post(path + "/messages", new { requestId = Guid.NewGuid(), model, variant,
                text = $"Улучши документацию заметок в проекте «Owned native plugin workshop»: после изучения каталога и существующих пакетов сам найди проект и подходящий плагин. Измени ТОЛЬКО README выбранного плагина: добавь понятное назначение и честное ограничение, что хранение пока не реализовано, и отдельной строкой {marker}. Затем прочитай README инструментом plugin_read и включи точный marker и выбранный путь в evidence. Не создавай дубликат подходящего пакета, не меняй manifest/код/DLL; не запускай shell, Git, сборку, установку или subagents. user.txt сохрани." });
            JsonObject view;
            while (true)
            {
                view = await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("No view");
                var execution = view["turns"]![0]!["execution"]!; var status = execution["status"]!.GetValue<string>();
                if (status == "Completed") break;
                if (status is "Blocked" or "Cancelled" or "Interrupted" or "Uncertain") throw new Exception(view.ToJsonString());
                await Task.Delay(500, token);
            }
            var readme = await File.ReadAllTextAsync(Path.Combine(existing, "README.md"), token);
            Check(readme.Contains(marker) && Directory.GetFiles(Path.Combine(root, "plugins"), "README.md", SearchOption.AllDirectories).Length == 1, "Live agent failed to choose the existing suitable plugin or created a duplicate");
            Check(view["turns"]![0]!["execution"]!["result"]!["evidence"]!.GetValue<string>().Contains(marker), "Read-back marker did not reach the workshop product result");
            await File.WriteAllTextAsync(Path.Combine(output, "existing-result.json"), view.ToJsonString(), token);
            var createdNew = await Post("/api/workshop/chats", new { requestId = Guid.NewGuid() });
            var newPath = $"/api/workshop/projects/{createdNew["projectId"]!.GetValue<Guid>()}/chats/{createdNew["id"]!.GetValue<Guid>()}"; var newMarker = "workshop-new-" + Guid.NewGuid().ToString("N");
            await Post(newPath + "/messages", new { requestId = Guid.NewGuid(), model, variant,
                text = $"Для проекта «Owned native plugin workshop» нужен отдельный плагин экспорта диаграмм процессов в SVG, не заметки. Сам найди проект и существующие пакеты, выбери доработку либо новый плагин и обоснуй выбор. В этом ограниченном шаге разрешён create_plugin для source manifest НОВОГО пакета и README этого пакета: сам выбери ID и понятное название, честно укажи, что экспорт ещё не реализован. Включи отдельной строкой {newMarker}, затем прочитай README через plugin_read и верни marker и путь в evidence. Не меняй существующие заметки; не создавай код/DLL, не запускай shell, Git, сборку, установку или subagents." });
            JsonObject newView;
            while (true)
            {
                newView = await http.GetFromJsonAsync<JsonObject>(newPath, token) ?? throw new Exception("No new chat view");
                var state = newView["turns"]![0]!["execution"]!["status"]!.GetValue<string>(); if (state == "Completed") break;
                if (state is "Blocked" or "Cancelled" or "Interrupted" or "Uncertain") throw new Exception(newView.ToJsonString());
                await Task.Delay(500, token);
            }
            var newReadmes = Directory.GetFiles(root, "README.md", SearchOption.AllDirectories).Where(file => file != Path.Combine(existing, "README.md")).ToArray();
            Check(newReadmes.Length == 1 && (await File.ReadAllTextAsync(newReadmes[0], token)).Contains(newMarker), "Live agent did not choose/create one new plugin source folder for the distinct responsibility");
            Check(newView["turns"]![0]!["execution"]!["result"]!["evidence"]!.GetValue<string>().Contains(newMarker), "New plugin README read-back did not reach product evidence");
            Check(await File.ReadAllTextAsync(Path.Combine(existing, "README.md"), token) == readme, "New responsibility overwrote the existing notes plugin");
            await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var rows = await db.DevelopmentAssignments.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(token); Check(rows.Length == 2, "Expected exactly two bounded native chat turns");
            var row = rows.Last();
            Check(await db.Projects.SelectMany(project => project.Tasks).CountAsync(token) == 0 && await db.ProcessRuns.CountAsync(token) == 0, "Workshop created a fake task or process");
            using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(row.ExecutorChatId!.Value, token);
            var info = await connection.Client.GetFromJsonAsync<JsonObject>("api/session/" + connection.NativeSessionId, token);
            Check(info?["data"]?["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Native create lost provenance");
            var instructions = await connection.Client.GetFromJsonAsync<JsonObject>("api/experimental/session/" + connection.NativeSessionId + "/instructions/entries", token);
            var instructionText = instructions!.ToJsonString();
            Check(instructionText.Contains("plugin_catalog FIRST") && instructionText.Contains("All ordinary tools are denied") && instructionText.Contains("Several plugins/owners") && instructionText.Contains("host-scoped"), "Actual native instructions lack automatic plugin selection/host tool boundaries");
            var messages = new JsonArray(); string? cursor = null;
            do { var page = await app.Services.GetRequiredService<IChatSessions>().ReadMessagesAsync(row.ExecutorChatId.Value, 100, cursor, token) ?? throw new Exception("No transcript"); foreach (var message in page.Messages) messages.Add(message!.DeepClone()); cursor = page.NextCursor; } while (cursor is not null);
            var tools = messages.SelectMany(message => message?["content"] as JsonArray ?? []).Where(part => part?["type"]?.GetValue<string>() == "tool").ToArray();
            Check(tools.Any(tool => tool?["name"]?.GetValue<string>()?.EndsWith("_plugin_read") == true && tool["state"]?["status"]?.GetValue<string>() == "completed" && tool["state"]?["content"]?.ToJsonString().Contains(newMarker) == true), "No actual completed host-scoped native read with new marker");
            Check(!tools.Any(tool => tool?["name"]?.GetValue<string>() is "shell" or "bash" or "subagent"), "Unexpected unapproved native tool");
            Check(info?["data"]?["permissions"] is JsonArray denied && denied.Count == 1 && denied[0]?["effect"]?.GetValue<string>() == "deny", "Completed native workshop retains no general tools");
            var store = scope.ServiceProvider.GetRequiredService<TodoGraph.Api.Workshop.WorkshopStore>();
            foreach (var chat in new[] { created, createdNew })
                Check((await store.GetAsync(chat["projectId"]!.GetValue<Guid>(), chat["id"]!.GetValue<Guid>(), token)).TargetOwnerIds.Contains(projectId.ToString()),
                    "Host records selected source repositories internally, without making a chat belong to them");
            Check(initialHead == await Git("rev-parse", "HEAD") && await File.ReadAllTextAsync(Path.Combine(root, "user.txt"), token) == "USER WORK MUST SURVIVE", "Live execution changed protected user/Git data");
            await File.WriteAllTextAsync(Path.Combine(output, "native-instructions.json"), instructionText, token);
            await File.WriteAllTextAsync(Path.Combine(output, "native-transcript.json"), messages.ToJsonString(), token);
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), newView.ToJsonString(), token);
            Console.WriteLine("PASS LIVE NATIVE workshop: agent independently chose existing notes plugin and a new plugin for distinct responsibility, bounded README edits/read-back -> product results; actual pre-work instructions, no install/Git writes or fake task/process. " + output);

            async Task<JsonObject> Post(string endpoint, object body)
            { using var response = await http.PostAsJsonAsync(endpoint, body, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject(); }
        }
        catch
        {
            // Keep bounded evidence BEFORE deleting this fixture's native sessions. Without
            // this, an aborted live attempt loses the transcript needed for diagnosis.
            using var evidenceBudget = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await using var scope = app.Services.CreateAsyncScope();
                var rows = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().ToArrayAsync(evidenceBudget.Token);
                foreach (var row in rows.Where(item => item.ExecutorChatId.HasValue))
                {
                    using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(row.ExecutorChatId!.Value, evidenceBudget.Token);
                    var messages = await scope.ServiceProvider.GetRequiredService<IChatSessions>().ReadMessagesAsync(row.ExecutorChatId.Value, 100, null, evidenceBudget.Token);
                    await File.WriteAllTextAsync(Path.Combine(output, $"failed-native-{row.Id}-messages.json"), messages!.Messages.ToJsonString(), evidenceBudget.Token);
                    var instructions = await connection.Client.GetStringAsync("api/experimental/session/" + connection.NativeSessionId + "/instructions/entries", evidenceBudget.Token);
                    await File.WriteAllTextAsync(Path.Combine(output, $"failed-native-{row.Id}-instructions.json"), instructions, evidenceBudget.Token);
                }
                await File.WriteAllTextAsync(Path.Combine(output, "failed-native-assignments.json"), JsonSerializer.Serialize(rows.Select(row => new { row.Id, row.State, row.Error, row.ExecutorChatId, row.SubmissionStarted, row.Revision })), evidenceBudget.Token);
            }
            catch (Exception evidenceError) { Console.Error.WriteLine("Owned native evidence capture failed: " + evidenceError.GetType().Name); }
            Console.Error.WriteLine("Failed owned native fixture evidence: " + output);
            throw;
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None); using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var scope = app.Services.CreateAsyncScope(); var ids = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.Select(row => row.ExecutorChatId).ToArrayAsync(cleanup.Token);
            foreach (var id in ids.OfType<Guid>())
            {
                using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(id, cleanup.Token);
                await app.Services.GetRequiredService<ITextAgentSessions>().InterruptAsync(connection.NativeSessionId, cleanup.Token);
                using var removed = await connection.Client.DeleteAsync("api/session/" + connection.NativeSessionId, cleanup.Token); removed.EnsureSuccessStatusCode();
            }
            await app.StopAsync(cleanup.Token);
        }
        async Task<string> Git(params string[] arguments)
            => await GitAt(root, arguments);
        async Task<string> GitAt(string directory, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["GIT_OPTIONAL_LOCKS"] = "0"; foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token);
            Check(process.ExitCode == 0, await stderr); return (await stdout).TrimEnd();
        }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
