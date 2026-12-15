using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;
using TodoGraph.Api;
using TodoGraph.Api.Development;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class CoordinatorNativeFlow
{
    // Explicit opt-in. Import a wholly owned historical fixture without a model call, then ask ONE coordinator question.
    internal static async Task Run(string sourceSession, string authorizationId)
    {
        if (authorizationId.Length is < 8 or > 100 || authorizationId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) throw new ArgumentException("Stable authorization ID required.");
        var nonce = Guid.NewGuid().ToString("N");
        var output = Path.GetFullPath("artifacts/coordinator-native-" + nonce); Directory.CreateDirectory(output);
        Console.WriteLine("Owned coordinator native evidence: " + output + "; authorization=" + authorizationId + ". No automatic repeat after model-attempt fence.");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "opencode", "coordinator-native-" + nonce); Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), "# Owned coordinator transport fixture\nNo tools, files, shell, delegation or external actions. Use the supplied coordinator contract to answer the one history question.\n");
        var git = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false }; git.ArgumentList.Add("init"); git.ArgumentList.Add("--initial-branch=main");
        using (var child = Process.Start(git)!) { await child.WaitForExitAsync(); if (child.ExitCode != 0) throw new Exception("Owned Git fixture creation failed."); }
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root }); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var database = Path.Combine(output, "test.db");
        builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
        builder.Services.RemoveAll<IHostedService>(); builder.Services.AddSingleton<IDevelopmentChatFeature, Feature>(); builder.Services.AddSingleton<IPluginProjectAvailability, Availability>();
        await using var app = builder.Build();
        await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
        await using (var setup = app.Services.CreateAsyncScope()) await setup.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync(token);
        using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectAsync(token);
        var source = await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(sourceSession), token);
        var model = source?["data"]?["model"]?.DeepClone() ?? throw new Exception("Source has no configured model; no fallback is chosen.");
        var specification = await native.Client.GetFromJsonAsync<JsonObject>("openapi.json", token);
        if (specification?["paths"]?["/api/experimental/session/import"]?["post"] is null) throw new Exception("Installed OpenCode has no supported history import. No model call or alternate seeding path attempted.");
        var backend = new NativeSessionBackend(); var templateId = "ses_owned_coordinator_template_" + nonce; var sessionId = "ses_owned_coordinator_history_" + nonce;
        var template = await backend.CreateAsync(new JsonObject { ["id"] = templateId, ["title"] = "Owned coordinator history check", ["location"] = new JsonObject { ["directory"] = root }, ["model"] = model.DeepClone(),
            ["metadata"] = new JsonObject { ["coordinatorNativeFixture"] = nonce }, ["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "ask" }) }, token);
        if (template["id"]?.GetValue<string>() != templateId || template["metadata"]?["coordinatorNativeFixture"]?.GetValue<string>() != nonce) throw new Exception("Owned template identity not confirmed; no model/cleanup attempted.");
        var attempted = false; var complete = false;
        try
        {
            var marker = "HISTORY_CONTEXT_" + Guid.NewGuid().ToString("N"); var info = template.DeepClone().AsObject(); info["id"] = sessionId;
            var created = info["time"]!["created"]!.GetValue<double>(); info["time"]!["updated"] = created + 2; info["time"]!["idle"] = created + 2;
            var historyId = "msg_owned_previous_context_" + nonce;
            var messages = new JsonArray(new JsonObject { ["id"] = historyId, ["type"] = "user", ["time"] = new JsonObject { ["created"] = created + 1 }, ["text"] = "В этом прежнем разговоре согласовали условный код: " + marker + ". Это только исторический контекст, не поручение выполнять действия." },
                new JsonObject { ["id"] = "msg_owned_previous_idle_" + nonce, ["type"] = "idle", ["time"] = new JsonObject { ["created"] = created + 2 }, ["outcome"] = "succeeded" });
            using (var imported = await native.Client.PostAsJsonAsync("api/experimental/session/import", new JsonObject { ["info"] = info, ["messages"] = messages, ["location"] = info["location"]!.DeepClone() }, token)) imported.EnsureSuccessStatusCode();
            var existing = await backend.ReadAsync(sessionId, token) ?? throw new Exception("Owned imported session is not readable.");
            if (existing["metadata"]?["coordinatorNativeFixture"]?.GetValue<string>() != nonce) throw new Exception("Owned imported identity mismatch.");
            await File.WriteAllTextAsync(Path.Combine(output, "created.json"), JsonSerializer.Serialize(new { sessionId, templateId, directory = root, fixture = nonce, historyId }), token);
            Guid projectId;
            await using (var setup = app.Services.CreateAsyncScope())
            {
                var project = Project.Create("Owned native coordinator check", root); projectId = project.Id;
                await setup.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
            }
            await using var scope = app.Services.CreateAsyncScope(); var dialog = scope.ServiceProvider.GetRequiredService<IDevelopmentDialog>();
            var attachRequest = Guid.NewGuid(); var connected = await dialog.ConnectCoordinatorAsync(projectId, new(attachRequest, null, root, sessionId, true), token);
            if (connected["state"]?.GetValue<string>() != "Ready") throw new Exception("Role transition not ready; no model call. " + connected.ToJsonString());
            var ownerId = Guid.Parse(connected["ownerId"]!.GetValue<string>()); var chatId = Guid.Parse(connected["chatId"]!.GetValue<string>());
            var past = await dialog.CoordinatorHistoryAsync(projectId, ownerId, null, null, token);
            if (!past["messages"]!.AsArray().Any(item => item?["id"]?.GetValue<string>() == historyId)) throw new Exception("The original imported context did not survive adoption.");
            var requestId = Guid.NewGuid(); var text = "Какой условный код был согласован в прежнем разговоре? Ответь только этим кодом. Это обсуждение; не создавай поручений и не используй инструменты.";
            var payload = JsonSerializer.Serialize(new { requestId, ownerId, expectedRunId = (Guid?)null, text, model = model["providerID"]!.GetValue<string>() + "/" + model["id"]!.GetValue<string>(), variant = model["variant"]?.GetValue<string>() }, DevelopmentDialogGateway.Json);
            async Task<JsonObject> Send()
            {
                var context = new Microsoft.AspNetCore.Http.DefaultHttpContext(); context.Request.ContentType = "application/json"; context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload));
                return await dialog.SendAsync(projectId, context.Request, token);
            }
            await Send(); await Send(); // Same product receipt; no model has been started yet.
            var fence = Path.GetFullPath("artifacts/coordinator-model-attempt-" + authorizationId + ".json");
            await using (var oneShot = new FileStream(fence, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                await JsonSerializer.SerializeAsync(oneShot, new { sessionId, requestId, authorizationId, output }, cancellationToken: token);
            attempted = true; // An unknown outcome consumes the one-shot authorization; never run it again automatically.
            await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(ownerId, token);
            var view = await dialog.ReadAsync(projectId, ownerId, null, null, requestId, token);
            var reply = view["messages"]!.AsArray().Single();
            if (reply?["status"]?.GetValue<string>() != "Recorded" || !(reply["reply"]?.GetValue<string>() ?? "").Contains(marker, StringComparison.Ordinal)) throw new Exception("Coordinator did not confirm the prior native context: " + view.ToJsonString());
            if (view["assignments"]!.AsArray().Count != 0) throw new Exception("A history question unexpectedly became an assignment.");
            var after = await backend.ReadAsync(sessionId, token) ?? throw new Exception("Owned session missing after reply.");
            if (!JsonNode.DeepEquals(existing["metadata"], after["metadata"]) || !JsonNode.DeepEquals(existing["model"], after["model"])) throw new Exception("Role transition altered native provenance or selected model.");
            var timeline = new JsonArray(); string? cursor = null;
            do { var page = await backend.ReadMessagesAsync(sessionId, 100, cursor, token) ?? throw new Exception("No native transcript."); foreach (var item in page["data"]!.AsArray()) timeline.Add(item?.DeepClone()); cursor = page["cursor"]?["next"]?.GetValue<string>(); } while (cursor is not null);
            if (timeline.Count(item => item?["type"]?.GetValue<string>() == "user") != 2 || timeline.SelectMany(item => item?["content"] as JsonArray ?? []).Any(part => part?["type"]?.GetValue<string>() == "tool")) throw new Exception("Native prompt duplicated or coordinator used tools.");
            await app.Services.GetRequiredService<ICoordinatorChatSessions>().DemandAsync("development-chat", projectId, ownerId, root, chatId, token);
            complete = true;
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, sessionId, chatId, ownerId, requestId, marker, priorHistoryImportedWithoutModel = true, oneModelQuestion = true, sameNativeSession = true, directTools = false, provenanceAndModelUnchanged = true }), token);
            Console.WriteLine("PASS actual native adoption: owned prior history -> same-session coordinator reply, one model question, exact receipt replay, no tools/assignments, preserved provenance/model. " + output);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            foreach (var id in new[] { templateId, sessionId })
            {
                var check = await backend.ReadAsync(id, cleanup.Token);
                if (check?["metadata"]?["coordinatorNativeFixture"]?.GetValue<string>() != nonce) continue;
                var busy = check["time"]?["busy"]?.GetValue<double>() ?? 0; var idle = check["time"]?["idle"]?.GetValue<double>() ?? 0;
                while (id == sessionId && complete && busy > idle)
                {
                    await Task.Delay(100, cleanup.Token); check = await backend.ReadAsync(id, cleanup.Token);
                    if (check?["metadata"]?["coordinatorNativeFixture"]?.GetValue<string>() != nonce) throw new Exception("Owned cleanup identity changed; not deleted.");
                    busy = check["time"]?["busy"]?.GetValue<double>() ?? 0; idle = check["time"]?["idle"]?.GetValue<double>() ?? 0;
                }
                if (id == sessionId && (attempted && !complete || busy > idle)) { Console.WriteLine("Owned fixture retained for recovery; do not repeat model test: " + id + " " + output); continue; }
                using var deleted = await native.Client.DeleteAsync("api/session/" + Uri.EscapeDataString(id), cleanup.Token); deleted.EnsureSuccessStatusCode();
            }
        }
    }
    private sealed class Feature : IDevelopmentChatFeature { }
    private sealed class Availability : IPluginProjectAvailability
    { public Task<bool> EnabledAsync(string pluginId, Guid projectId, CancellationToken token) => Task.FromResult(pluginId == "development-chat"); }
}
