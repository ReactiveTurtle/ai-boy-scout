using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;

internal static class NativeFlow
{
    // Opt-in: one owned external session and one short model call. No prompts in the source session.
    internal static async Task Run(string sourceSession)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var nonce = Guid.NewGuid().ToString("N");
        var output = Path.GetFullPath("artifacts/external-chat/native-" + nonce); Directory.CreateDirectory(output);
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "opencode", "external-chat-native-" + nonce); Directory.CreateDirectory(directory);
        var builder = Host.CreateApplicationBuilder(); builder.Services.AddSessionManagement(Path.Combine(output, "sessions.db"));
        var admission = new ContextFixture(directory);
        builder.Services.AddSingleton<IUserChatContext>(admission); builder.Services.AddSingleton<IPluginProjectContext>(admission);
        using var host = builder.Build(); await host.Services.InitializeSessionManagementAsync(token);
        using var native = await host.Services.GetRequiredService<ISessionTransport>().ConnectAsync(token);
        var source = await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(sourceSession), token);
        var model = source?["data"]?["model"]?.DeepClone() ?? throw new Exception("Source session has no configured model; no fallback is chosen.");
        var sessionId = "ses_tg_external_probe_" + nonce;
        var backend = new NativeSessionBackend();
        var created = await backend.CreateAsync(new JsonObject
        {
            ["id"] = sessionId, ["title"] = "External-chat owned integration check " + nonce,
            ["location"] = new JsonObject { ["directory"] = directory }, ["model"] = model,
            ["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "deny" }),
            ["metadata"] = new JsonObject { ["externalChatFixture"] = nonce }
        }, token);
        if (created["id"]?.GetValue<string>() != sessionId || created["metadata"]?["externalChatFixture"]?.GetValue<string>() != nonce)
            throw new Exception("Owned native identity not confirmed. No prompt or cleanup attempted.");
        await File.WriteAllTextAsync(Path.Combine(output, "created.json"), JsonSerializer.Serialize(new { sessionId, fixture = nonce, directory }), token);
        var path = "api/session/" + Uri.EscapeDataString(sessionId); var completed = false; var promptAttempted = false;
        try
        {
            var service = host.Services.GetRequiredService<IExternalChatSessions>();
            var link = await service.AttachAsync("development-chat", admission.ProjectId, directory, sessionId, token);
            if ((await service.MessagesAsync("development-chat", admission.ProjectId, link.LinkId, null, token)).Messages.Count != 0) throw new Exception("Owned external fixture is not empty");
            var permissions = await new Inbox.AInboxNativePermissions().ListAsync(sessionId, token);
            if (permissions.Count != 0) throw new Exception("Owned external fixture unexpectedly has permissions before any prompt");
            var marker = "EXTERNAL_CHAT_OK_" + nonce;
            var request = Guid.NewGuid(); var prompt = "Reply with exactly " + marker + ". Do not use any tools. This is a one-message transport check.";
            promptAttempted = true;
            var sent = await service.SendAsync("development-chat", admission.ProjectId, link.LinkId, request, prompt, token);
            if (sent.State != "Sent") throw new Exception("Native prompt was not confirmed: " + JsonSerializer.Serialize(sent));
            var replay = await service.SendAsync("development-chat", admission.ProjectId, link.LinkId, request, prompt, token);
            if (replay.State != "Sent") throw new Exception("Native same-ID replay not confirmed");
            ExternalChatMessages messages;
            while (true)
            {
                messages = await service.MessagesAsync("development-chat", admission.ProjectId, link.LinkId, null, token);
                if (messages.Messages.Any(item => item?["type"]?.GetValue<string>() == "assistant" && item["content"] is JsonArray content && content.Any(part => part?["type"]?.GetValue<string>() == "text" && (part["text"]?.GetValue<string>() ?? "").Contains(marker, StringComparison.Ordinal))))
                {
                    var state = await backend.ReadAsync(sessionId, token);
                    var busy = state?["time"]?["busy"]?.GetValue<double>(); var idle = state?["time"]?["idle"]?.GetValue<double>();
                    if (idle is not null && (busy is null || idle >= busy)) break;
                }
                if (messages.Messages.Any(item => item?["type"]?.GetValue<string>() == "assistant" && item["error"] is not null)) throw new Exception("Owned model call failed; no replacement model/session is chosen");
                await Task.Delay(500, token);
            }
            var after = await backend.ReadAsync(sessionId, token) ?? throw new Exception("Owned session disappeared");
            if (!JsonNode.DeepEquals(created["metadata"], after["metadata"]) || !JsonNode.DeepEquals(created["permissions"], after["permissions"]) || !JsonNode.DeepEquals(created["model"], after["model"])) throw new Exception("Attach/send changed native settings");
            if (messages.Messages.Count(item => item?["type"]?.GetValue<string>() == "user") != 1) throw new Exception("Native replay created duplicate inputs");
            completed = true;
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, sessionId, link.LinkId, requestId = request, oneNativeUserMessage = true, nativeReply = marker, ainboxExternalSessionRead = true, provenanceAndPermissionsUnchanged = true, model = model.ToJsonString(), directory }), token);
            Console.WriteLine("PASS actual OpenCode: attach existing external session, native prompt/reply, exact same-ID replay without duplicate, original model/permissions/provenance unchanged. " + output);
        }
        finally
        {
            // Only our proven fixture. If work might still be executing, retain it for addressed recovery.
            if (completed || !promptAttempted)
            {
                var check = await backend.ReadAsync(sessionId, CancellationToken.None);
                if (check?["metadata"]?["externalChatFixture"]?.GetValue<string>() != nonce) throw new Exception("Owned cleanup identity changed; not deleted");
                using var deleted = await native.Client.DeleteAsync(path, CancellationToken.None); deleted.EnsureSuccessStatusCode();
            }
            else Console.WriteLine("Owned native fixture retained for recovery, no repeat: " + sessionId + " evidence " + output);
        }
    }
}
