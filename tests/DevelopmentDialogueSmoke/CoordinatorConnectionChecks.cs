using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Development;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class CoordinatorConnectionChecks
{
    internal static async Task Run(IServiceProvider services, HttpClient http, Backend backend, RoleInbox inbox,
        Guid projectId, Guid ownerId, string directory, string sessionId, CancellationToken token)
    {
        var forbidden = backend.Sessions[sessionId]["permissions"]!.DeepClone();
        backend.Sessions[sessionId]["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "ask" });
        using (var response = await http.PostAsJsonAsync($"/api/plugins/development-chat/projects/{projectId}/dialog", new { requestId = Guid.NewGuid(), ownerId, text = "Не принимать чужое расширение прав", model = "fixture/model" }, token))
            Check(!response.IsSuccessStatusCode, "External policy expansion fences product send instead of becoming coordinator authority");
        var binding = (await http.GetFromJsonAsync<JsonObject>($"/api/plugins/development-chat/projects/{projectId}/dialog?ownerId={ownerId}", token))!["coordinator"]!;
        Check(binding["state"]!.GetValue<string>() == "Waiting" && binding["decisionId"] is not null, "Expanded coordinator policy produces an addressed AInbox repair request without sending the draft");
        await Post(http, $"/api/plugins/development-chat/projects/{projectId}/coordinator/connection/check", new { requestId = binding["requestId"]!.GetValue<string>(), ownerId, option = "retry", decisionId = binding["decisionId"]!.GetValue<long>() }, token);
        Check(JsonNode.DeepEquals(backend.Sessions[sessionId]["permissions"], forbidden), "Only the addressed repair decision restores the restrictive role");
        Guid recoveryProject;
        await using (var scope = services.CreateAsyncScope())
        {
            var project = Project.Create("Собственная проверка восстановления перехода роли", directory); recoveryProject = project.Id;
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        }
        backend.Sessions["ses_role_recovery"] = backend.Sessions[sessionId].DeepClone().AsObject();
        backend.Sessions["ses_role_recovery"]["id"] = "ses_role_recovery";
        backend.Sessions["ses_role_recovery"]["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "ask" });
        backend.History["ses_role_recovery"] = backend.History[sessionId].DeepClone().AsArray();
        var requestId = Guid.NewGuid(); var patches = backend.PolicyPatches;
        backend.LosePolicyResponse = true; inbox.Available = false;
        var prefix = $"/api/plugins/development-chat/projects/{recoveryProject}";
        var waiting = await Post(http, prefix + "/coordinator/connection", new { requestId, directory, sessionId = "ses_role_recovery", acceptCoordinatorRole = true }, token);
        Check(waiting["state"]!.GetValue<string>() == "Waiting" && waiting["decisionUndelivered"]!.GetValue<bool>() && backend.PolicyPatches == patches + 1, "Lost policy response preserves operation and honestly shows undelivered AInbox request");
        var recoveryOwner = Guid.Parse(waiting["ownerId"]!.GetValue<string>());
        inbox.Available = true;
        waiting = await Post(http, prefix + "/coordinator/connection/check", new { requestId, ownerId = recoveryOwner, option = "check" }, token);
        Check(waiting["state"]!.GetValue<string>() == "Waiting" && !waiting["decisionUndelivered"]!.GetValue<bool>() && backend.PolicyPatches == patches + 1, "Checking republishes the same addressed request, never silently repeats policy mutation");
        var decisionId = waiting["decisionId"]!.GetValue<long>();
        await inbox.ReplyAsync(decisionId, "defer", token);
        var deferred = await Post(http, prefix + "/coordinator/connection/check", new { requestId, ownerId = recoveryOwner, option = "check" }, token);
        Check(deferred["state"]!.GetValue<string>() == "Deferred", "Reply from another AInbox channel is applied to the original operation");
        var resumed = await Post(http, prefix + "/coordinator/connection/check", new { requestId, ownerId = recoveryOwner, option = "resume", decisionId }, token);
        Check(resumed["state"]!.GetValue<string>() == "Waiting" && resumed["decisionId"]!.GetValue<long>() != decisionId, "Explicit return after deferral requests a fresh addressed decision, not automatic retry");
        var cancelled = await Post(http, prefix + "/coordinator/connection/check", new { requestId, ownerId = recoveryOwner, option = "cancel", decisionId = resumed["decisionId"]!.GetValue<long>() }, token);
        Check(cancelled["state"]!.GetValue<string>() == "Cancelled" && backend.PolicyPatches == patches + 1, "Cancellation stops continuation without silently restoring permissions or deleting the source chat");
        resumed = await Post(http, prefix + "/coordinator/connection/check", new { requestId, ownerId = recoveryOwner, option = "resume", decisionId = cancelled["decisionId"]!.GetValue<long>() }, token);
        var ready = await Post(http, prefix + "/coordinator/connection/check", new { requestId, ownerId = recoveryOwner, option = "retry", decisionId = resumed["decisionId"]!.GetValue<long>() }, token);
        Check(ready["state"]!.GetValue<string>() == "Ready" && backend.PolicyPatches == patches + 1, "Recovery observes the already restricted original session without a second PATCH or replacement session");
        var session = services.GetRequiredService<ICoordinatorChatSessions>();
        await session.DemandAsync("development-chat", recoveryProject, recoveryOwner, directory, Guid.Parse(ready["chatId"]!.GetValue<string>()), token);
        await using var verify = services.CreateAsyncScope();
        Check(!await verify.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskSupplements.AnyAsync(item => item.TaskId == recoveryOwner, token), "Role recovery creates no fake TaskChat or instruction to an agent");
    }
    private static async Task<JsonObject> Post(HttpClient http, string path, object input, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync(path, input, token); var text = await response.Content.ReadAsStringAsync(token);
        Check(response.IsSuccessStatusCode, path + " " + response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject();
    }
    private static void Check(bool success, string message) { if (!success) throw new Exception(message); Console.WriteLine("PASS: " + message); }
}
